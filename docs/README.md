# Blob Chat Storage

[Start po polsku](../README.pl.md) · [English quickstart](../README.md)

## Od pierwszej części do gotowego załącznika

- [Pierwszy start API](LOCAL_SETUP.md) prowadzi od pustego profilu do działającego serwera bez domyślnych kont.
- [Jak wznowić transfer](TRANSFERS.md) omawia przykład siedmiu bajtów, odpowiedzi HTTP i zapis postępu w karcie.
- [Co dzieje się po restarcie](BACKGROUND_QUEUE.md) wyjaśnia, kiedy ponawiane są miniatury i kompresja.
- [Jak powtórzyć testy](TESTING.md) prowadzi od kompilacji do próby w trzech silnikach przeglądarek.
- [Integracja Blazor](BLAZOR_INTEGRATION_GUIDE.md) wskazuje działające komponenty i miejsca obsługi błędów.
- [Zdarzenia SignalR](BLAZOR_SIGNALR_EXAMPLE.md) opisują powiadomienia i sposób sprawdzenia stanu.

## Kod, do którego warto zajrzeć

| Warstwa | Punkt wejścia |
| --- | --- |
| Wysyłka w przeglądarce | [Ekran transferu](../src/BlobChatStorage.BlazorWasm/Pages/Home.razor) i [stan klienta](../src/BlobChatStorage.BlazorWasm/Pages/Home.razor.cs) |
| Wyliczenie liczby części i postępu | [TransferPlan](../src/BlobChatStorage.Core/Models/TransferPlan.cs) |
| Interfejs HTTP | [Trasy i rejestracje](../src/BlobChatStorage.Api/Program.cs) i [odpowiedzi transferu](../src/BlobChatStorage.Api/TransferResponses.cs) |
| Trwały zapis | [Części](../src/BlobChatStorage.Core/Services/SqliteChunkedUploadService.cs) i [gotowe pliki](../src/BlobChatStorage.Core/Services/SqliteBlobService.cs) |
| Widok offline w MAUI i w przeglądarce | [Wspólny kalkulator](../src/BlobChatStorage.UI/TransferPlanner.razor) · [Próba na Androidzie](ANDROID.md#po-polsku) |

## Wcześniejsze materiały

[Plan projektu](ROADMAP.md), [pomysły na rozwój](NEXT_ITERATIONS.md), [notatki o podpisanych adresach](SIGNED_UPLOADS.md), [ocena wdrożeniowa](PRODUCTION_READINESS.md), [instrukcja wdrożenia](DEPLOYMENT.md) i [wariant dla VPS](MIKRUS_DEPLOYMENT.md) opisują wcześniejsze wersje i założenia. Mogą zawierać historyczne ustawienia, koszty, przykładowe dane i nazwy pakietów. Aktualny punkt startowy to instrukcja lokalna. Żaden z tych materiałów nie stanowi potwierdzenia gotowości do wdrożenia.
