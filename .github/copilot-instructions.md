# Radna pravila projekta

- Projekat je ASP.NET Core .NET 10 Minimal API server.
- Server mora ostati POST-only za podatke i statusne operacije.
- API ključ se šalje u headeru `X-API-Key`.
- Excel upis mora ostati zaključan koristeći SemaphoreSlim radi zaštite od istovremenog pisanja.
- Excel datoteka je `Data/records.xlsx`, a tabela se zove `Records`.
- Ne logovati API ključ ili lozinke.
- Ne dodavati GET endpoint za unos podataka.
- Za produkcijsku mrežnu publiku koristiti HTTPS/TLS.
- Kompilaciju provjeravati `C:\Program Files\dotnet\dotnet.exe build . --nologo`.
