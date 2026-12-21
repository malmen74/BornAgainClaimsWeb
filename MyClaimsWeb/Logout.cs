using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ITfoxtec.Identity.Saml2;
using ITfoxtec.Identity.Saml2.MvcCore;
using ITfoxtec.Identity.Saml2.Schemas;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;

sealed class LogoutKey(IDataProtectionProvider provider,string directory) : IDisposable
{
    readonly Lazy<X509Certificate2> key = new(() => {
        var path = Path.Combine(directory,"SamlLogout.protected");
        var protector = provider.CreateProtector("BornAgainClaimsWeb.SamlLogout.v1");
        if (!File.Exists(path)) {
            using var rsa = RSA.Create(3072);
            var request = new CertificateRequest("CN=Born Again Claims Web SLO",rsa,
                HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
            using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddYears(2));
            var temp = path + Guid.NewGuid().ToString("N");
            File.WriteAllBytes(temp,protector.Protect(cert.Export(X509ContentType.Pfx)));
            File.Move(temp,path);
        }
        return X509CertificateLoader.LoadPkcs12(protector.Unprotect(File.ReadAllBytes(path)),null,
            X509KeyStorageFlags.EphemeralKeySet);
    });
    public X509Certificate2 Certificate => key.Value;
    public void Dispose() { if (key.IsValueCreated) key.Value.Dispose(); }
}

