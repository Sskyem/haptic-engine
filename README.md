# Haptic Engine

Aplikacja Windows 11 x64 dla Euro Truck Simulator 2 i kontrolera Nintendo Switch 2 Pro Controller połączonego przez systemowy Bluetooth. Haptic Engine mapuje telemetrię SCS na natywne ramki HD Rumble 2 wysyłane przez Switch2Connect.

## Instalacja

1. Pobierz **HapticEngineSetup.exe** z [GitHub Releases](https://github.com/Sskyem/haptic-engine/releases/latest) i uruchom instalator. Haptic Engine pojawi się w menu Start i w ustawieniach zainstalowanych aplikacji Windows.
2. Przy pierwszym przejściu zakończ poprzedni Switch2Connect z zasobnika i wyłącz jego osobny autostart, jeśli jest aktywny. Instalator przejmuje dostępną konfigurację Microsoft Store lub AppData do własnego katalogu ustawień. Wcześniejsze profile Haptic Engine pozostają dostępne.
3. Uruchom Haptic Engine. Aplikacja używa **System BLE + USBIP + Switch2**. W **Controller** zobaczysz stan sterownika i kontrolera. Jeśli Windows nie ma sterownika USBIP, użyj instalatora używanego wcześniej z Switch2Connect. Sparuj kontroler w ustawieniach Bluetooth Windows w razie potrzeby.
4. W **Games** wskaż ETS2 i wybierz **Zainstaluj wtyczkę** przy zamkniętej grze. DLL trafia do `bin/win_x64/plugins/haptic_ets2.dll`. Następnie przetestuj oba aktuatory w **Controller** i uruchom ETS2. Steam Input może mapować wystawiony kontroler wirtualny.
5. W **Settings → Aktualizacje** sprawdzisz wersję i zobaczysz postęp pobierania w procentach oraz MiB. Zamknij ETS2 przed instalacją. Instalator wyświetla etap pracy, a po restarcie aplikacja potwierdza aktualizację. Wymaganą wymianę DLL ETS2 aplikacja pokazuje osobno w **Games**.

Aplikacja instaluje się na koncie użytkownika, a jej ustawienia i logi znajdują się w `%LOCALAPPDATA%\Haptic Engine`. Możesz odinstalować aplikację z ustawień Windows. Aby odinstalować DLL z katalogu gry, najpierw użyj **Usuń wtyczkę** w zakładce **Games**.

## Budowanie wydań

`Build.ps1` buduje aplikację i wtyczkę. `Package.ps1 -Version 1.0.0` składa z nich samodzielny instalator, dołącza przygotowany runtime i weryfikuje import komponentu Bluetooth. Wymaga przypiętego repozytorium Switch2Connect, nagłówków SCS i lokalnego środowiska opisanego w [instrukcji wydawniczej](docs/RELEASE.md).

Manifest podpisuje się kluczem RSA poza repozytorium. Klucz publiczny jest osadzony w aplikacji. Po udanym pakowaniu trzy pliki wydania znajdują się w `dist/releases/<wersja>`. Przed publikacją testuj instalator poleceniem `HapticEngineSetup.exe --verify`.

## Efekty i ograniczenia

| Efekt | Sygnał |
| --- | --- |
| Silnik na biegu jałowym | Delikatna, okresowa praca przy małej prędkości i niskich obrotach bez gazu |
| Gazowanie na postoju | Amplituda i częstotliwość rosną wraz z efektywnym gazem i RPM. Drgania opadają z obrotami po puszczeniu gazu |
| Silnik podczas jazdy z gazem | Obroty i efektywna wartość gazu. Poprzednie ustawienia efektu jazdy są używane dla tego trybu |
| Silnik podczas jazdy bez gazu | Lżejsze drgania zależne od obrotów. Osobna regulacja i wyłącznik |
| Rozruch i gaszenie | Przejście przez próg RPM. Rozruch jest symulacją pracy rozrusznika |
| Zmiana biegu | Zmiana biegu skrzyni z pominięciem wejścia na luz |
| Nawierzchnia | Symulacja z prędkości, przyspieszenia pionowego i zmian identyfikatora materiału pierwszego koła. Identyfikator nie stanowi uniwersalnej klasy asfaltu lub żwiru |
| Zawieszenie | Symulacja z pionowego przyspieszenia ciężarówki |
| Kolizja | Symulacja przy wzroście uszkodzenia podwozia i jednoczesnym przyspieszeniu wzdłużnym |
| Hamowanie, hamulec silnikowy, retarder | Trzy oddzielne kanały SCS i trzy obwiednie |
| Kierunkowskazy | Impuls na zboczu zapalenia rzeczywistej lampy, po odpowiedniej stronie |

Do rozróżnienia pedału i tempomatu potrzebna jest aktualna wtyczka. Z poprzednią DLL aplikacja rozróżnia efekt po wartości efektywnej gazu.

Krawężniki, ABS i poślizg pominięto. Użyte kanały nie pozwalają wiarygodnie klasyfikować krawężnika lub aktywacji ABS. Obliczenie poślizgu wymaga również poprawnego powiązania promienia koła, kierunku ruchu i kontaktu z podłożem. Pauza, menu bez aktywnego kanału prędkości i utrata ramek wyłączają efekty. Tester uruchamia ręczne, krótkie efekty także poza grą.

## Kompilacja i testy

Wymagania kompilacji to .NET 10 SDK, MSVC x64 i katalog nagłówków SCS Telemetry SDK. Skrypt domyślnie korzysta z nagłówków SDK 1.12 w repozytorium CyberSys, z którym wykonano test kompilacji. Własną ścieżkę można przekazać przez `-Sdk`.

```powershell
git clone https://github.com/CyberSys/scs-sdk-plugin .research/scs
git -C .research/scs checkout 3bc19e1b26dfb30afea30bfa3924be3c854f9c98
.\Build.ps1 -SelfContained
$test = Start-Process .\dist\HapticEngine.exe -ArgumentList --self-test -PassThru -Wait
$test.ExitCode
python tests/test_ipc.py
.\Measure.ps1 -Seconds 20
```

Kompilacja może pobrać pakiety uruchomieniowe z NuGet. Testy obejmują miks, niezależność stron, ogranicznik amplitudy, import profili, wywołania DLL zgodne z ABI SCS oraz zachowanie mostu po wygaśnięciu sterowania. Testy programowe używają syntetycznych wartości wyłącznie w procesie testowym.

## Wyniki weryfikacji

- Samodzielny EXE Windows x64 i DLL wtyczki zbudowano lokalnie. Test miksera i profili oraz trzy testy IPC zakończyły się powodzeniem.
- Pomiar zminimalizowanego EXE przez 20,01 s na 12 procesorach logicznych, przy zamkniętej grze i bez aktywnego mostu, wykazał **0,0585% całkowitego CPU**, **52,07 MiB working set** i **13,04 MiB pamięci prywatnej**. Pomiar obejmuje proces Haptic Engine.
- Do weryfikacji na stanowisku z ETS2 i kontrolerem pozostają akceptacja wtyczki przez grę, fizyczne HD Rumble 2, opóźnienie i ponowne połączenie Bluetooth, standardowe wibracje po sesji oraz zużycie zasobów podczas jazdy. Kopię Switch2Connect zweryfikowano składniowo, a most sprawdzono oddzielnie przez UDP na testowym obiekcie kontrolera.

Zobacz [dokumentację techniczną](docs/ARCHITECTURE.md).
