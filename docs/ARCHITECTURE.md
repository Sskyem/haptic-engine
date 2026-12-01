# Architektura Haptic Engine

`Runtime` wybiera pierwszy uruchomiony i włączony moduł, zachowuje ostatni profil gry i wykonuje pętlę w osobnym wątku. `Mixer` przyjmuje wyłącznie parametry haptyczne. `IController` przesyła ostatni wynik lub oddaje sterowanie. `Config` zapisuje lokalne JSON w wersji 1 po zmianie ustawień i chroni plik o nieobsługiwanej wersji do jawnego resetu. Interfejs WinForms odczytuje migawkę stanu; poza widocznym oknem timer UI jest wyłączony.

## Przepływ danych

1. Natywna wtyczka subskrybuje udokumentowane kanały SDK. Zdarzenie końca ramki publikuje spójny zestaw bieżących wartości, a pauza i zamknięcie publikują stan nieaktywny. Wysyłka jest nieblokująca.
2. `Ets2` nasłuchuje UDP IPv4 na `127.0.0.1:38726`, sprawdza aktualność do 175 ms i mapuje próbki na sygnały ciągłe lub impulsy. Poprzedni stan jest czyszczony podczas pauzy i utraty strumienia.
3. `Mixer` przetwarza obwiednie ciągłe, impulsy, serie, modulację okresową i szum. W każdej stronie wybiera dominującą częstotliwość dla każdego z dwóch pasm na podstawie amplitudy i priorytetu. Dodaje tylko część tła; wygładza amplitudy i normalizuje sumę do 720 jednostek przed globalnym wzmocnieniem.
4. `ManagedController` wysyła stereo przez odziedziczone strumienie procesu pomocniczego. Proces działa bez własnego GUI. Most wybiera wyłącznie Pro Controller 2 przez systemowy Bluetooth. Używa istniejącej ścieżki `VibrationData → _native_rumble_send_worker → set_vibration` oraz istniejącego mechanizmu pojedynczej wysyłki w toku. W tym czasie standardowy harmonogram pomija własną wysyłkę dla tego urządzenia. Po zwolnieniu sterowania most nadaje do trzech ramek zerowych i oddaje harmonogram zwykłej obsłudze.
5. W razie przerwania procesu Haptic Engine blokada w Switch2Connect wygasa po 125 ms od ostatniego pakietu. Czas zatrzymania zależy również od bieżącego zapisu Bluetooth i aktywności samego procesu Switch2Connect.

## Ograniczenia protokołu i decyzje integracyjne

Switch2Connect obsługuje maksymalnie dwie składowe na stronę i koduje trzy kolejne sloty w pakiecie. Most powiela bieżącą próbkę w trzech slotach, z docelowym krokiem około 15 ms. WinForms udostępnia kody częstotliwości 1–511; nie przelicza ich na herce. Zastosowany podział poniżej i powyżej 256 jest decyzją miksera. Wartości krańcowe i subiektywna siła efektów wymagają strojenia fizycznego.

Interfejs lokalny jest rozszerzeniem Switch2Connect. Jego potwierdzenie oznacza obecność widocznego dla Switch2Connect kontrolera Bluetooth i konfiguracji kontrolera wirtualnego. Nie potwierdza odebrania ramki przez aktuator. Wtyczka ETS2 wysyła tylko przez loopback. W pakiecie instalacyjnym komponent Bluetooth otrzymuje ramki przez prywatne strumienie procesu, a starszy transport UDP służy wyłącznie testom i kopii deweloperskiej.

Kod Switch2Connect jest źródłem ścieżki Bluetooth i limitów formatu. `pro2input` dostarcza użytecznego porównania pięciobajtowego formatu aktuatora i transportu BLE; jego odrębna warstwa wejścia i emulacji nie jest potrzebna. CyberSys przedstawia model telemetrii oparty o pamięć współdzieloną. Tu własna lekka DLL używa tych samych udokumentowanych nagłówków SCS i lokalnego UDP, dzięki czemu łatwo rozróżnić aktualną sesję, pauzę i brak nadawcy.

- [Switch2Connect, przypięty kod kontrolera](https://github.com/TommyWabg/Switch2Connect/blob/39df8dbaad6bdb97dd1266384a79209a0543b798/src/controller.py)
- [pro2input, specyfikacja techniczna](https://github.com/packed7Ice/pro2input/blob/0c7bdebbe4d8d3e192c7e0d9e9f898d2baa8509a/docs/TECHNICAL_SPEC.md)
- [CyberSys, kod wtyczki i nagłówki SCS](https://github.com/CyberSys/scs-sdk-plugin/tree/3bc19e1b26dfb30afea30bfa3924be3c854f9c98)
- [SCS Telemetry SDK](https://modding.scssoft.com/wiki/Documentation/Engine/SDK/Telemetry)

## Dodawanie kolejnej gry

Zaimplementuj `IGameIntegration` i zarejestruj moduł raz w tablicy `Runtime.Games`. Lista gier i edytor efektów korzystają z właściwości modułu. Przygotuj własny adapter SDK lub zdarzeń.

```csharp
// Fragment szablonu wewnątrz implementacji IGameIntegration.
public IReadOnlyList<Effect> Effects { get; } =
[
    new("wind", "Wiatr", Pattern.Rough, 275, 410, .35),
    new("landing", "Przyziemienie", Pattern.Pulse, 70, 165, .50, Priority: 4, Duration: 180)
];

// Wywołaj podczas Poll, po walidacji źródła i czasu próbki.
void Apply(Mixer mixer, double windLevel, double windPitch, bool justLanded)
{
    mixer.Set(Effects[0], windLevel, windPitch);
    if (justLanded) mixer.Set(Effects[1], .8);
}
```

Nadaj efektom stabilne identyfikatory. Definicje dostarczają wartości domyślne, zakres częstotliwości, wzorzec, siłę, priorytet i czas impulsu. GUI automatycznie zapisuje w profilu włączenie, wzmocnienie i edytowalny zakres kodów. `Set` przyjmuje znormalizowane wejścia i opcjonalną stronę. Efekt ciągły odświeżaj w `Poll`, a impuls wywołuj tylko na zboczu zdarzenia. W przypadku utraty danych lub pauzy zwracaj `false`. `Reset` czyści historię i zamyka połączenie. `Running` odpowiada za wykrywanie procesu, `Discover` i `IsInstalled` za obecność gry, a `PluginPath` i `PluginFile` określają plik integracyjny.

Testuj moduł bez kontrolera przez podstawienie kolejki udokumentowanych próbek do mappera oraz odczyt `Mixer.Render`. Sprawdź zmianę stanu, oba aktuatory, pauzę i brak świeżych danych. Dla fizycznego testu obserwuj osobno pracę lewej i prawej strony, ponowne połączenie, działanie przycisków podczas sesji oraz standardowe wibracje po jej zakończeniu.
