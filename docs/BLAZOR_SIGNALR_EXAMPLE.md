# Zdarzenia SignalR

[Start](../README.pl.md) · [Integracja Blazor](BLAZOR_INTEGRATION_GUIDE.md) · [Protokół HTTP](TRANSFERS.md)

[Serwer](../src/BlobChatStorage.Api/Hubs/UploadHub.cs) udostępnia hub pod ścieżką `/uploadHub`. Grupa transferu opisuje jeden rozpoczęty plik. Grupa rozmowy zbiera powiadomienia o nowych załącznikach oraz gotowych miniaturach.

| Wywołanie huba | Cel |
| --- | --- |
| `JoinUploadGroup(uploadId)` | Rozpocznij odbiór zdarzeń wybranej sesji. |
| `LeaveUploadGroup(uploadId)` | Zatrzymaj odbiór zdarzeń tej sesji. |
| `JoinChatGroup(chatId)` | Śledź załączniki w rozmowie. |
| `LeaveChatGroup(chatId)` | Opuść rozmowę przy zmianie widoku. |

## Jak czytać postęp

Zdarzenie `OnChunkUploaded(uploadId, chunkNumber, totalChunks, progressPercent)` przekazuje potwierdzony procent danych. Numer części zaczyna się od zera. Nie przeliczaj go na procent według pozycji w pliku. Części mogą dotrzeć poza kolejnością i różnić się długością.

Na przykład przy siedmiu bajtach i częściach po trzy bajty `OnChunkUploaded` dla części 2 może zawierać postęp 14,3%. [Test z prawdziwym połączeniem SignalR](../tests/BlobChatStorage.Api.Tests/TransferApiTests.cs) porównuje to zdarzenie z odpowiedzią HTTP.

| Zdarzenie | Co odświeżyć |
| --- | --- |
| `OnUploadFinalizing` | Stan scalania bieżącego transferu. |
| `OnUploadCompleted` | Informację o gotowym pliku. Do pobrania służy zwrócony identyfikator pliku. |
| `OnUploadFailed` | Komunikat błędu i stan sesji przed próbą wznowienia. |
| `OnUploadCancelled` | Dostępność akcji dla anulowanej sesji. |
| `OnNewFileInChat` | Listę plików w odpowiedniej rozmowie. |
| `OnThumbnailsGenerated` | Dostępne rozmiary podglądu wskazanego pliku w rozmowie. |

[Serwis w kliencie](../src/BlobChatStorage.BlazorWasm/Services/SignalRService.cs) pamięta wybrane rozmowy i sesje na czas połączenia. Po ponownym połączeniu dołącza ponownie do grup. [Widok czatu](../src/BlobChatStorage.BlazorWasm/Pages/Chat.razor) po zmianie rozmowy opuszcza poprzednią grupę i ignoruje spóźnione odpowiedzi z poprzedniego widoku.

Powiadomienie może zaginąć lub dotrzeć ponownie. Po ponownym otwarciu widoku odczytaj listę przez `GET /files/{chatId}` albo stan transferu przez `GET /chunked/{uploadId}/resume`. Główny ekran wysyłki korzysta z potwierdzeń HTTP i działa także bez otwartego połączenia z hubem.
