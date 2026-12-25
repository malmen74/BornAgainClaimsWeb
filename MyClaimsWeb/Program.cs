using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;
using ITfoxtec.Identity.Saml2;
using ITfoxtec.Identity.Saml2.MvcCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Caching.Memory;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;
var origin = cfg["PublicOrigin"]!.TrimEnd('/');
var acs = new Uri(origin + "/saml/acs");
var cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = 2000 });
var directory = cfg["DataDirectory"] ?? Path.Combine(Environment.GetFolderPath(
    builder.Environment.IsDevelopment() ? Environment.SpecialFolder.LocalApplicationData :
    Environment.SpecialFolder.CommonApplicationData),"BornAgainClaimsWeb");
Directory.CreateDirectory(directory);
if (OperatingSystem.IsWindows())
    builder.Services.AddDataProtection().SetApplicationName("BornAgainClaimsWeb")
        .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(directory,"Keys")))
        .ProtectKeysWithDpapi(protectToLocalMachine: true);
builder.Services.AddSingleton<ClientSecrets>();
builder.Services.AddSingleton(sp => new LogoutKey(sp.GetRequiredService<IDataProtectionProvider>(),directory));
var connection = new SqliteConnectionStringBuilder {
    DataSource = Path.Combine(directory,"BornAgainClaims.db")
};
builder.Services.AddDbContextFactory<Profiles>(o => o.UseSqlite(connection.ToString()));
builder.Services.AddAntiforgery(o => o.Cookie.SecurePolicy = CookieSecurePolicy.Always);
builder.Services.AddAuthentication("local").AddCookie("local")
    .AddOpenIdConnect("template", _ => {});
builder.Services.AddSingleton<Action<HttpContext,Ticket>>(Save);
builder.Services.AddSingleton<IConfigureOptions<OpenIdConnectOptions>,ProviderOptions>();
builder.Services.AddSingleton<Schemes>();
var app = builder.Build();
var factory = app.Services.GetRequiredService<IDbContextFactory<Profiles>>();
app.Services.GetRequiredService<IAuthenticationSchemeProvider>().RemoveScheme("template");
using (var db = factory.CreateDbContext()) {
    db.Initialize(cfg,app.Environment.ContentRootPath);
    foreach (var p in db.Providers.AsNoTracking()) app.Services.GetRequiredService<Schemes>().Update(p);
}
Admin.Map(app,origin,cache);
app.Use(async (ctx,next) => {
    var headers = ctx.Response.Headers;
    headers.CacheControl = "no-store";
    headers["Referrer-Policy"] = "no-referrer";
    headers["Content-Security-Policy"] = "default-src 'none'; script-src 'self'; style-src 'unsafe-inline'; frame-ancestors 'none'; form-action 'self'";
    if (!ctx.Request.IsHttps || !string.Equals("https://" + ctx.Request.Host,origin,StringComparison.OrdinalIgnoreCase)
        || ctx.Request.PathBase.HasValue) {
        ctx.Response.StatusCode = 400;
        return;
    }
    await next();
});
app.UseAuthentication();
app.MapGet("/", (HttpContext ctx, Profiles db) => Results.Content(View.Render(ctx,
    cache.Get<Ticket>("ticket:" + ctx.Request.Cookies["__Host-session"]), db.Providers.AsNoTracking().OrderBy(x => x.Name).ToList()), "text/html; charset=utf-8"));
FederationTools.Map(app);
app.MapGet("/help", () => Results.Content(Help.Render(origin), "text/html; charset=utf-8"));
app.MapGet("/error", () => Results.Content(View.Page("<h1>Inloggningen kunde inte verifieras</h1><p>Starta en ny inloggning från startsidan. Kontrollera profilen om problemet kvarstår.</p><a href='/'>Försök igen</a> <a href='/help#fel'>Felsök inloggningen</a>"), "text/html; charset=utf-8",statusCode:400));
app.MapGet("/login/{id:long}", (long id, HttpContext ctx, Profiles db) => {
    var profile = db.Providers.Find(id);
    if (profile is null) return Results.NotFound();
    if (profile.Protocol == "OIDC")
        return Results.Challenge(new AuthenticationProperties { RedirectUri = "/" }, [profile.Scheme]);
    if (Admin.IsAcs(profile.Sso,origin))
        return Results.Content(View.Page("<h1>Fel SSO-adress</h1><p>Profilen pekar på appens egen returadress. Ange IdP:ns SSO-adress under Profiler.</p>"),"text/html; charset=utf-8",statusCode:400);
    var saml = profile.Saml();
    var request = new Saml2AuthnRequest(saml) { AssertionConsumerServiceUrl = acs };
    var binding = new Saml2RedirectBinding();
    binding.Bind(request);
    var key = Key();
    cache.Set("request:" + key, new Pending(profile.Id,profile.Revision,request.IdAsString), Options(5));
    ctx.Response.Cookies.Append("__Host-request",key,Cookie(5,SameSiteMode.None));
    return Results.Redirect(binding.RedirectLocation.AbsoluteUri);
});

