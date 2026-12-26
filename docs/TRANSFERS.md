# Transfery z możliwością wznowienia

[Start po polsku](../README.pl.md) · [English quickstart](../README.md) · [Testy](TESTING.md)

## Siedem bajtów w trzech częściach

Weź ciąg `abcdefg`. Część 0 zawiera `abc`, część 1 zawiera `def`, a część 2 tylko `g`. W interfejsie numeracja zaczyna się od jedynki, w protokole od zera.

| Właśnie dotarło | Potwierdzone części | Zapisane bajty | Postęp | Czego brakuje |
| --- | --- | ---: | ---: | --- |
| `g` | 2 | 1 | 14,3% | 0 i 1 |
| `abc` | 0 i 2 | 4 | 57,1% | 1 |
| Ponownie `g` | 0 i 2 | 4 | 57,1% | 1 |
| `def` | 0, 1 i 2 | 7 | 100% | Niczego |

Pasek dzieli plik na pola. Liczbę procentową wylicza [TransferPlan](../src/BlobChatStorage.Core/Models/TransferPlan.cs) z sumy bajtów potwierdzonych części. Pełne 100% oznacza, że można scalić plik. Dopiero odpowiedź z identyfikatorem gotowego pliku potwierdza zakończenie.

Na pasku szerokość części zależy od liczby bajtów. Dla dłuższego pliku widok łączy części w maksymalnie 16 grup, a każdą grupę wypełnia proporcjonalnie do jej odebranych bajtów. Wąski znacznik pozwala zauważyć także końcówkę mniejszą niż piksel.

[Próba na Androidzie](ANDROID.md#po-polsku) · [1 z 7 bajtów](images/android-last.png) · [4 z 7 bajtów](images/android-order.png)

## Rozmowa z API

Zacznij od lokalnego środowiska opisanego w [README](../README.pl.md). Profil `demo` uruchamia API na `http://localhost:5139`, a klienta na `http://localhost:51739`. Podane ścieżki są względne wobec API. Wszystkie operacje w tabeli dotyczą tej samej sesji.

| Metoda i ścieżka | Zachowanie |
| --- | --- |
| `POST /chunked/initiate?fileName=sample.txt&chatId=demo-chat&totalSize=7&chunkSize=3` | Zachowaj `uploadId`, `totalChunks` i `chunkSize` z odpowiedzi. |
| `POST /chunked/{uploadId}/chunk/2` | Wyślij pole formularza `chunk` jako plik w `multipart/form-data`. Tutaj musi mieć dokładnie 1 bajt. |
| `GET /chunked/{uploadId}/resume` | Odczytaj `uploadedChunks`, `missingChunks`, `uploadedBytes`, `percent`, `canResume` i `finalBlobId`. Te same informacje zwraca `/chunked/{uploadId}/status`. |
| `GET /chunked/{uploadId}/next-missing` | Sprawdź `hasMissing` przed użyciem `nextChunk`. |
| `POST /chunked/{uploadId}/finalize` | Po wysłaniu brakujących części zapisz `blobId`. Jeśli odpowiedź zaginęła, odczytaj status lub ponów finalizację tej samej sesji. |
| `GET /download/{blobId}` | Pobierz scalony plik. Dla przykładu oczekuj dokładnie `abcdefg`. |
| `DELETE /chunked/{uploadId}` | Anuluj rozpoczęty transfer. Zakończony transfer pozostaje na serwerze. |

Serwer odrzuca puste pliki, niedodatnie rozmiary części i nowe plany z ponad 16 384 częściami. Ponowienie części z innymi danymi zwraca konflikt. Przy braku potwierdzenia najpierw pobierz stan. Przy utracie połączenia SignalR postępuj tak samo. [Test HTTP i SignalR](../tests/BlobChatStorage.Api.Tests/TransferApiTests.cs) porównuje wynik obu kanałów po odebraniu ostatniej części jako pierwszej.

## Po odświeżeniu karty

- Przeglądarka zachowuje w pamięci sesji identyfikator rozpoczętego transferu, informację o użyciu próbki i znacznik zgodności. Nazwę oraz rozmiar odczytuje z API. Nie przechowuje tam bajtów pliku.
- Przy własnym pliku wskaż oryginał. Poza nazwą i rozmiarem [klient](../src/BlobChatStorage.BlazorWasm/Pages/Home.razor.cs) sprawdza zawartość. Dopiero wybranie przycisku wznowienia uruchamia wysyłkę.
- Jeżeli pamięć sesji lub funkcja porównania zawartości jest niedostępna, dokończ transfer w otwartej karcie. Limit 32 MiB dotyczy tego widoku. Do porównania pliku i do pobrania przeglądarka potrzebuje pamięci na całą jego zawartość.
- Gdy żądanie zostanie przerwane w trakcie zapisu, serwer mógł już odebrać część. Wybierz **Odśwież postęp**. Kolejna próba również zacznie od odczytu potwierdzeń.
- Serwer wyznacza termin ważności rozpoczętej sesji na siedem dni. Czas życia gotowego pliku zależy od osobnych ustawień `Ephemeral`.

## Granice spójności

[Magazyn](../src/BlobChatStorage.Core/Services/SqliteChunkedUploadService.cs) zapisuje część do osobnego pliku i sprawdza rozmiar przed zmianą potwierdzenia. Przy scalaniu weryfikuje zapisane części. W standardowej konfiguracji EF zapisuje metadane gotowego pliku i wynik sesji razem. Po zatwierdzeniu można zwolnić katalog części.

Wpisy opisujące identyczną zawartość mogą wskazywać jeden obiekt fizyczny. Usunięcie jednego wpisu przenosi własność na pozostały. Miniatury i warianty należą do konkretnego załącznika. [Dalsze przetwarzanie](BACKGROUND_QUEUE.md) może zakończyć się później niż sam transfer.

Operacje systemu plików i zapis w bazie to oddzielne czynności. Przy przerwaniu procesu mogą pozostać pliki tymczasowe. Gdy nie da się ustalić wyniku zatwierdzenia w bazie, usługa zachowuje potencjalnie potrzebny plik. Nie usuwaj ręcznie katalogu aktywnej sesji.

## Katalog danych

`Storage__RootPath` wyznacza katalog magazynu. W trybie Development domyślną lokalizacją jest `BlobChatStorage/Development` w katalogu danych lokalnych użytkownika systemowego. Poza tym trybem domyślny katalog to `storage` w katalogu roboczym procesu. Utrzymuj razem pliki, obie bazy SQLite, kolejkę i metadane.

Przed przełączeniem starszej kopii projektu zachowaj własne dane poza katalogiem roboczym Git. Ta wersja przestaje śledzić dawny katalog danych. Nie przenosi ani nie importuje automatycznie jego zawartości i nie usuwa jej z historii Git. Stary magazyn otwieraj dopiero po sprawdzeniu kopii zapasowej oraz zgodności schematu.
