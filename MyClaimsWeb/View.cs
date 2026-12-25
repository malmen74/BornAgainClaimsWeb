using System.Net;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.WebUtilities;

static class View
{
    static string E(string value) => WebUtility.HtmlEncode(value);

    public static string Render(HttpContext ctx, Ticket? ticket, List<Profile> profiles)
    {
        var body = ticket is null ? $"""
            <h1>Inspektera claims</h1>
            <p>Välj inloggningsmetod för att granska din biljett och dina claims.</p>
            {(profiles.Count == 0 ? "<p>Inga profiler finns ännu.</p>" : string.Concat(profiles.Select(p =>
                $"<section><small>{E(p.Protocol)}</small><h2>{E(p.Name)}</h2><p>{E(p.Issuer)}</p><a href='/login/{p.Id}'>Logga in →</a></section>")))}
            <p>Använd bara testuppgifter. Biljetten kan innehålla känsliga personuppgifter.</p>
            """ : Inspect(ctx,ticket,profiles.Any(p => p.Id == ticket.ProviderId && p.Revision == ticket.Revision && (p.Protocol == "OIDC" || !string.IsNullOrEmpty(p.Slo))));
        return Page(body);
    }

    public static string Page(string body, string title = "Born Again Claims Web") => $$"""
        <!doctype html><html lang="sv"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <title>{{E(title)}}</title>
        <script src="/theme.js"></script>
        <style>
        :root{color-scheme:light dark;--bg:light-dark(#f2f6fa,#0c1622);--panel:light-dark(white,#152334);
          --ink:light-dark(#142a40,#edf5ff);--muted:light-dark(#486076,#b4c6da);
          --line:light-dark(#d5dfe8,#34485d);--accent:light-dark(#00665f,#65e1ca)}
        :root[data-theme=light]{color-scheme:light}
        :root[data-theme=dark]{color-scheme:dark}
        body{margin:0;background:var(--bg);color:var(--ink);font:16px/1.5 system-ui}
        main{max-width:970px;margin:auto;padding:4vw 5vw}
        header,header strong,label{display:flex;align-items:center;gap:10px}
        header{justify-content:space-between;flex-wrap:wrap;border-bottom:1px solid var(--line);padding-bottom:22px}
        strong{color:var(--accent);font-size:clamp(17px,3vw,21px);letter-spacing:-.03em}
        label{font-size:14px;color:var(--muted)}
        select,input{font:inherit;color:var(--ink);background:var(--panel);border:1px solid var(--line);border-radius:8px;padding:9px}
        select,summary{cursor:pointer}
        :focus-visible{outline:3px solid var(--accent);outline-offset:3px}
        h1{font-size:clamp(28px,5vw,46px);letter-spacing:-.04em;margin-bottom:0}
        p{color:var(--muted)}
        section,details{background:var(--panel);border:1px solid var(--line);padding:22px;border-radius:14px;margin:18px 0}
        h2{margin:0;font-size:21px}
        a,button{display:inline-block;background:var(--accent);color:light-dark(white,#092521);text-decoration:none;border:0;border-radius:8px;padding:11px 18px;font:inherit;font-weight:600;cursor:pointer}
        a:hover,button:hover{filter:brightness(.92)}
        summary{font-weight:650}pre,td{overflow-wrap:anywhere;white-space:pre-wrap}
        pre{background:light-dark(#102438,#091421);color:#dbfdf5;padding:16px;border-radius:8px}
        table{width:100%;table-layout:fixed;text-align:left;border-collapse:collapse}
        td,th{padding:10px;border-bottom:1px solid var(--line);vertical-align:top}td{font:14px/1.6 monospace}
        input{width:100%;box-sizing:border-box;margin:14px 0;background:var(--bg)}
        nav a{background:transparent;color:var(--accent);padding:6px}
        section{overflow-wrap:anywhere}section label{display:block;color:var(--ink);font-weight:600}
        textarea{width:100%;box-sizing:border-box;color:var(--ink);background:var(--bg);border:1px solid var(--line);border-radius:8px;padding:10px;margin:10px 0}
        .actions{display:flex;gap:10px;flex-wrap:wrap;align-items:center;margin-top:12px}
        .danger{background:light-dark(#a32338,#ff9b9b)}
        </style><main><header>
        <strong><svg aria-hidden="true" width="32" height="32" viewBox="0 0 32 32" fill="none" stroke="currentColor" stroke-width="2.5" stroke-linejoin="round"><path d="M16 2 30 12 16 22 2 12Z"/><path d="M2 20 16 30 30 20"/></svg>Born Again Claims Web</strong>
        <nav><a href="/">Start</a> <a href="/admin">Profiler</a> <a href="/tools">Verktyg</a> <a href="/help">Hjälp</a></nav><label>Tema <select id="theme"><option value="auto">System</option><option value="light">Ljust</option><option value="dark">Mörkt</option></select></label>
        </header>{{body}}</main></html>
        """;

    static string Inspect(HttpContext ctx, Ticket t, bool remote)
    {
        var jwt = t.Protocol == "OIDC";
        var pretty = jwt ? string.Join("\n", t.Raw.Split('.').Take(2).Select(part =>
            JsonSerializer.Serialize(JsonSerializer.Deserialize<JsonElement>(WebEncoders.Base64UrlDecode(part)),
                new JsonSerializerOptions { WriteIndented = true }))) : XElement.Parse(t.Raw).ToString();
        var rows = string.Concat(t.Claims.Select(c => $"<tr><td>{E(c.Type)}</td><td>{E(c.Value)}</td></tr>"));
        return $"""
        <h1>{t.Protocol}</h1><p>Sessionen gäller i högst 10 minuter.</p>
        <form class="actions" action="/logout" method="post">
        {Admin.Token(ctx)}
        {(remote ? "<button name='provider' value='yes'>Logga ut här och hos IdP:n</button>" : "")}
        <button>Logga ut lokalt</button></form>
        <p>{(remote ? "Utloggning hos IdP:n kan även påverka andra tjänster." : "Utloggning hos IdP:n är inte konfigurerad för den här sessionen.")} <a href="/help#logout">Om utloggning</a></p>
        <section><h2>Claims i .NET ({t.Claims.Length})</h2>
        <input type="search" placeholder="Filtrera på typ eller värde" aria-label="Filtrera claims">
        <table><thead><tr><th>Typ</th><th>Värde</th></tr></thead><tbody>{rows}</tbody></table></section>
        <details><summary>{(jwt ? "ID-token · header och payload" : "SAML-svar · formaterad XML")}</summary><pre>{E(pretty)}</pre></details>
        <details><summary>{(jwt ? "ID-token · JWT" : "SAML-svar · ursprunglig XML")}</summary><pre>{E(t.Raw)}</pre></details>
        <script src="/filter.js"></script>
        """;
    }
}
