# Praca w tle po zapisaniu pliku

[Transfery](TRANSFERS.md) · [Testy](TESTING.md) · [Dokumentacja](README.md)

Pobranie oryginału i przygotowanie podglądu to dwa osobne wyniki. Po zakończeniu transferu można już odczytać identyfikator pliku. Miniatury i warianty mogą pojawić się później. Odbiorca może sprawdzić `GET /thumbnails/{blobId}` i `GET /compression/{blobId}/all`.

## Co przetrwa restart procesu

1. Tuż przed zapisem metadanych [magazyn](../src/BlobChatStorage.Core/Services/SqliteBlobService.cs) rejestruje pracę w katalogu `.processing` pod katalogiem danych. Do zakończenia zapisu utrzymuje wyłączny uchwyt. Pracownik nie rozpocznie przetwarzania niezatwierdzonego pliku.
2. [Dziennik](../src/BlobChatStorage.Api/Services/BackgroundJobQueue.cs) przechowuje identyfikator pliku w nazwie wpisu oraz etap i liczbę prób w jego zawartości. Dane i ścieżki oryginału pracownik odczytuje z bazy. Sygnał w pamięci przyspiesza obsługę nowego pliku. Po restarcie i podczas pracy aplikacja sprawdza też wpisy na dysku.
3. [Pracownik](../src/BlobChatStorage.Api/Services/BackgroundProcessingWorker.cs) zapisuje rozpoczęcie próby przed wywołaniem narzędzia. Po sukcesie przechodzi do następnego etapu. Gdy nie ma rekordu, na przykład po wycofaniu zapisu w bazie, kończy obsługę tego wpisu.
4. Jeżeli proces zakończy się po zapisaniu wyniku, ale przed potwierdzeniem etapu, następny proces może powtórzyć etap. Sprawdza istniejące warianty, aby nie tworzyć ponownie gotowych plików. Powiadomienia mogą się powtórzyć. Po ponownym połączeniu klient powinien odczytać bieżący stan przez HTTP.

## Kolejne etapy

| Etap | Zachowanie w domyślnej instalacji |
| --- | --- |
| Sprawdzenie zawartości | Aplikacja używa skonfigurowanej usługi. Domyślna konfiguracja deweloperska nie uruchamia zewnętrznego skanera. |
| Miniatury | Magick.NET i opcjonalnie FFmpeg tworzą trzy rozmiary. Dla każdej wersji usługa zapisuje faktyczne wymiary, typ i rozmiar. |
| Warianty | Odrębna pętla obsługuje m.in. kodowanie wideo. Dzięki temu trwające kodowanie nie zatrzymuje sprawdzania kolejnych załączników. |

Kompresja tekstu korzysta z GZip. Do filmów potrzebne są `ffmpeg` i `ffprobe` w środowisku procesu API. Ustawienie `Compression:VideoBitratesKbps` określa docelowe przepływności. Etykieta rozdzielczości pochodzi z gotowego pliku. Dla krótkiego nagrania 320 × 180 pikseli kilka wariantów może mieć tę samą etykietę `180p`.

Warianty mają osobny limit wielkości źródła, domyślnie 50 MiB. Usługa pomija optymalizację dokumentów. W tle nie tworzy podglądów i wariantów z zaszyfrowanych bajtów. Wysłanie oryginału pozostaje osobną operacją.

## Gdy wynik się nie pojawia

- Sprawdź najpierw, czy istnieje oryginał, czy nie wygasł i czy obsługiwany jest jego format.
- Każdy etap ma do trzech prób. Po błędzie następuje przerwa co najmniej 5 sekund, a po następnym co najmniej 30 sekund. Przerwanie przez zatrzymujący się host może zachować niewykorzystaną próbę.
- Po wyczerpaniu prób wpis dostaje rozszerzenie `.failed`. Sprawdź dziennik API, miejsce na dysku i dostępność narzędzi. Po usunięciu przyczyny można ponownie zlecić wygenerowanie miniatur lub kompresję konkretnego pliku przez odpowiedni endpoint API.
- Nie kasuj katalogu kolejki ani nie uruchamiaj niezależnych instalacji na wspólnych danych bez sprawdzenia semantyki blokad. Testy obejmują lokalny dysk i ponowne uruchomienie procesu. Nie obejmują odcięcia zasilania ani awarii całego systemu plików.

[Test z trzema uruchomieniami hosta](../tests/BlobChatStorage.Api.Tests/TransferApiTests.cs) sprawdza odtworzenie przerwanej pracy oraz sytuację, w której zapisano warianty, ale zaginęło potwierdzenie.
