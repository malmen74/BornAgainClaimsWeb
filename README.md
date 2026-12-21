# Born Again Claims Web

Diagnostik för en intern testmiljö. MockSAML är publik och låter användaren välja en testidentitet. Använd aldrig testresultatet för behörighetsbeslut. Håll webbplatsen intern och använd bara testdata.

## Starta i Visual Studio

Öppna MyClaimsWeb.sln, välj Debug och tryck F5. Visual Studio 2022 med SDK 9 använder .NET 9 i Debug. Release och IIS kräver .NET 10. Utvecklingsadressen är https://localhost:7214. Vid behov kan du köra dotnet dev-certs https --trust.

Öppna Profiler i sidhuvudet. Med Development, localhost och lokal anslutning är administrationen öppen för alla användare på datorn om AdminKey saknas. Sätt AdminKey även lokalt på en delad dator. Använd aldrig detta utvecklingsläge bakom en proxy eller på IIS.

## Profiler

Första gången databasen öppnas importeras Saml och eventuell konfigurerad Oidc från appsettings och övriga konfigurationskällor. En ny standardinstallation får MockSAML. Därefter gäller databasens profiler. Om du tar bort alla förblir listan tom. Gör ändringar i Profiler, inte i startvärdena.

Välj + SAML eller Kopiera på en befintlig profil. Ge kopian ett unikt namn. Ange SP Entity ID, IdP Entity ID, SSO-adress för HTTP Redirect och ett betrott publikt signeringscertifikat i PEM eller Base64. För en binär .cer-fil kan du använda följande i PowerShell.

    [Convert]::ToBase64String([IO.File]::ReadAllBytes('C:\Temp\signing.cer'))

Kontrollera certifikatet mot IdP:ns metadata. Klistra aldrig in en privat nyckel. Exportera SP-metadata från profillistan för registrering hos IdP:n. Alla SAML-profiler har samma ACS, PublicOrigin följt av /saml/acs (HTTP POST). Appen använder osignerade AuthnRequests och okrypterade assertions. Certifikatrotation är manuell. MockSAML-metadata finns på https://mocksaml.com/api/saml/metadata.

Välj + OIDC och ange namn, Client ID och betrodd HTTPS Authority. Spara och registrera den visade returadressen hos leverantören för authorization code med PKCE. Nya profiler får /signin-oidc/{id}. Importerad OIDC behåller /signin-oidc och Oidc:ClientSecret. Alternativt anger du klienthemligheten externt med det exakta konfigurationsnamnet som visas efter att profilen sparats. Exempel från projektmappen, ersätt REFERENS med profilens värde.

    dotnet user-secrets set "ProviderSecrets:REFERENS" "hemlighet"

På IIS används motsvarande miljövariabel ProviderSecrets__REFERENS. Starta om efter ändrade miljövariabler eller hemligheter. En kopia får en egen referens. Rensa externa hemligheter separat när en profil tas bort. Vyn visar ID-token, inte access token eller UserInfo.

### Client Secret

Ange ett valfritt Client Secret direkt i OIDC-profilen. Efter att du sparat visas bara status. Lämna fältet tomt för att behålla det sparade värdet. Skriv ett nytt för att ersätta det. Kryssa i Ta bort sparad hemlighet och spara för att återgå till extern konfiguration. Saknas en extern hemlighet används ingen. En kopia får ingen hemlighet. Kontrollera alltid Authority innan du sparar. Om du byter Authority eller Client ID måste du ange en ny hemlighet eller rensa den gamla, inklusive eventuell extern källa. En radering i appen återkallar inte hemligheten hos leverantören.

Appen uppgraderar automatiskt SQLite till schemaversion 3 vid första start. Ta en säkerhetskopia innan uppgradering. ASP.NET Core Data Protection krypterar hemligheten per profil. På Windows sparas nycklar i Keys under datamappen och skyddas med DPAPI för datorn. Begränsa läsning och skrivning i hela datamappen till appens identitet och behöriga administratörer. Säkerhetskopiera även Keys och behåll äldre nycklar. Vid flytt till en annan dator behöver du normalt ange hemligheterna igen. Om nycklarna saknas måste du återställa dem eller ersätta hemligheten. Appen växlar inte automatiskt till en extern hemlighet vid dekrypteringsfel.