app.MapPost("/saml/acs", async (HttpContext ctx) => {
    var key = "request:" + ctx.Request.Cookies["__Host-request"];
    Pending? pending;
    lock(cache) {
        pending = cache.Get<Pending>(key);
        cache.Remove(key);
    }
    if (pending is null || !ctx.Request.HasFormContentType) return Results.Redirect("/error");
    try {
        var form = await ctx.Request.ReadFormAsync();
        if (form["SAMLResponse"].Count != 1 || form["SAMLResponse"].ToString().Length > 512000)
            return Results.Redirect("/error");
        using var db = factory.CreateDbContext();
        var profile = db.Providers.Find(pending.Id);
        if (profile?.Revision != pending.Revision) return Results.Redirect("/error");
        var expected = pending.Request;
        var saml = profile.Saml();
        var response = new Saml2AuthnResponse(saml);
        new Saml2PostBinding().Unbind(ctx.Request.ToGenericHttpRequest(), response);
        if (response.InResponseToAsString != expected || response.Destination != acs ||
            response.Issuer != saml.AllowedIssuer || response.ClaimsIdentity is null)
            return Results.Redirect("/error");
        var xml = Encoding.UTF8.GetString(Convert.FromBase64String(form["SAMLResponse"].ToString()));
        XNamespace a = "urn:oasis:names:tc:SAML:2.0:assertion";
        var assertion = XElement.Parse(xml).Elements(a+"Assertion").Single();
        if (!assertion.Elements(a+"Subject").Elements(a+"SubjectConfirmation")
            .Elements(a+"SubjectConfirmationData").Any(x =>
                (string?)x.Attribute("Recipient") == acs.AbsoluteUri &&
                (string?)x.Attribute("InResponseTo") == expected)) return Results.Redirect("/error");
        var nameId = response.NameId;
        var index = response.SessionIndex;
        Save(ctx,new Ticket(profile.Id,profile.Revision,"SAML 2.0",xml,response.ClaimsIdentity.Claims.Select(c => (c.Type,c.Value)).ToArray()) {
            SetSubject = nameId == null ? null : request => { request.NameId = nameId; request.SessionIndex = index; }
        });
        return Results.Redirect("/");
    } catch (Exception ex) {
        app.Logger.LogWarning("SAML rejected ({Type})",ex.GetType().Name);
        return Results.Redirect("/error");
    }
});
Logout.Map(app,origin,cache);
app.MapGet("/theme.js", () => Results.Text("""
const key = "born-again-claims.theme";
const root = document.documentElement;
try {
  const saved = localStorage.getItem(key);
  if (saved === "light" || saved === "dark") root.dataset.theme = saved;
} catch {}
document.addEventListener("DOMContentLoaded", () => {
  const selector = document.querySelector("#theme");
  selector.value = root.dataset.theme || "auto";
  selector.addEventListener("change", () => {
    root.dataset.theme = selector.value;
    try { localStorage.setItem(key, selector.value); } catch {}
  });
});
""", "text/javascript"));
app.MapGet("/filter.js", () => Results.Text("""
document.querySelector("input[type=search]").addEventListener("input", e => {
  for (const row of document.querySelectorAll("tbody tr"))
    row.hidden = !row.textContent.toLowerCase().includes(e.target.value.toLowerCase());
});
""", "text/javascript"));
app.Run();

void Save(HttpContext ctx, Ticket ticket) {
    var id = Key();
    cache.Remove("ticket:" + ctx.Request.Cookies["__Host-session"]);
    cache.Set("ticket:" + id,ticket,Options(10));
    ctx.Response.Cookies.Append("__Host-session",id,Cookie(10,SameSiteMode.Lax));
}
static string Key() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
static MemoryCacheEntryOptions Options(int minutes) => new() {
    AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(minutes), Size = 1 };
static CookieOptions Cookie(int minutes, SameSiteMode mode) => new() {
    Secure = true, HttpOnly = true, SameSite = mode, Path = "/", MaxAge = TimeSpan.FromMinutes(minutes) };
record Ticket(long ProviderId,string Revision,string Protocol,string Raw,(string Type,string Value)[] Claims) {
    public Action<Saml2LogoutRequest>? SetSubject { get; init; }
}




record Pending(long Id,string Revision,string Request);
