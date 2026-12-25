# Integracja klienta Blazor

[Start](../README.pl.md) · [Rozmowa z API](TRANSFERS.md) · [SignalR](BLAZOR_SIGNALR_EXAMPLE.md)

## Uruchom działający przykład

Zbuduj filtr rozwiązania i uruchom oba profile `demo` według [README](../README.pl.md). Adres API ustawiono w [konfiguracji klienta](../src/BlobChatStorage.BlazorWasm/wwwroot/appsettings.json) pod kluczem `ApiBaseUrl`. Jeżeli zmieniasz port klienta, sprawdź też listę dozwolonych źródeł w konfiguracji API.

| Widok | Punkt wejścia | Co można sprawdzić |
| --- | --- | --- |
| `/` | [Ekran wysyłki](../src/BlobChatStorage.BlazorWasm/Pages/Home.razor) | Wybór pliku, wysłanie jednej części, przerwanie i wznowienie. |
| `/plan` | [Wspólny komponent](../src/BlobChatStorage.UI/TransferPlanner.razor) | Liczenie bajtów w dowolnej kolejności bez połączenia z API. |
| `/chat/demo-chat` | [Załączniki](../src/BlobChatStorage.BlazorWasm/Pages/Chat.razor) | Po zalogowaniu odczyt, pobranie i dodanie pliku, odświeżanie listy. |
| `/login` | [Formularz logowania](../src/BlobChatStorage.BlazorWasm/Pages/Login.razor) | Logowanie do skonfigurowanego konta. |
| `/admin` | [Dostęp do rozmów](../src/BlobChatStorage.BlazorWasm/Pages/Admin.razor) | Zmiana dostępu przez administratora. |

## Własny widok wysyłki

1. Korzystaj z klienta HTTP zarejestrowanego w [Program.cs](../src/BlobChatStorage.BlazorWasm/Program.cs). [TransferClient](../src/BlobChatStorage.BlazorWasm/Services/TransferClient.cs) rozróżnia odpowiedź z wynikiem i odmowę wykonania operacji.
2. Po wybraniu pliku oblicz plan i pokaż odbiorcę. Zainicjuj transfer dopiero na żądanie użytkownika. W aplikacji przykładowej docelową rozmową jest `demo-chat`.
3. Przed wysłaniem kolejnej serii części odczytaj postęp. [Kod strony](../src/BlobChatStorage.BlazorWasm/Pages/Home.razor.cs) sprawdza również liczbę bajtów zapisanych w odpowiedzi.
4. Przeglądarka udostępnia fragmenty wybranego pliku przez [files.js](../src/BlobChatStorage.BlazorWasm/wwwroot/files.js). Po wznowieniu z odświeżonej karty klient sprawdza zgodność zawartości przed dołączeniem pliku.
5. Oddziel ukończenie wysyłki od pobrania. [FileDownloads](../src/BlobChatStorage.BlazorWasm/Services/FileDownloads.cs) korzysta z klienta HTTP aplikacji i przekazuje odpowiedź do przeglądarki. Brak podglądu nie oznacza braku oryginału.

Wykonaj [testy w przeglądarce](TESTING.md), zwłaszcza po zmianach w obsłudze ponowień, zapisie stanu karty lub komunikacji między JavaScriptem i kodem .NET.
