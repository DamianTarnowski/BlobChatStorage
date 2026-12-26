# Testy lokalne

[Start po polsku](../README.pl.md) · [English quickstart](../README.md) · [Działanie transferu](TRANSFERS.md) · [Przetwarzanie w tle](BACKGROUND_QUEUE.md)

Poniższe polecenia wykonuj w głównym katalogu projektu. Wymagają SDK .NET 11. Filtr `BlobChatStorage.slnf` buduje osiem projektów bez narzędzi mobilnych. Pierwsze przywrócenie pakietów potrzebuje dostępu do NuGet.

## Rdzeń i API

Testy logowania tworzą konta w tymczasowej bazie. Przed wywołaniem poleceń ustaw w bieżącym terminalu `BLOBCHAT_TEST_PASSWORD` na osobne hasło testowe o długości przynajmniej sześciu znaków. W PowerShell 7 użyj poniższego polecenia.

```powershell
$env:BLOBCHAT_TEST_PASSWORD = Read-Host "Hasło do testów Identity" -MaskInput
```

W Bash możesz wczytać wartość bez jej wyświetlania.

```bash
read -r -s -p "Hasło do testów Identity " BLOBCHAT_TEST_PASSWORD
printf '\n'
export BLOBCHAT_TEST_PASSWORD
```

Teraz uruchom oba zestawy testów.

```sh
dotnet restore BlobChatStorage.slnf --locked-mode
dotnet build BlobChatStorage.slnf -c Release --no-restore -warnaserror
dotnet test tests/BlobChatStorage.Core.Tests -c Release --no-build
dotnet test tests/BlobChatStorage.Api.Tests -c Release --no-build
```

Testy wideo uruchamia się osobno przez ustawienie `BLOBCHAT_TEST_FFMPEG=1` przed obydwoma poleceniami `dotnet test`. Potrzebują `ffmpeg` i `ffprobe` w ścieżce wyszukiwania programów oraz kodowania H.264 przez libx264. Tworzą krótkie syntetyczne nagrania na miejscu. Bez zmiennej środowiskowej te przypadki zostaną pominięte.

```powershell
$env:BLOBCHAT_TEST_FFMPEG = '1'
```

```sh
export BLOBCHAT_TEST_FFMPEG=1
```

Po teście usuń zmienną za pomocą `Remove-Item Env:BLOBCHAT_TEST_PASSWORD` w PowerShell albo `unset BLOBCHAT_TEST_PASSWORD` w Bash.

[Testy rdzenia](../tests/BlobChatStorage.Core.Tests/Services) obejmują rzeczywiste pliki, osobne połączenia SQLite i nieudane zapisy metadanych. [Fabryka API](../tests/BlobChatStorage.Api.Tests/BlobApiFactory.cs) tworzy oddzielny katalog i własne ustawienia podpisu na czas procesu. [Testy uruchomienia](../tests/BlobChatStorage.Api.Tests/StartupTests.cs) obejmują pusty profil, niepełną konfigurację, ponowne otwarcie bazy i zachowanie roli istniejącego użytkownika. Nie trzeba uruchamiać `--init-local` przed testami. [Instrukcja uruchomienia serwera](LOCAL_SETUP.md) opisuje ten krok dla pracy ręcznej.

| Czego szukasz | Otwórz |
| --- | --- |
| Powtórzenie tej samej części i równoległa finalizacja | [ResumableTransferTests](../tests/BlobChatStorage.Core.Tests/Services/ResumableTransferTests.cs) |
| Wygaśnięcie jednego z dwóch załączników i granice okresu przywracania | [ResumableTransferTests](../tests/BlobChatStorage.Core.Tests/Services/ResumableTransferTests.cs) |
| Obrót zdjęcia, format podglądu, rozdzielczość zakodowanego filmu | [MediaRoundTripTests](../tests/BlobChatStorage.Core.Tests/Services/MediaRoundTripTests.cs) |
| SignalR, wznowienie po restarcie i niedokończona praca w tle | [TransferApiTests](../tests/BlobChatStorage.Api.Tests/TransferApiTests.cs) |

## Przeglądarki

Po kompilacji z poprzedniej sekcji użyj Node.js 22 lub nowszego, npm i przeglądarek Playwright. Polecenie publikacji zapisuje klienta lokalnie w `artifacts/browser`. Instalacja trzech silników wymaga pobrania ich plików. W systemie Linux zadbaj również o biblioteki systemowe wymagane przez wybrane silniki.

```sh
dotnet publish src/BlobChatStorage.BlazorWasm -c Release --no-restore -o artifacts/browser
cd tests/browser
npm ci --ignore-scripts
npx playwright install chromium firefox webkit
npm test -- chromium firefox webkit
cd ../..
```

W katalogu `tests/browser` samo `npm test` uruchamia Chromium. [Kod uruchomieniowy](../tests/browser/fixture.cjs) otwiera tymczasowy serwer plików i prawdziwe API na adresach pętli zwrotnej. Używa osobnego katalogu danych. Nie uruchamiaj wcześniej aplikacji ręcznie. Przed kolejnym przebiegiem po zmianach w kodzie przebuduj API oraz ponownie opublikuj klienta do katalogu testowego.

[Scenariusz](../tests/browser/transfer.cjs) sprawdza między innymi następujące zachowania.

1. Przed pierwszym kliknięciem klient nie wysyła danych do API.
2. Po odświeżeniu karty dokończenie przykładowego CSV nie wysyła ponownie pierwszej części.
3. Po restarcie API plik o tej samej nazwie i wielkości, lecz zmienionej zawartości, zostaje odrzucony. Po wskazaniu oryginału pobrane bajty zgadzają się z wejściem.
4. Wstrzymanie działa także podczas zawieszonego żądania. Anulowana sesja nie wraca po ponownym odświeżeniu.
5. Utrata odpowiedzi po zapisaniu pliku pozwala odzyskać wynik przez odczyt stanu bez ponownego scalenia.
6. Kontrole axe dla wybranych reguł WCAG A i AA oraz pomiary szerokości obejmują widoki od 320 do 1440 px. Te kontrole nie zastępują ręcznego testu z czytnikiem ekranu.
7. Test paska mierzy szerokość każdego segmentu, sumę wypełnienia i znacznik ostatnich dwóch bajtów. Sprawdza też ponowny wybór pliku, powrót fokusu i granicę 16 384 części. W Chromium kontroluje dodatkowo wysyłkę w trybie wymuszonych kolorów.

## Pozostałe aplikacje

Kalkulator w [katalogu głównym](../BlobChatStorage.ConsoleTest/Program.cs) ma własny projekt bez pakietów aplikacji. Polecenie `dotnet run --project BlobChatStorage.ConsoleTest -- --help` pokazuje składnię. Proces zwraca kod 2 dla błędnego rozmiaru lub numeru części.

[Aplikacja MAUI](../src/BlobChatStorage.MauiApp) korzysta z tego samego [kalkulatora Razor](../src/BlobChatStorage.UI/TransferPlanner.razor), który widzisz w przeglądarce na stronie `/plan`. Jej kompilacja wymaga odpowiednich narzędzi platformowych. Testy przeglądarkowe nie sprawdzają zachowania urządzenia mobilnego.

[Osobna próba w trybie samolotowym na emulatorze Androida](ANDROID.md#po-polsku)
