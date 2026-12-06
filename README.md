# HTTP server sa Excel tabelom

Minimal API server prihvata samo POST JSON zahteve i zaključano dodaje redove u `Data/records.xlsx`.

## Pokretanje

```powershell
cd C:\Users\vojop\OneDrive\Desktop\vscode\httpServer
& "C:\Program Files\dotnet\dotnet.exe" run --no-launch-profile --urls "http://0.0.0.0:8080"
```

Promijeni API ključ u `appsettings.Development.json` prije produkcije:

```json
"ApiKey": "promijeni-ovaj-api-kljuc"
```

## Endpointi

### Status

```http
POST /api/status
X-API-Key: promijeni-ovaj-api-kljuc
```

### Dodavanje reda

```http
POST /api/records
X-API-Key: promijeni-ovaj-api-kljuc
Content-Type: application/json

{
  "ime": "Marko",
  "iznos": 1250,
  "napomena": "Primjer"
}
```

PowerShell primjer:

```powershell
$body = @{ ime = "Marko"; iznos = 1250 } | ConvertTo-Json
Invoke-RestMethod "http://127.0.0.1:8080/api/records" -Method Post -Headers @{ "X-API-Key" = "promijeni-ovaj-api-kljuc" } -ContentType "application/json" -Body $body
```

## Web QR skener

Posjeti `http://127.0.0.1:8080/` na računaru ili `http://LOKALNA-IP-ADRESA:8080/` sa telefona koji je na istoj Wi-Fi mreži.

Sajt omogućava:

- pokretanje kamere i skeniranje QR kodova
- slanje sadržaja QR koda POST zahtjevom na `/api/records`
- preuzimanje `records.xlsx` POST zahtjevom na `/api/records/download`
- potvrđeno brisanje svih podataka POST zahtjevom na `/api/records/clear`

Za pristup telefonu preko mrežne IP adrese obično je potreban HTTPS jer preglednici ograničavaju kameru na pouzdane izvore. Produkcija mora koristiti HTTPS sertifikat.

Za ovu demo verziju API ključ se privremeno unosi u pretraživaču. Za produkciju ga ne izlaži u JavaScriptu; umjesto toga koristi prijavu korisnika i server-side sesije ili cookie autentikaciju.

## Sigurnost i mreža

- `0.0.0.0` znači da server sluša svim mrežnim adapterima.
- Lokalne klijente testiraj adresom `http://127.0.0.1:8080`.
- Sa drugog uređaja na istoj mreži koristi lokalnu IPv4 adresu računara, npr. `http://192.168.1.50:8080`.
- Iz liste Windows mrežnih veza nadji IPv4 komandom:

```powershell
ipconfig
```

- Otvori ulazni port u Windows Defender Firewall-u: TCP, port `8080`.
- Za pristup preko interneta provjeri javnu IP adresu i omogući port-forwarding na ruteru: WAN port `8080` → privatna IPv4 adresa računara na port `8080`.
- HTTP preko interneta šalje API ključ i podatke nešifrirano. Za javni server obavezno se koristi HTTPS/TLS, revokovani API ključ i najbolja opcija je reverse proxy (npr. Caddy, IIS ili Nginx) uz Cloudflare Tunnel ili validan sertifikat.
- Za veču količinu istovremenih korisnika Excel nije baza podataka. U tom slučaju koristi SQL bazu, a Excel samo generiši kao izvoz.

## Excel ponašanje

Ako `Data/records.xlsx` ne postoji, server ga kreira sa tabom `Records`. Prvi JSON red kreira zaglavlja. Nastavak podataka na isti način dodaje nove redove. Istovremeni POST zahtevi se serializiraju zaključavanjem procesa upisa.
