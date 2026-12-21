using System.Net;

static class Help
{
    public static string Render(string origin) => View.Page($$$"""
        <style>
        .guide{display:grid;grid-template-columns:205px minmax(0,1fr);gap:24px;align-items:start}
        .guide nav{position:sticky;top:20px;display:grid;gap:4px;padding-top:18px}
        .guide a{background:transparent;color:var(--accent);padding:0;text-decoration:underline;text-underline-offset:3px;display:inline}
        .guide nav a{padding:9px 12px;text-decoration:none}
        .guide nav a:hover,.guide nav a:focus-visible{background:var(--panel)}
        .guide section{scroll-margin-top:18px;padding:clamp(16px,3vw,30px)}
        .guide section:target{border-color:var(--accent)}
        .guide h3{margin:22px 0 6px;font-size:17px}
        .guide dt{font-weight:700;margin:16px 0 4px}
        .guide dd{margin:0;color:var(--muted)}
        .guide li{margin:9px 0}
        .guide ol,.guide ul{padding-left:23px}
        .guide code{font-size:.92em}
        .guide aside{padding:12px 16px;border-left:3px solid var(--accent);background:var(--bg)}
        @media(max-width:740px){.guide{display:block}.guide nav{position:static;display:flex;flex-wrap:wrap}}
        @media print{header,.guide nav{display:none}.guide{display:block}.guide section{padding:0;border:none}h2,h3,dt{break-after:avoid}}
        </style>
        <h1 id="topp">Hjälp</h1>
        <p>Testa en inloggning, konfigurera en identitetsleverantör eller driftsätt Born Again Claims Web på IIS.</p>
        <div class="guide">
        <nav aria-label="På den här sidan">
          <a href="#start">Kom igång</a><a href="#claims">Läs dina claims</a>
          <a href="#logout">Utloggning</a><a href="#profiler">Hantera profiler</a><a href="#saml">SAML 2.0</a>
          <a href="#oidc">OpenID Connect</a><a href="#iis">Installera på IIS</a>
          <a href="#config">Konfiguration</a><a href="#drift">Backup och drift</a>
          <a href="#fel">Felsökning</a>
        </nav>
        <article>
        <section id="start">
          <h2>Kom igång</h2>
          <ol>
            <li>Gå till <a href="/">Start</a>. Välj <b>Logga in</b> under den profil du vill testa.</li>
            <li>Logga in hos identitetsleverantören (IdP). Vid ett första test kan du välja MockSAML och använda de föreslagna testuppgifterna.</li>
            <li>När du kommer tillbaka visas de uppgifter som appen har läst ur biljetten. Välj <b>Logga ut</b> innan du provar en annan profil.</li>
          </ol>
          <aside>MockSAML är en publik testtjänst. Använd fiktiva uppgifter. Håll testwebben intern och dela aldrig råa biljetter eller klienthemligheter i supportärenden.</aside>
          <p>Välj System, Ljust eller Mörkt i sidhuvudet. Webbläsaren sparar ditt temaval.</p>
        </section>
        <section id="claims">
          <h2>Läs dina claims</h2>
          <p>En claim är en uppgift om användaren. Typen kan exempelvis vara <code>email</code> och värdet <code>alex@example.org</code>. Flera rader med samma typ kan representera olika grupper eller roller.</p>
          <ol>
            <li>Skriv en del av typen eller värdet i sökrutan. Rensa rutan för att se allt igen.</li>
            <li>För SAML öppnar du formaterad XML. Leta efter <code>AttributeStatement</code> för attribut och <code>Subject</code> för användarens identifierare. Den ursprungliga XML-vyn visar svaret före omformatering.</li>
            <li>För OIDC öppnar du ID-token. Headern beskriver bland annat signeringsalgoritmen. Payload visar exempelvis utfärdare (<code>iss</code>), mottagare (<code>aud</code>) och användar-ID (<code>sub</code>). JWT-vyn visar hela ID-token.</li>
          </ol>
          <p>Saknas en claim? Jämför först med originalet. .NET kan ge en claim ett annat namn. Om uppgiften saknas även i biljetten, kontrollera vilka attribut IdP:n skickar till just den här klienten. Appen visar varken access token eller svar från UserInfo.</p>
          <p>Testsessionen gäller i högst tio minuter. Lokal utloggning avslutar inte sessionen hos IdP:n. För att prova ett annat konto kan du använda ett privat webbläsarfönster.</p>
        </section>
        <section id="logout">
          <h2>Utloggning</h2>
          <p><b>Logga ut lokalt</b> tar bort biljetten ur appen. <b>Logga ut här och hos IdP:n</b> avslutar först den lokala sessionen och skickar sedan webbläsaren till leverantören. Det kan även logga ut dig från andra tjänster. Lås administrationen separat.</p>
          <h3>SAML Single Logout</h3>
          <ol>
            <li>Redigera profilen. Ange Location från IdP:ns SingleLogoutService med HTTP-Redirect. Om tjänsten saknas, lämna fältet tomt. Då visas bara lokal utloggning.</li>
            <li>Spara och ladda ned SP-metadata på nytt. Registrera appens publika signeringscertifikat och utloggningsadress hos IdP:n. För AD FS görs detta på motsvarande Relying Party Trust, under Signature och Endpoints. Använd SAML Logout med Redirect och följande returadress.</li>
          </ol>
          <pre>{{{WebUtility.HtmlEncode(origin)}}}/saml/logout</pre>
          <p>Appen skickar en signerad LogoutRequest med NameID och tillgängligt SessionIndex. Den kontrollerar svaret mot IdP:ns signeringscertifikat. Endast utloggning som startas här stöds. Appens eget signeringscertifikat skapas vid första användning och gäller i två år. Säkerhetskopiera SamlLogout.protected och Keys tillsammans. Inför förnyelse, stoppa poolen, säkerhetskopiera och flytta den gamla filen utanför datamappen, starta poolen och exportera uppdaterade metadata för alla berörda profiler.</p>
          <h3>OpenID Connect</h3>
          <p>Registrera profilens returadress efter utloggning hos leverantören om den kräver det. Appen använder end_session_endpoint från discovery och skickar ID-token som id_token_hint. Saknas stöd eller giltigt svar kan appen inte bekräfta utloggningen.</p>
          <aside>Starta en ny inloggning efter profiländringar. Windows-integrerad autentisering kan logga in dig igen utan lösenordsfråga även efter en lyckad utloggning. Utloggning återkallar inte redan utfärdade tokens.</aside>
        </section>
        <section id="profiler">
          <h2>Hantera profiler</h2>
          <p>Öppna <a href="/admin">Profiler</a> och välj <b>+ SAML</b> eller <b>+ OIDC</b>. Ge profilen ett unikt namn som tydligt anger miljön, till exempel AD FS Test. Namnet visas på startsidan.</p>
          <dl>
            <dt>Redigera</dt><dd>Spara ändringen och starta en ny inloggning. Pågående försök kan bli ogiltiga. Profiländringar kräver ingen omstart.</dd>
            <dt>Kopiera</dt><dd>Ge kopian ett nytt namn. Kontrollera alla miljöspecifika värden. En OIDC-kopia får en egen returadress och ingen klienthemlighet.</dd>
            <dt>Ta bort</dt><dd>Bekräfta borttagningen. Registreringen hos IdP:n och externa hemligheter finns kvar tills du tar bort dem separat.</dd>
          </dl>
          <p>På IIS låser du upp administrationen med administratörsnyckeln. Välj <b>Lås administration</b> när du är klar. Behörigheten gäller i 15 minuter och är separat från testinloggningen.</p>
        </section>
        <section id="saml">
          <h2>SAML 2.0</h2>
          <p>Webbappen är tjänsteleverantör (SP). Öppna IdP:ns betrodda federationsmetadata och använd uppgifterna för dess SAML 2.0-tjänst.</p>
          <dl>
            <dt>SP Entity ID</dt><dd>Webbappens identifierare hos IdP:n. I AD FS motsvarar den Identifier för din Relying Party Trust. Exempel är <code>urn:example:claims</code>. Den ska matcha biljettens Audience.</dd>
            <dt>IdP Entity ID</dt><dd>Kopiera <code>entityID</code> från IdP:ns EntityDescriptor. Det ska matcha Issuer exakt. Behåll även <code>http://</code> om det ingår i identifieraren. Ett AD FS-exempel är <code>http://adfs.example.org/adfs/services/trust</code>.</dd>
            <dt>IdP:ns SSO-adress · HTTP Redirect</dt><dd>Hit skickas webbläsaren för inloggning. Kopiera Location från <code>SingleSignOnService</code> med bindningen HTTP-Redirect, exempelvis <code>https://adfs.example.org/adfs/ls/</code>.</dd>
            <dt>Publikt signeringscertifikat</dt><dd>Klistra in IdP:ns Token Signing-certifikat i PEM eller Base64. Hämta det ur signeringsnyckelns <code>X509Certificate</code> och kontrollera fingeravtrycket med IdP-administratören. Webbserverns TLS-certifikat och localhost-certifikatet har andra uppgifter. Ange aldrig en privat nyckel.</dd>
            <dt>Returadress (ACS) · HTTP POST</dt><dd>Hit skickar IdP:n svaret. Registrera följande adress hos IdP:n för den här installationen.</dd>
          </dl>
          <pre>{{{WebUtility.HtmlEncode(origin)}}}/saml/acs</pre>
          <p>Välj <b>Spara profil</b> och sedan <b>SP-metadata</b> i profillistan för att ladda ned XML till IdP:n. Appen skickar osignerade AuthnRequests och förväntar sig en okrypterad assertion med validerbar signatur på svaret eller assertionen.</p>
          <aside>SSO är vägen till IdP:n. ACS är vägen tillbaka till appen. Alla SAML-profiler här delar samma ACS.</aside>
        </section>
        <section id="oidc">
          <h2>OpenID Connect</h2>
          <p>Registrera en webbklient hos leverantören för Authorization Code med PKCE. Öppna sedan <a href="/admin/new/OIDC">en ny OIDC-profil</a>.</p>
          <dl>
            <dt>Client ID</dt><dd>Kopiera klientens identifierare från registreringen. Den fyller ungefär samma funktion som SP Entity ID i SAML.</dd>
            <dt>Authority</dt><dd>Basadressen för leverantörens OIDC-konfiguration, exempelvis <code>https://adfs.example.org/adfs</code>. Appen hämtar metadata från <code>/.well-known/openid-configuration</code> under den adressen. Ange bara basadressen. Kontrollera att det är rätt leverantör innan du anger en hemlighet.</dd>
            <dt>Client Secret</dt><dd>Ange hemlighetens värde om klienten kräver det. När du sparar krypteras värdet i SQLite. Efteråt visas endast status. Tomt fält behåller det sparade värdet. Skriv ett nytt för att ersätta det.</dd>
            <dt>Ta bort sparad hemlighet</dt><dd>Markera rutan och spara med tomt lösenordsfält. En externt konfigurerad hemlighet börjar då gälla om den finns. Återkalla den gamla hemligheten hos IdP:n vid behov.</dd>
            <dt>Returadress (Redirect URI)</dt><dd>Spara först. Kopiera sedan hela adressen som visas till klientens registrering hos IdP:n. Nya profiler får <code>/signin-oidc/{id}</code> med ett eget nummer. En importerad äldre profil kan använda <code>/signin-oidc</code>.</dd>
          </dl>
          <h3>Extern konfiguration</h3>
          <p>Öppna <b>Extern konfiguration</b> i den sparade profilen. I Visual Studio väljer du Manage User Secrets och använder konfigurationsnyckeln som visas. På IIS använder du motsvarande miljövariabel för arbetarprocessen. Kopiera namnet exakt och starta om appen efter ändringen.</p>
          <p>En sparad hemlighet har företräde. Vid byte av Client ID eller Authority behöver du ange en ny hemlighet eller rensa den gamla även från extern konfiguration. En ny profil är ofta enklast för en annan miljö.</p>
        </section>
        <section id="iis">
          <h2>Installera på IIS</h2>
          <ol>
            <li>Aktivera IIS och installera därefter <b>.NET 10 Hosting Bundle</b>. Starta om IIS-tjänsterna vid ett planerat servicetillfälle om installationen kräver det.</li>
            <li>Skapa en separat programpool med <b>No Managed Code</b>, ApplicationPoolIdentity och en arbetarprocess. Sessionerna ligger i minnet på en enda instans.</li>
            <li>Packa upp IIS-paketet i en egen webbplatsrot. Kontrollera att <code>web.config</code> ligger direkt i roten. Ge poolens identitet läs- och körbehörighet där.</li>
            <li>Skapa datamappen utanför webbplatsen. Ge <code>IIS AppPool\POOLNAMN</code> behörigheten <b>Ändra</b> på datamappen och dess innehåll. Ersätt POOLNAMN med poolens namn. Begränsa övrig åtkomst till behöriga administratörer.</li>
            <li>Skapa en egen webbplats med rätt pool, HTTPS-bindning, DNS-namn och giltigt TLS-certifikat. Aktivera anonym IIS-autentisering. Begränsa nätverksåtkomsten till avsedda användare.</li>
            <li>Ange <a href="#config">serverinställningarna</a> innan första start. Använd Production och återstarta poolen. Appen kräver direkt HTTPS i webbplatsroten och stöder inte en virtuell underkatalog.</li>
            <li>Öppna startsidan, lås upp Profiler och registrera serverns returadresser hos respektive IdP. Testa en inloggning, återstarta poolen och kontrollera att profilerna finns kvar.</li>
          </ol>
          <p>För egen publicering kör du följande från lösningsmappen med .NET 10 SDK.</p>
          <pre>dotnet publish MyClaimsWeb -c Release -o publish</pre>
          <p>Mer information finns i <a href="https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/iis/?view=aspnetcore-10.0">Microsofts IIS-guide</a>.</p>
        </section>
        <section id="config">
          <h2>Konfiguration</h2>
          <p>Exempel på värden att anpassa i befintlig <code>appsettings.json</code>. Behåll övriga avsnitt. Använd dubbla omvända snedstreck i JSON-sökvägar.</p>
          <pre>{
          "PublicOrigin": "https://claims.example.org",
          "AllowedHosts": "claims.example.org",
          "DataDirectory": "C:\\ProgramData\\BornAgainClaimsWeb"
        }</pre>
          <dl>
            <dt>PublicOrigin</dt><dd>Appens externa HTTPS-adress, inklusive eventuell avvikande port. Ange ingen sökväg. Värdet styr kontrollen av inkommande adress och SAML-returen.</dd>
            <dt>AllowedHosts</dt><dd>Värdnamnet utan protokoll eller port. Det måste tillåta namnet i PublicOrigin.</dd>
            <dt>DataDirectory</dt><dd>Valfri absolut sökväg på lokal disk. Standard på Windows är <code>%ProgramData%\BornAgainClaimsWeb</code> i Production och <code>%LOCALAPPDATA%\BornAgainClaimsWeb</code> i Development. Använd en separat mapp per installation.</dd>
            <dt>AdminKey</dt><dd>Ange en unik nyckel med minst 32 slumpmässiga tecken som skyddad miljövariabel för appens process. Förvara den i en lösenordshanterare. Utan giltig nyckel är administrationen stängd på IIS i Production.</dd>
            <dt>Saml och Oidc</dt><dd>Importeras endast när databasen skapas. Standardkonfigurationen lägger till MockSAML. Därefter ändrar du profiler i webbgränssnittet. En ny tom datamapp ger en ny databas.</dd>
          </dl>
          <aside>Lokalt i Development kan alla på datorn administrera appen utan nyckel när både adressen och anslutningen är lokala och AdminKey saknas. Sätt en nyckel på delade datorer. Använd aldrig utvecklingsläget på IIS.</aside>
        </section>
        <section id="drift">
          <h2>Backup och drift</h2>
          <ol>
            <li>Stoppa programpoolen före säkerhetskopiering och uppgradering. Pågående sessioner avslutas.</li>
            <li>Kopiera hela datamappen med <code>BornAgainClaims.db</code>, eventuella journalfiler och <code>Keys</code>. Spara även den gamla publiceringen och serverinställningarna. Säkerhetskopiera externa hemligheter separat och skydda kopiorna.</li>
            <li>Byt publiceringsfilerna, återställ rätt serverinställningar och kontrollera DataDirectory. Starta poolen. Databasschemat uppgraderas automatiskt vid behov.</li>
            <li>Kontrollera profiler, hemlighetsstatus och testinloggning. Vid återställning stoppar du poolen och återställer motsvarande version av både app och datamapp.</li>
          </ol>
          <p>På Windows skyddar DPAPI nycklarna för den aktuella datorn. Behåll äldre nycklar. Vid serverbyte kan du behöva ange OIDC-hemligheterna igen. Mer om <a href="https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/configuration/overview?view=aspnetcore-10.0">Data Protection</a>.</p>
          <p>Planera byte av SAML-certifikat med IdP-administratören. Appen använder ett signeringscertifikat per profil. Uppdatera det manuellt när IdP:n byter aktiv nyckel och testa direkt.</p>
        </section>
        <section id="fel">
          <h2>Felsökning</h2>
          <h3>Inloggningen kunde inte verifieras</h3>
          <p>Börja om från Start i en enda flik. En SAML-begäran gäller i fem minuter, kan bara användas en gång och ersätts om du startar ett nytt försök. Ändringar av profilen eller omstart kan avbryta försöket.</p>
          <ul>
            <li><a href="#saml">SAML</a> · Jämför Issuer med IdP Entity ID, Audience med SP Entity ID och Destination samt Recipient med ACS. Kontrollera aktivt signeringscertifikat och serverns klocka.</li>
            <li><a href="#oidc">OIDC</a> · Kontrollera Authority, Client ID, hemlighetens status och giltighetstid. Vid redirect_uri-fel jämför du den registrerade adressen tecken för tecken med profilens returadress.</li>
          </ul>
          <h3>Webbplatsen svarar inte</h3>
          <p>Vid ERR_CONNECTION_REFUSED i Debug, kontrollera att projektet körs med F5 på rätt port. På IIS kontrollerar du webbplats, pool och HTTPS-bindning. Vid HTTP 400 kontrollerar du PublicOrigin och AllowedHosts.</p>
          <h3>IIS visar 500.30 eller 500.31</h3>
          <p>Kontrollera Hosting Bundle, .NET 10-runtime och datamappens rättigheter. Läs Windows Loggboken under Windows-loggar → Program. Undvik att logga formulär, biljetter och hemligheter.</p>
          <h3>Profiler saknas efter uppdatering</h3>
          <p>Kontrollera miljö, DataDirectory och poolidentitet innan du skapar nya profiler. Om en klienthemlighet inte kan läsas, kontrollera mappen Keys och återställ rätt nycklar eller ange hemligheten igen.</p>
          <a href="#topp">Till sidans början ↑</a>
        </section>
        </article></div>
        """, "Hjälp · Born Again Claims Web");
}
