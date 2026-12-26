# Blob Chat Storage

[English](README.md) · **Polski** · [Protokół transferu](docs/TRANSFERS.md) · [Testy](docs/TESTING.md)

Serwer załączników do czatu. Gdy odświeżysz kartę albo uruchomisz API ponownie, przeglądarka sprawdzi, które części pliku dotarły. Wyśle brakujące fragmenty i pozwoli pobrać gotowy plik. Do pierwszej próby wystarczą lokalna baza SQLite i przykładowy zapis wędrówki.

**[Sprawdź licznik siedmiu bajtów](https://app.aidamian.uk/portfolio/#pl/transfer)**. Ostatnia część pliku już dotarła. Potwierdź `abc`, a potem ponownie `g`. Sprawdź, czego jeszcze brakuje. Przykład działa bez wysyłania pliku.

![Wstrzymana wysyłka szlak.csv. Serwer potwierdził 32 KiB z 246,1 KiB, czyli 13 procent.](docs/images/transfer.png)

## Ostatnia część może dotrzeć pierwsza

Plik ma siedem bajtów. Dzielimy go na części o długości trzech, trzech i jednego bajtu. Ile danych odebrał serwer, jeśli najpierw dostał ostatnią część? Sprawdź to w konsoli. Kalkulator korzysta z tej samej funkcji co API i oba interfejsy.

`dotnet run --project BlobChatStorage.ConsoleTest -- 7 3 2`

`dotnet run --project BlobChatStorage.ConsoleTest -- --json 7 3 2 0 2`

Pierwsze polecenie zwróci **1 z 7 bajtów (14,3%)**. W drugim potwierdzenie części 2 pojawia się dwukrotnie. Wynik to nadal **4 z 7 bajtów**. Brakuje części 1. Kalkulator działa lokalnie. Podaj kolejno rozmiar pliku, rozmiar części i numery odebranych części, licząc od zera.

**Sprawdź na Androidzie.** W przykładzie 7 bajtów podzielonych po 3 wybierz **Odbierz ostatnią**, a potem **Część 1**. Zaznaczone pola na pasku odpowiadają długościom odebranych części. Przyciski są numerowane od 1, a argumenty w konsoli od 0.

[Próba na Androidzie i kompilacja](docs/ANDROID.md#po-polsku) · [Wspólny pasek postępu](src/BlobChatStorage.UI/TransferMeter.razor)

## Uruchom w przeglądarce

Użyj świeżej kopii repozytorium i SDK .NET 11. Wybierz lokalne środowisko bez nadpisanych ustawień bazy. W głównym katalogu projektu przywróć pakiety i zbuduj rozwiązanie.

`dotnet restore BlobChatStorage.slnf --locked-mode`

`dotnet build BlobChatStorage.slnf -c Release --no-restore`

W nowym profilu przygotuj dwa lokalne ustawienia podpisu. Polecenie dopisuje tylko brakujące wartości w magazynie deweloperskim .NET poza repozytorium. Nie tworzy kont.

`dotnet run --project src/BlobChatStorage.Api -c Release --no-build --launch-profile demo -- --init-local`

Uruchom API pod adresem `http://localhost:5139`. Profil demonstracyjny pozwala na anonimowe transfery. Używaj go na komputerze lokalnym z plikami testowymi.

`dotnet run --project src/BlobChatStorage.Api -c Release --no-build --launch-profile demo`

Przykład korzysta z SQLite. [Instrukcja konfiguracji](docs/LOCAL_SETUP.md) opisuje również istniejący magazyn, opcjonalne konto administratora i PostgreSQL.

W drugim terminalu uruchom klienta, a następnie otwórz stronę.

`dotnet run --project src/BlobChatStorage.BlazorWasm -c Release --no-build --launch-profile demo`

[Otwórz klienta na localhost:51739](http://localhost:51739)

1. Wybierz **Wyślij jedną część**. Gdy dotrze pierwsza część pliku `szlak.csv`, zobaczysz 13%.
2. Odśwież tę samą kartę. Możesz również zatrzymać API i uruchomić je ponownie z tym samym katalogiem danych.
3. Wybierz **Wznów wysyłkę**, a po scaleniu części **Pobierz plik**.
4. W zakładce **Podział pliku** zmieniaj kolejność odbioru bez wysyłania danych. [Zobacz widok mobilny](docs/images/mobile.png).

Jeśli wysyłasz własny plik, po odświeżeniu wskaż go ponownie. Klient sprawdzi zgodność zawartości. Zamknięcie karty może wyczyścić zapis sesji. Widok w przeglądarce obsługuje jeden plik do 32 MiB. [Przewodnik po transferze](docs/TRANSFERS.md) opisuje wznawianie, katalog danych i zachowanie przy wyłączonej pamięci przeglądarki.

## Od pytania do testu

| Pytanie | Gdzie sprawdzić |
| --- | --- |
| Co się dzieje przed pierwszą wysyłką? | [Konfiguracja](src/BlobChatStorage.Api/StartupSettings.cs) i [testy startu](tests/BlobChatStorage.Api.Tests/StartupTests.cs) obejmują nowy magazyn i powtórne uruchomienie. |
| Jak klient oblicza postęp? | [Plan i potwierdzone części](src/BlobChatStorage.Core/Models/TransferPlan.cs) |
| Co, jeśli część dotrze dwa razy? | [Zapis potwierdzenia](src/BlobChatStorage.Core/Services/SqliteChunkedUploadService.cs) i [testy równoległych operacji](tests/BlobChatStorage.Core.Tests/Services/ResumableTransferTests.cs) |
| Co, jeśli serwer zapisze plik, ale odpowiedź zaginie? | [API](src/BlobChatStorage.Api/TransferResponses.cs) zwraca przy ponowieniu ten sam identyfikator. [Test przeglądarki](tests/browser/transfer.cjs) przerywa odbiór rzeczywistej odpowiedzi. |
| Czy wygaśnięcie jednego załącznika usuwa drugi? | [Magazyn](src/BlobChatStorage.Core/Services/SqliteBlobService.cs) sprawdza pozostałe odwołania przed usunięciem wspólnej zawartości. |
| Co po restarcie w trakcie przygotowywania miniatur? | [Lokalna kolejka](docs/BACKGROUND_QUEUE.md) pamięta etap pracy. [Testy integracyjne](tests/BlobChatStorage.Api.Tests/TransferApiTests.cs) ponownie uruchamiają aplikację i sprawdzają pliki. |
| Czy podgląd zgadza się z opisem? | [Testy mediów](tests/BlobChatStorage.Core.Tests/Services/MediaRoundTripTests.cs) odczytują format i wymiary gotowych obrazów oraz filmów. |

## Zakres

Rozwiązanie obejmuje ASP.NET Core, EF Core, SQLite, SignalR, Blazor WebAssembly, bibliotekę współdzielonych komponentów Razor, klienta konsolowego i dwa projekty testowe. Opcjonalna aplikacja MAUI udostępnia kalkulator offline i wymaga narzędzi dla wybranej platformy. Mały kalkulator w katalogu głównym działa niezależnie od interaktywnego klienta w `src/`.

Obrazy obsługuje Magick.NET, a pliki tekstowe GZip. Do przetwarzania filmów serwer potrzebuje FFmpeg i ffprobe. Przykład z CSV działa bez tych narzędzi. [Instrukcja testów](docs/TESTING.md) obejmuje również media, restarty i przeglądarki.

Przykłady dotyczą jednego magazynu lokalnego. Nie sprawdzają wydajności produkcyjnej, usług zewnętrznych ani współpracy wielu hostów. [Spis dokumentacji](docs/README.md) rozdziela aktualne instrukcje od wcześniejszych planów i notatek wdrożeniowych.