static class Logout
{
    const string Cookie = "__Host-logout";
    public static void Map(WebApplication app,string origin,MemoryCache cache)
    {
        app.MapPost("/logout", async (HttpContext ctx, Microsoft.AspNetCore.Antiforgery.IAntiforgery anti) => {
            if (!ctx.Request.HasFormContentType || !await anti.IsRequestValidAsync(ctx))
                return Results.Content(View.Page("<h1>Utloggningen kunde inte verifieras</h1><p>Öppna startsidan och försök igen.</p><a href='/'>Till startsidan</a>"),"text/html; charset=utf-8",statusCode:400);
            var remote = (await ctx.Request.ReadFormAsync())["provider"] == "yes";
            var id = "ticket:" + ctx.Request.Cookies["__Host-session"];
            var ticket = cache.Get<Ticket>(id);
            cache.Remove(id);
            ctx.Response.Cookies.Delete("__Host-session",new CookieOptions { Secure=true,Path="/" });
            if (!remote) return Results.Redirect("/");
            if (ticket == null) return Results.Redirect("/logout/incomplete");
            // Start external navigation outside the same-origin form submission.
            var handoff = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            cache.Set("handoff:"+handoff,ticket,new MemoryCacheEntryOptions().SetSize(1)
                .SetAbsoluteExpiration(TimeSpan.FromSeconds(30)));
            ctx.Response.Cookies.Append("__Host-handoff",handoff,new CookieOptions {
                Secure=true,Path="/",HttpOnly=true,SameSite=SameSiteMode.Strict,MaxAge=TimeSpan.FromSeconds(30) });
            return Results.Content("<!doctype html><html lang='sv'><meta charset='utf-8'><meta http-equiv='refresh' content='0;url=/logout/continue'><title>Utloggning</title><a href='/logout/continue'>Fortsätt till utloggning hos IdP:n</a></html>","text/html; charset=utf-8");
        });
        app.MapGet("/logout/continue", async (HttpContext ctx,Profiles db,LogoutKey key) => {
            var id = "handoff:" + ctx.Request.Cookies["__Host-handoff"];
            Ticket? ticket;
            lock(cache) { ticket = cache.Get<Ticket>(id); cache.Remove(id); }
            ctx.Response.Cookies.Delete("__Host-handoff",new CookieOptions { Path="/",Secure=true });
            if (ticket == null) return Results.Redirect("/logout/incomplete");
            var p = db.Providers.Find(ticket.ProviderId);
            if (p?.Revision != ticket.Revision) return Results.Redirect("/logout/incomplete");
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            ctx.Response.Cookies.Append(Cookie,nonce,new CookieOptions { Path="/",Secure=true,
                HttpOnly=true,SameSite=SameSiteMode.None,MaxAge=TimeSpan.FromMinutes(5) });
            try {
                if (p.Protocol == "OIDC") {
                    ctx.Items["logoutTicket"] = ticket;
                    var properties = new AuthenticationProperties { RedirectUri = "/" };
                    properties.Items["logout"] = nonce;
                    await ctx.SignOutAsync(p.Scheme,properties);
                    return Results.Empty;
                }
                if (string.IsNullOrEmpty(p.Slo) || ticket.SetSubject == null ||
                    key.Certificate.NotAfter.ToUniversalTime() <= DateTime.UtcNow)
                    return Results.Redirect("/logout/incomplete");
                var config = p.Saml();
                config.SigningCertificate = key.Certificate;
                config.SingleLogoutDestination = new Uri(p.Slo);
                var request = new Saml2LogoutRequest(config);
                ticket.SetSubject(request);
                var binding = new Saml2RedirectBinding();
                binding.Bind(request);
                var url = binding.RedirectLocation;
                if (!Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(url.Query).ContainsKey("Signature"))
                    return Results.Redirect("/logout/incomplete");
                cache.Set("logout:"+nonce,new Pending(p.Id,p.Revision,request.IdAsString),
                    new MemoryCacheEntryOptions().SetSize(1).SetAbsoluteExpiration(TimeSpan.FromMinutes(5)));
                return Results.Redirect(url.AbsoluteUri);
            } catch (Exception ex) when (!ctx.Response.HasStarted) {
                app.Logger.LogWarning("Logout failed ({Type})",ex.GetType().Name);
                return Results.Redirect("/logout/incomplete");
            }
        });

        app.MapMethods("/saml/logout",["GET","POST"],async (HttpContext ctx,Profiles db) => {
            var id = "logout:" + ctx.Request.Cookies[Cookie];
            Pending? pending;
            lock(cache) { pending = cache.Get<Pending>(id); cache.Remove(id); }
            ctx.Response.Cookies.Delete(Cookie,new CookieOptions { Path="/",Secure=true });
            if (pending == null) return Results.Redirect("/logout/incomplete");
            var p = db.Providers.Find(pending.Id);
            if (p?.Revision != pending.Revision) return Results.Redirect("/logout/incomplete");
            try {
                var response = new Saml2LogoutResponse(p.Saml());
                if (HttpMethods.IsPost(ctx.Request.Method)) {
                    await ctx.Request.ReadFormAsync();
                    new Saml2PostBinding().Unbind(ctx.Request.ToGenericHttpRequest(),response);
                } else {
                    if (!ctx.Request.Query.ContainsKey("Signature")) return Results.Redirect("/logout/incomplete");
                    new Saml2RedirectBinding().Unbind(ctx.Request.ToGenericHttpRequest(),response);
                }
                if (response.Status == Saml2StatusCodes.Success && response.InResponseToAsString == pending.Request &&
                    response.Issuer == p.Issuer && response.Destination == new Uri(origin+"/saml/logout"))
                    return Page("IdP:n bekräftade SAML-utloggningen.");
            } catch (Exception ex) {
                app.Logger.LogWarning("Logout response rejected ({Type})",ex.GetType().Name);
            }
            return Results.Redirect("/logout/incomplete");
        });
        app.MapGet("/logout/incomplete", () => Page("Utloggningen hos IdP:n kunde inte bekräftas. Sessionen där kan fortfarande vara aktiv."));
        app.MapGet("/logout/returned", () => Page("Du har återvänt från IdP:ns utloggningssida. Windows-inloggning kan logga in dig automatiskt igen."));
    }
    static IResult Page(string message) => Results.Content(View.Page(
        $"<h1>Utloggning</h1><p>{message}</p><a href='/'>Till startsidan</a> <a href='/help#logout'>Hjälp</a>"),"text/html; charset=utf-8");
}