## IIS och SQLite

1. Installera IIS och .NET 10 Hosting Bundle. Skapa en separat programpool med No Managed Code, en arbetarprocess och anonym IIS-autentisering. Bind en egen webbplatsrot till HTTPS. Appen kräver direkt HTTPS och stödjer inte virtuell underkatalog.
2. Packa upp MyClaimsWeb-IIS.zip i webbplatsroten. Vid egen publicering använder du dotnet publish MyClaimsWeb -c Release -o publish från lösningsmappen med SDK 10.
3. Ange PublicOrigin, exempelvis https://claims.example.org utan avslutande snedstreck, och AllowedHosts, exempelvis claims.example.org. Ange eventuell port bara i PublicOrigin. Bevara serverns inställningar vid uppgradering.
4. Skapa C:\ProgramData\BornAgainClaimsWeb och ge IIS AppPool\DIN_POOL rättigheten Ändra på den mappen. Webbplatsmappen behöver bara läsrättighet. Välj vid behov en egen absolut sökväg via DataDirectory utanför webbplatsen, separat per installation. Använd en lokal disk.
5. Sätt miljövariabeln AdminKey för appens process till en unik slumpmässig hemlighet med minst 32 tecken. Förvara nyckeln i en lösenordshanterare. Starta om programpoolen. Öppna /admin och ange nyckeln. Utan nyckel är administrationen stängd i Production. Lås administrationen separat efter användning. Administratörssessionen gäller i 15 minuter.

SQLite och dess inbyggda bibliotek ingår i publiceringen. Filen BornAgainClaims.db skapas automatiskt. I Development är standardmappen %LOCALAPPDATA%\BornAgainClaimsWeb. I Production används %ProgramData%\BornAgainClaimsWeb. Databasen är separat från publiceringspaketet och innehåller profiluppgifter, krypterade klienthemligheter och publika certifikat. Skydda mappen med filrättigheter. För säkerhetskopiering, stoppa appen och kopiera hela databasmappen inklusive eventuella journalfiler. Spara externa hemligheter separat. Ta backup före uppgradering. Schemat versionshanteras vid uppstart.

## Sessioner

Profiler kan ändras utan omstart i en enda appinstans. Börja om inloggningen efter en profiländring. SAML-begäran gäller i fem minuter. Nytt SAML-försök i samma webbläsare ersätter föregående. Biljetter och claims lagras i serverns minne i högst tio minuters giltighetstid. Omstart förlorar sessioner. Utloggning avslutar den lokala testsessionen. IdP-session och administratörssession är separata. Undvik loggning av HTTP-innehåll och delning av råa biljetter.


## Utloggning hos IdP:n

Logga ut lokalt avslutar endast testsessionen. Logga ut här och hos IdP:n startar dessutom utloggning hos leverantören och kan påverka andra tjänster. Lås administrationen separat. Befintliga tokens återkallas inte. Windows-integrerad autentisering kan direkt logga in dig igen.

SAML: Lägg in IdP:ns SingleLogoutService för HTTP-Redirect i profilen, spara och ladda ned SP-metadata igen. Registrera det publika SP-certifikatet och utloggningsadressen PublicOrigin följt av /saml/logout hos IdP:n. För AD FS använder du Signature och Endpoints i befintlig Relying Party Trust. Låt det befintliga IdP-certifikatet i appen vara kvar. SAML-utloggningen kräver NameID och initieras från appen. Utan SLO-adress erbjuds bara lokal utloggning.

Appens eget signeringscertifikat skapas vid första exporten för en SLO-profil eller första utloggningen, gäller i två år och används för alla SAML-profiler i samma installation. Skydda och säkerhetskopiera SamlLogout.protected i datamappen tillsammans med Keys. Följ hjälpsidans anvisningar för förnyelse.

OIDC: Registrera den exakta adressen efter utloggning som visas i den sparade profilen. Leverantören behöver stödja end_session_endpoint. Appen skickar id_token_hint. Undvik att logga URL-frågesträngar med känsliga uppgifter. Starta en ny inloggning efter profiländringar.
