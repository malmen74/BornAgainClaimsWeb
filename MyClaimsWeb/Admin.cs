using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;

static class Admin
{
    static string E(string value) => WebUtility.HtmlEncode(value);
    static IResult Page(string html) => Results.Content(View.Page(html),"text/html; charset=utf-8");
    static IResult Error(string message) => Page($"<h1>Profiler</h1><p>{E(message)}</p><a href='/admin'>Till profiler</a>");
    static readonly object Writes = new();

    public static void Map(WebApplication app,string origin,MemoryCache cache)
    {
        var key = app.Configuration["AdminKey"];
        var local = app.Environment.IsDevelopment() && new Uri(origin).IsLoopback && string.IsNullOrEmpty(key);
        const string cookie = "__Host-profile-admin";
        var group = app.MapGroup("/admin");
        group.AddEndpointFilter(async (args,next) => {
            var c = args.HttpContext;
            var anti = c.RequestServices.GetRequiredService<IAntiforgery>();
            if (HttpMethods.IsPost(c.Request.Method) && !await anti.IsRequestValidAsync(c))
                return Results.BadRequest("Ogiltigt formulär. Ladda om sidan.");
            if (local && c.Connection.RemoteIpAddress is {} ip && IPAddress.IsLoopback(ip))
                return await next(args);
            if (key is null || key.Length < 32)
                return Error("Administration är avstängd. Ange AdminKey med minst 32 slumpmässiga tecken på servern.");
            var session = "admin:" + c.Request.Cookies[cookie];
            if (cache.Get<bool>(session)) return await next(args);
            if (c.Request.Path == "/admin/unlock" && HttpMethods.IsPost(c.Request.Method)) {
                var entered = (await c.Request.ReadFormAsync())["key"].ToString();
                if (CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(entered)),
                    SHA256.HashData(Encoding.UTF8.GetBytes(key)))) {
                    var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                    cache.Set("admin:" + id,true,new MemoryCacheEntryOptions().SetSize(1)
                        .SetAbsoluteExpiration(TimeSpan.FromMinutes(15)));
                    c.Response.Cookies.Append(cookie,id,new CookieOptions { Path="/",Secure=true,
                        HttpOnly=true,SameSite=SameSiteMode.Strict,MaxAge=TimeSpan.FromMinutes(15) });
                    return Results.Redirect("/admin");
                }
                return Error("Fel administratörsnyckel.");
            }
            return Page($"""
                <h1>Administration</h1><section><form method="post" action="/admin/unlock">{Token(c)}
                <label>Administratörsnyckel<input type="password" name="key" required></label>
                <button>Öppna profiler</button></form></section>
                """);
        });
        group.MapPost("/unlock", () => Results.Redirect("/admin"));
        group.MapPost("/lock",(HttpContext c) => {
            cache.Remove("admin:" + c.Request.Cookies[cookie]);
            c.Response.Cookies.Delete(cookie,new CookieOptions { Path="/",Secure=true });
            return Results.Redirect("/");
        });
        group.MapGet("/", (HttpContext c, Profiles db) => {
            var html = new StringBuilder("<h1>Identitetsleverantörer</h1><p>Ändringar gäller direkt vid nästa inloggning.</p>");
            html.Append("<div class='actions'><a href='/admin/new/SAML'>+ SAML</a><a href='/admin/new/OIDC'>+ OIDC</a>");
            if (!local) html.Append($"<form method='post' action='/admin/lock'>{Token(c)}<button>Lås administration</button></form>");
            html.Append("</div>");
            foreach (var p in db.Providers.AsNoTracking().OrderBy(x => x.Name)) {
                html.Append($"""
                    <section><small>{E(p.Protocol)}</small><h2>{E(p.Name)}</h2><p>{E(p.Identifier)}</p>
                    <div class="actions"><a href="/admin/edit/{p.Id}">Redigera</a>
                    <a href="/admin/copy/{p.Id}">Kopiera</a>
                    {(p.Protocol=="SAML" ? $"<a href='/admin/metadata/{p.Id}'>SP-metadata</a>" : "")}
                    <a class="danger" href="/admin/remove/{p.Id}">Ta bort</a></div></section>
                    """);
            }
            return Page(html.ToString());
        });
        group.MapGet("/new/{kind}",(string kind,HttpContext c) => kind is "SAML" or "OIDC" ?
            Edit(c,new Profile(0,"",kind,"","","","","",""),origin) : Results.NotFound());
        group.MapGet("/{action}/{id:long}", (string action,long id,Profiles db,HttpContext c) => {
            var p = db.Providers.Find(id);
            if (p == null) return Results.NotFound();
            return action switch {
                "metadata" when p.Protocol == "SAML" => Metadata(p,origin,c.RequestServices.GetRequiredService<LogoutKey>()),
                "edit" => Edit(c,p,origin),
                "copy" => Edit(c,p with { Id=0,Name=p.Name+" (kopia)",SecretRef="",Revision="",ProtectedSecret=null },origin),
                "remove" => Page($"""
                    <h1>Ta bort {E(p.Name)}?</h1><p>Profilen försvinner från inloggningssidan.</p>
                    <form method="post" action="/admin/delete/{id}">{Token(c)}
                    <input type="hidden" name="revision" value="{p.Revision}">
                    <button class="danger">Ja, ta bort</button> <a href="/admin">Avbryt</a></form>
                    """),
                _ => Results.NotFound()
            };
        });
        group.MapPost("/{action}/{id:long}",async (string action,long id,HttpContext c,Profiles db,Schemes schemes) => {
            var form = await c.Request.ReadFormAsync();
            lock (Writes) {
                var old = db.Providers.Find(id);
                if (id != 0 && (old == null || old.Revision != form["revision"].ToString()))
                    return Error("Profilen har ändrats eller tagits bort. Öppna den igen.");
                if (action == "delete" && old != null) {
                    db.Remove(old);
                    db.SaveChanges();
                    schemes.Update(old,true);
                    return Results.Redirect("/admin");
                }
                if (action != "save") return Results.NotFound();
                string Field(string name) => form[name].ToString().Trim();
                var kind = old?.Protocol ?? Field("protocol");
                var name = Field("name");
                var issuer = Field("issuer");
                var identifier = Field("identifier");
                var sso = kind == "SAML" ? Field("sso") : "";
                var slo = kind == "SAML" ? Field("slo") : "";
                var cert = "";
                IResult Invalid(string message) => Edit(c,new Profile(id,name,kind,identifier,issuer,sso,
                    Field("cert"),old?.SecretRef ?? "",old?.Revision ?? "") { Slo=slo, ProtectedSecret=old?.ProtectedSecret },origin,message);
                if (kind is not ("SAML" or "OIDC")) return Results.BadRequest();
                if (name.Length is 0 or > 100 || identifier.Length is 0 or > 2048 || issuer.Length is 0 or > 2048)
                    return Invalid("Kontrollera namn, identifierare och utfärdare.");
                if (db.Providers.Any(x => x.Name == name && x.Id != id))
                    return Invalid("Namnet används redan.");
                if (!Https(kind == "SAML" ? sso : issuer))
                    return Invalid("Ange en giltig HTTPS-adress utan användaruppgifter eller fragment.");
                if (kind == "SAML") {
                    if (slo.Length > 0 && (!Https(slo) || IsAcs(slo,origin)))
                        return Invalid("Ange en giltig HTTPS-adress för IdP:ns SingleLogoutService.");
                    if (IsAcs(sso,origin))
                        return Invalid("SSO-adressen är appens egen ACS. Ange IdP:ns SingleSignOnService för HTTP-Redirect.");
                    try {
                        var raw = Field("cert");
                        if (raw.Contains("PRIVATE KEY")) return Error("Använd bara ett publikt certifikat.");
                        using var x = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(
                            raw.Replace("-----BEGIN CERTIFICATE-----","").Replace("-----END CERTIFICATE-----","")));
                        cert = Convert.ToBase64String(x.RawData);
                    } catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException) {
                        return Invalid("Ange ett giltigt publikt X.509-certifikat i PEM eller Base64.");
                    }
                }
                var profile = new Profile(id,name,kind,identifier,issuer,sso,cert,
                    old?.SecretRef ?? (kind == "OIDC" ? Guid.NewGuid().ToString("N") : ""),Guid.NewGuid().ToString("N"));
                if (kind == "SAML") profile = profile with { Slo = slo };
                if (kind == "OIDC") {
                    var secrets = c.RequestServices.GetRequiredService<ClientSecrets>();
                    var value = form["clientSecret"].ToString();
                    bool remove = form["removeSecret"] == "yes";
                    if (value.Length > 8192 || (value.Length > 0 && string.IsNullOrWhiteSpace(value)))
                        return Invalid("Kontrollera klienthemligheten. Max 8192 tecken.");
                    if (remove && value.Length != 0)
                        return Invalid("Välj antingen att ta bort eller ersätta hemligheten.");
                    if (old != null && (old.Issuer != issuer || old.Identifier != identifier) && value.Length == 0) {
                        if (secrets.External(old) || (!remove && old.ProtectedSecret != null))
                            return Invalid("Vid byte av Authority eller Client ID måste du ange en ny hemlighet eller först ta bort den gamla, även från extern konfiguration.");
                    }
                    profile = profile with { ProtectedSecret = remove ? null : value.Length == 0
                        ? old?.ProtectedSecret : secrets.Protect(profile,value) };
                }
                if (old == null) db.Add(profile);
                else db.Entry(old).CurrentValues.SetValues(profile);
                db.SaveChanges();
                schemes.Update(profile);
                return Results.Redirect(kind == "OIDC" ? "/admin/edit/" + profile.Id : "/admin");
            }
        });
    }

    public static bool IsAcs(string value,string origin) =>
        Uri.TryCreate(value,UriKind.Absolute,out var uri) &&
        uri.GetLeftPart(UriPartial.Path).TrimEnd('/').Equals(origin+"/saml/acs",StringComparison.OrdinalIgnoreCase);

    static bool Https(string value) => Uri.TryCreate(value,UriKind.Absolute,out var uri) &&
        uri.Scheme == "https" && uri.UserInfo == "" && uri.Fragment == "" && uri.Host != "";

    internal static string Token(HttpContext c) {
        var tokens = c.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(c);
        return $"<input type='hidden' name='{tokens.FormFieldName}' value='{tokens.RequestToken}'>";
    }

    static IResult Edit(HttpContext c, Profile p,string origin,string error="")
    {
        string Input(string label,string name,string value) =>
            $"<label>{label}<input required name='{name}' value='{E(value)}'></label>";
        var saml = p.Protocol == "SAML";
        var secrets = c.RequestServices.GetRequiredService<ClientSecrets>();
        var status = p.ProtectedSecret != null
            ? (secrets.Readable(p) ? "Krypterad hemlighet sparad." : "Hemligheten kan inte läsas. Ersätt den eller återställ nycklarna.")
            : secrets.External(p) ? "Använder extern hemlighet." : "Ingen hemlighet angiven.";
        var fields = saml ? $"""
            {Input("SP Entity ID","identifier",p.Identifier)}
            {Input("IdP Entity ID","issuer",p.Issuer)}
            {Input("IdP:ns SSO-adress · HTTP Redirect","sso",p.Sso)}
            <p>Hämta SingleSignOnService från IdP:ns metadata. Exempel för AD FS är <code>https://adfs.example.org/adfs/ls/</code>.</p>
            <label>IdP:ns SingleLogoutService · HTTP Redirect (valfritt)
            <input type="url" name="slo" value="{E(p.Slo ?? "")}"></label>
            <p>Registrera SP-metadata hos IdP:n efter att du sparat. Utloggningssvar går till <code>{E(origin)}/saml/logout</code>.</p>
            <label>Publikt signeringscertifikat · PEM eller Base64
            <textarea required rows="7" name="cert">{E(p.Certificate)}</textarea></label>
            <p>Returadress att registrera hos IdP:n (ACS · HTTP POST)<br><code>{E(origin)}/saml/acs</code></p>
            """ : $"""
            {Input("Client ID","identifier",p.Identifier)}
            {Input("Authority","issuer",p.Issuer)}
            <label>Client Secret (valfritt)
            <input type="password" name="clientSecret" autocomplete="new-password" maxlength="8192" aria-describedby="secret-info"></label>
            <p id="secret-info">{status} Lämna tomt för att behålla nuvarande inställning. Ett nytt värde krypteras och har företräde framför extern konfiguration.</p>
            {(p.ProtectedSecret == null ? "" : "<label><input type='checkbox' name='removeSecret' value='yes' style='width:auto'> Ta bort sparad hemlighet" + (secrets.External(p) ? " och använd extern hemlighet" : "") + "</label>")}
            {(p.Id == 0 ? "<p>Spara för att få en egen returadress och nyckel för klienthemligheten.</p>" :
                $"<p>Returadress<br><code>{E(origin+p.Callback)}</code></p><p>Returadress efter utloggning<br><code>{E(origin)}/signedout-oidc/{p.Id}</code></p><details><summary>Extern konfiguration</summary><p>Klienthemlighet i User Secrets<br><code>{E(p.SecretPath)}</code></p><p>Miljövariabel för IIS<br><code>{E(p.SecretPath.Replace(":","__"))}</code></p></details>")}
            """;
        return Page($"""
            <h1>{(p.Id == 0 ? "Ny profil" : E(p.Name))}</h1>
            <section><h2>{E(p.Protocol)}</h2><nav><a href="/help#{(saml ? "saml" : "oidc")}" target="_blank" rel="noopener">Förklaring av fälten (ny flik) ↗</a></nav><p role="alert">{E(error)}</p>
            <form method="post" action="/admin/save/{p.Id}">{Token(c)}
            <input type="hidden" name="protocol" value="{E(p.Protocol)}">
            <input type="hidden" name="revision" value="{p.Revision}">
            {Input("Profilnamn","name",p.Name)}{fields}
            <button>Spara profil</button> <a href="/admin">Till profiler</a></form></section>
            """);
    }

    static IResult Metadata(Profile p,string origin,LogoutKey key)
    {
        XNamespace md = "urn:oasis:names:tc:SAML:2.0:metadata";
        var xml = new XElement(md+"EntityDescriptor",new XAttribute("entityID",p.Identifier),
            new XElement(md+"SPSSODescriptor",new XAttribute("AuthnRequestsSigned","false"),
            new XAttribute("protocolSupportEnumeration","urn:oasis:names:tc:SAML:2.0:protocol"),
            new XElement(md+"AssertionConsumerService",new XAttribute("index",0),
                new XAttribute("Binding","urn:oasis:names:tc:SAML:2.0:bindings:HTTP-POST"),
                new XAttribute("Location",origin+"/saml/acs"))));
        if (!string.IsNullOrEmpty(p.Slo)) {
            XNamespace ds = "http://www.w3.org/2000/09/xmldsig#";
            xml.Element(md+"SPSSODescriptor")!.AddFirst(
                new XElement(md+"KeyDescriptor",new XAttribute("use","signing"),
                    new XElement(ds+"KeyInfo",new XElement(ds+"X509Data",
                        new XElement(ds+"X509Certificate",Convert.ToBase64String(key.Certificate.RawData))))),
                new XElement(md+"SingleLogoutService",
                    new XAttribute("Binding","urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect"),
                    new XAttribute("Location",origin+"/saml/logout")));
        }
        return Results.File(Encoding.UTF8.GetBytes(xml.ToString()),"application/xml","sp-metadata.xml");
    }
}
