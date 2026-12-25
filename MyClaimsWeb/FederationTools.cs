static class FederationTools
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/tools", () => Results.Content(View.Page(Body, "Federationsverktyg"), "text/html; charset=utf-8"));
        app.MapGet("/tools.js", () => Results.Text(Script, "text/javascript; charset=utf-8"));
    }

    const string Body = """
        <h1>Federationsverktyg</h1>
        <p>Bygg inloggningslänkar för AD FS. Alla värden bearbetas lokalt i webbläsaren.</p>
        <section>
          <h2>Inloggningslänk</h2>
          <form id="builder" autocomplete="off">
            <p><label for="flow">Flöde</label>
            <select id="flow">
              <option value="saml">SAML 2.0 · IdP-initierad</option>
              <option value="ws">WS-Federation · Passiv inloggning</option>
            </select></p>
            <label>Federationens HTTPS-adress eller AD FS-endpoint
              <input id="server" required type="url" placeholder="https://fs.example.org/adfs/ls/">
            </label>
            <label>Relying party-ID (Entity ID eller wtrealm)
              <input id="realm" required placeholder="urn:example:portal">
            </label>
            <div id="samlFields">
              <label>RelayState (valfritt, okodat värde som tjänsten förstår)
                <input id="state" placeholder="/rapporter?år=2026&amp;vy=alla">
              </label>
              <p>AD FS måste tillåta IdP-initierad inloggning och tjänsten måste acceptera oombedda SAML-svar. Med RelayState krävs även stöd för detta i AD FS.</p>
            </div>
            <div id="wsFields" hidden>
              <label>Registrerad svarsadress (wreply, valfri)
                <input id="reply" type="url" placeholder="https://portal.example.org/signin-wsfed">
              </label>
              <label>Hemfederation (whr, valfri)<input id="homeRealm" placeholder="urn:example:idp"></label>
              <label>Inloggningsmetod
                <select id="method">
                  <option value="fresh">Lösenord och ny autentisering</option>
                  <option value="password">Lösenord</option>
                  <option value="default">Federationens standard</option>
                </select>
              </label>
            </div>
            <div class="actions"><button>Skapa länk</button></div>
          </form>
          <div id="result" hidden>
            <pre id="link" tabindex="0"></pre>
            <button data-copy="link">Kopiera länk</button>
          </div>
        </section>
        <section>
          <h2>Formulärinloggning vid SSO och WIA</h2>
          <p>AD FS måste tillåta formulärinloggning för det aktuella nätet. Policyn avgör om användaren får ett formulär eller ett fel.</p>
          <h3>SAML 2.0 · SP-initierad inloggning</h3>
          <p>Sätt attributet nedan på tjänstens AuthnRequest för ny autentisering. Lägg till RequestedAuthnContext som underelement före eventuell signering. Dessa värden kan inte skickas i en IdP-initierad länk.</p>
          <pre id="force">ForceAuthn="true"</pre>
          <button data-copy="force">Kopiera attribut</button>
          <pre id="context">&lt;samlp:RequestedAuthnContext Comparison="exact"
            xmlns:samlp="urn:oasis:names:tc:SAML:2.0:protocol"
            xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion"&gt;
          &lt;saml:AuthnContextClassRef&gt;urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport&lt;/saml:AuthnContextClassRef&gt;
        &lt;/samlp:RequestedAuthnContext&gt;</pre>
          <button data-copy="context">Kopiera XML</button>
          <h3>WS-Federation</h3>
          <p>wauth begär lösenord. wfresh=0 begär ny autentisering även med en befintlig session.</p>
          <pre id="parameters">wauth=urn:oasis:names:tc:SAML:1.0:am:password&amp;wfresh=0</pre>
          <button data-copy="parameters">Kopiera parametrar</button>
        </section>
        <script src="/tools.js"></script>
        """;

    const string Script = """
        const field = id => document.getElementById(id);
        const value = id => field(id).value.trim();
        const form = field('builder');

        function updateFields() {
            const ws = value('flow') === 'ws';
            field('samlFields').hidden = ws;
            field('wsFields').hidden = !ws;
            field('reply').disabled = !ws;
            field('result').hidden = true;
            for (const input of form.querySelectorAll('input')) input.setCustomValidity('');
        }
        form.addEventListener('input', updateFields);
        field('flow').addEventListener('change', updateFields);
        updateFields();

        function invalid(id, message) {
            field(id).setCustomValidity(message);
            field(id).reportValidity();
        }

        form.addEventListener('submit', event => {
            event.preventDefault();
            const endpoint = URL.parse(value('server'));
            if (!endpoint || endpoint.protocol !== 'https:' || endpoint.username || endpoint.password ||
                endpoint.search || endpoint.hash || !/^\/(?:adfs(?:\/ls(?:\/idpinitiatedsignon\.aspx)?)?\/?)?$/i.test(endpoint.pathname)) {
                return invalid('server', 'Ange https://servernamn eller en AD FS-adress under /adfs/ls/ utan parametrar.');
            }
            const realm = value('realm');
            if (!realm) return invalid('realm', 'Ange tjänstens identifierare.');
            const ws = value('flow') === 'ws';
            const url = new URL(ws ? '/adfs/ls/' : '/adfs/ls/IdpInitiatedSignOn.aspx', endpoint);
            const params = url.searchParams;
            if (ws) {
                params.set('wa', 'wsignin1.0');
                params.set('wtrealm', realm);
                if (value('reply')) {
                    const reply = URL.parse(value('reply'));
                    if (!reply || reply.protocol !== 'https:' || reply.username || reply.password || reply.hash)
                        return invalid('reply', 'Ange en registrerad HTTPS-adress utan användaruppgifter eller fragment.');
                    params.set('wreply', value('reply'));
                }
                if (value('homeRealm')) params.set('whr', value('homeRealm'));
                if (value('method') !== 'default')
                    params.set('wauth', 'urn:oasis:names:tc:SAML:1.0:am:password');
                if (value('method') === 'fresh') params.set('wfresh', '0');
            } else if (value('state')) {
                const inner = 'RPID=' + encodeURIComponent(realm) + '&RelayState=' + encodeURIComponent(value('state'));
                params.set('RelayState', inner);
            } else {
                params.set('loginToRp', realm);
            }
            field('link').textContent = url.href;
            field('result').hidden = false;
            field('link').focus();
        });

        for (const button of document.querySelectorAll('[data-copy]')) {
            const label = button.textContent;
            button.onclick = async () => {
                const output = field(button.dataset.copy);
                try {
                    await navigator.clipboard.writeText(output.textContent);
                    button.textContent = 'Kopierat';
                } catch {
                    window.getSelection().selectAllChildren(output);
                    button.textContent = 'Markerat – tryck Ctrl+C';
                }
                setTimeout(() => button.textContent = label, 2500);
            };
        }
        """;
}