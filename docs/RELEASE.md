# Przygotowanie wydania

Zainstaluj .NET 10 SDK, MSVC x64 i Git. Pobierz przypięte źródła i nagłówki:

```powershell
git clone https://github.com/TommyWabg/Switch2Connect .research/Switch2Connect
git -C .research/Switch2Connect checkout 39df8dbaad6bdb97dd1266384a79209a0543b798
git clone https://github.com/CyberSys/scs-sdk-plugin .research/scs
git -C .research/scs checkout 3bc19e1b26dfb30afea30bfa3924be3c854f9c98
.\bridge\Prepare-Switch2Connect.ps1 -Source .research/Switch2Connect
```

W `.research/Switch2Connect-Haptic/.python311/tools` umieść 64-bitową dystrybucję Python 3.11.9 z Tcl/Tk, np. pakiet NuGet Python 3.11.9 z dodanymi plikami z oficjalnego pakietu Tcl/Tk tej samej wersji. Przygotuj virtualenv `.venv` tym samym interpreterem:

```powershell
.\.research\Switch2Connect-Haptic\.python311\tools\python.exe -m venv .research/Switch2Connect-Haptic/.venv
.\bridge\Install-BridgeDependencies.ps1
.\Package.ps1 -Version 1.0.0 -Notes 'Opis zmian'
```

Skrypt pakowania pobiera kod komponentu i domyślną konfigurację z archiwum przypiętego commitu upstream. Używa lokalnego środowiska wyłącznie jako źródła bibliotek wykonawczych. Klucz prywatny jest wymagany z katalogu wydawniczego poza repozytorium i musi odpowiadać kluczowi publicznemu w `app/update-public.pem`.

Po weryfikacji publikuj tylko `HapticEngineSetup.exe`, `update.json` i `update.sig` z właściwego katalogu wersji:

```powershell
gh release create v1.0.0 dist/releases/1.0.0/HapticEngineSetup.exe dist/releases/1.0.0/update.json dist/releases/1.0.0/update.sig --repo Sskyem/haptic-engine --title 'Haptic Engine 1.0.0' --notes 'Opis zmian'
```

| Test | Oczekiwany wynik |
| --- | --- |
| `HapticEngineSetup.exe --verify` | Instalator wypakowuje payload w katalogu tymczasowym i uruchamia test importu dołączonego komponentu. |
| Dwa kolejne stabilne wydania | Starsza wersja rozpoznaje podpisane nowsze wydanie, pobiera instalator i zachowuje profile po instalacji. |
| Utrata telemetrii lub sterowania | Efekty z ETS2 wygasają, a harmonogram oddaje kontrolę zwykłym wibracjom. |
| Fizyczny kontroler | Przyciski działają w ETS2, oba aktuatory reagują osobno i połączenie wznawia się przez Bluetooth. |
