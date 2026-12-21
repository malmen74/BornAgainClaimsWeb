using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using System.Security.Cryptography.X509Certificates;
using ITfoxtec.Identity.Saml2;

record Profile(long Id, string Name, string Protocol, string Identifier, string Issuer,
    string Sso, string Certificate, string SecretRef, string Revision)
{
    public string? Slo { get; init; }
    public string? ProtectedSecret { get; init; }
    public string Scheme => "provider-" + Id;
    public string Callback => SecretRef == "legacy" ? "/signin-oidc" : "/signin-oidc/" + Id;
    public string SecretPath => SecretRef == "legacy" ? "Oidc:ClientSecret" : "ProviderSecrets:" + SecretRef;
    public Saml2Configuration Saml()
    {
        var config = new Saml2Configuration {
            Issuer = Identifier, AllowedIssuer = Issuer, SingleSignOnDestination = new Uri(Sso),
            CertificateValidationMode = System.ServiceModel.Security.X509CertificateValidationMode.None,
            RevocationMode = X509RevocationMode.NoCheck
        };
        config.SignatureValidationCertificates.Add(X509CertificateLoader.LoadCertificate(
            Convert.FromBase64String(Certificate)));
        config.AllowedAudienceUris.Add(Identifier);
        return config;
    }
}

class Profiles(DbContextOptions<Profiles> options) : DbContext(options)
{
    public DbSet<Profile> Providers => Set<Profile>();
    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Profile>().Property(x => x.Revision).IsConcurrencyToken();
        model.Entity<Profile>().HasIndex(x => x.Name).IsUnique();
    }

    public void Initialize(IConfiguration config, string root)
    {
        using var tx = Database.BeginTransaction();
        Database.ExecuteSqlRaw("CREATE TABLE IF NOT EXISTS SchemaHistory (Version INTEGER PRIMARY KEY)");
        int version = Database.SqlQueryRaw<int>("SELECT COALESCE(MAX(Version),0) AS Value FROM SchemaHistory").Single();
        if (version > 3) throw new InvalidOperationException("Databasen kräver en nyare appversion.");
        if (version == 0) {
            Database.ExecuteSqlRaw("""
                CREATE TABLE Providers (
                  Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL UNIQUE COLLATE NOCASE,
                  Protocol TEXT NOT NULL, Identifier TEXT NOT NULL, Issuer TEXT NOT NULL,
                  Sso TEXT NOT NULL, Certificate TEXT NOT NULL, SecretRef TEXT NOT NULL, Revision TEXT NOT NULL
                )
                """);
        }
        if (version < 2)
            Database.ExecuteSqlRaw("ALTER TABLE Providers ADD COLUMN ProtectedSecret TEXT NULL");
        if (version < 3)
            Database.ExecuteSqlRaw("ALTER TABLE Providers ADD COLUMN Slo TEXT NULL");
        if (version == 0) {
            if (!string.IsNullOrWhiteSpace(config["Saml:EntityId"])) {
                using var cert = X509CertificateLoader.LoadCertificateFromFile(
                    Path.Combine(root,config["Saml:Certificate"]!));
                Providers.Add(new(0, config["Saml:Sso"] == "https://mocksaml.com/api/saml/sso" ? "MockSAML" : "SAML",
                    "SAML",config["Saml:EntityId"]!,config["Saml:Issuer"]!,config["Saml:Sso"]!,
                    Convert.ToBase64String(cert.RawData),"",Guid.NewGuid().ToString("N")));
            }
            if (!string.IsNullOrWhiteSpace(config["Oidc:Authority"]) && !string.IsNullOrWhiteSpace(config["Oidc:ClientId"]))
                Providers.Add(new(0,"OpenID Connect","OIDC",config["Oidc:ClientId"]!,config["Oidc:Authority"]!,
                    "","","legacy",Guid.NewGuid().ToString("N")));
            SaveChanges();
            Database.ExecuteSqlRaw("INSERT INTO SchemaHistory VALUES (1)");
        }
        if (version < 2) Database.ExecuteSqlRaw("INSERT INTO SchemaHistory VALUES (2)");
        if (version < 3) Database.ExecuteSqlRaw("INSERT INTO SchemaHistory VALUES (3)");
        tx.Commit();
    }
}

class ClientSecrets(IDataProtectionProvider provider, IConfiguration config)
{
    IDataProtector For(Profile p) => provider.CreateProtector("BornAgainClaimsWeb.OIDC.v1",p.SecretRef);
    public string Protect(Profile p,string value) => For(p).Protect(value);
    public bool External(Profile p) => p.SecretRef.Length > 0 && !string.IsNullOrEmpty(config[p.SecretPath]);
    public string? Resolve(Profile p) => p.ProtectedSecret == null
        ? config[p.SecretPath] : For(p).Unprotect(p.ProtectedSecret);
    public bool Readable(Profile p) {
        try { _ = Resolve(p); return true; }
        catch (CryptographicException) { return false; }
    }
}

class ProviderOptions(IDbContextFactory<Profiles> factory, ClientSecrets secrets,
    Action<HttpContext,Ticket> save) : IConfigureNamedOptions<OpenIdConnectOptions>
{
    public void Configure(OpenIdConnectOptions options) { }
    public void Configure(string? name, OpenIdConnectOptions o)
    {
        if (name?.StartsWith("provider-") != true || !long.TryParse(name[9..],out var id)) return;
        using var db = factory.CreateDbContext();
        var p = db.Providers.Single(x => x.Id == id && x.Protocol == "OIDC");
        o.Authority = p.Issuer;
        o.ClientId = p.Identifier;
        bool unavailable = false;
        try { o.ClientSecret = secrets.Resolve(p); }
        catch (CryptographicException) { unavailable = true; }
        o.CallbackPath = p.Callback;
        o.RemoteSignOutPath = "/signout-oidc/" + id;
        o.SignedOutCallbackPath = "/signedout-oidc/" + id;
        o.ResponseType = "code";
        o.UsePkce = true;
        o.MapInboundClaims = false;
        o.Events.OnRedirectToIdentityProvider = c => {
            if (unavailable) {
                c.HandleResponse();
                c.Response.Redirect("/error");
                return Task.CompletedTask;
            }
            c.Properties.Items["revision"] = p.Revision;
            return Task.CompletedTask;
        };
        o.Events.OnAuthorizationCodeReceived = c => {
            if (unavailable || c.Properties == null || !c.Properties.Items.TryGetValue("revision",out var revision) || revision != p.Revision)
                c.Fail("Profilen har ändrats.");
            return Task.CompletedTask;
        };
        o.Events.OnTokenValidated = c => {
            c.HttpContext.Items["jwt"] = c.SecurityToken.RawData;
            return Task.CompletedTask;
        };
        o.Events.OnTicketReceived = c => {
            save(c.HttpContext,new Ticket(p.Id,p.Revision,"OIDC",(string)c.HttpContext.Items["jwt"]!,
                c.Principal!.Claims.Select(x => (x.Type,x.Value)).ToArray()));
            c.HandleResponse();
            c.Response.Redirect("/");
            return Task.CompletedTask;
        };
        o.Events.OnRedirectToIdentityProviderForSignOut = c => {
            if (c.HttpContext.Items["logoutTicket"] is not Ticket t || t.Revision != p.Revision ||
                !Uri.TryCreate(c.ProtocolMessage.IssuerAddress,UriKind.Absolute,out var endpoint) ||
                endpoint.Scheme != "https") {
                c.HandleResponse();
                c.Response.Redirect("/logout/incomplete");
            } else {
                c.ProtocolMessage.IdTokenHint = t.Raw;
                c.ProtocolMessage.ClientId = p.Identifier;
            }
            return Task.CompletedTask;
        };
        o.Events.OnSignedOutCallbackRedirect = c => {
            c.HandleResponse();
            var valid = c.Properties?.Items.TryGetValue("logout",out var nonce) == true &&
                nonce != null && nonce == c.Request.Cookies["__Host-logout"] &&
                !c.Request.Query.ContainsKey("error");
            c.Response.Cookies.Delete("__Host-logout",new CookieOptions { Path="/", Secure=true });
            c.Response.Redirect(valid ? "/logout/returned" : "/logout/incomplete");
            return Task.CompletedTask;
        };
        o.Events.OnRemoteFailure = c => {
            c.HandleResponse();
            c.Response.Redirect("/error");
            return Task.CompletedTask;
        };
    }
}

class Schemes(IAuthenticationSchemeProvider schemes, IOptionsMonitorCache<OpenIdConnectOptions> cache)
{
    public void Update(Profile profile, bool delete = false)
    {
        if (profile.Protocol != "OIDC") return;
        schemes.RemoveScheme(profile.Scheme);
        cache.TryRemove(profile.Scheme);
        if (!delete) schemes.AddScheme(new AuthenticationScheme(profile.Scheme,null,typeof(OpenIdConnectHandler)));
    }
}
