# Pierwszy start API

[Demo w przeglądarce](../README.pl.md) · [Testy](TESTING.md) · [Katalog danych](TRANSFERS.md)

Do wysłania przykładowego pliku wystarczą SDK .NET 11 i dwa terminale na tym samym komputerze. Demo korzysta z lokalnej bazy SQLite. Pozwala na anonimowe transfery, więc trzymaj je na adresie lokalnym i używaj plików testowych.

## Nowy profil

Zacznij w głównym katalogu repozytorium. Użyj profilu bez ustawień połączeń z usługami zewnętrznymi.

```sh
dotnet restore BlobChatStorage.slnf --locked-mode
dotnet build BlobChatStorage.slnf -c Release --no-restore
dotnet run --project src/BlobChatStorage.Api -c Release --no-build --launch-profile demo -- --init-local
```

[Inicjalizator](../src/BlobChatStorage.Api/LocalSetup.cs) działa tylko w środowisku Development. Przygotowuje dwa niezależne ustawienia podpisu dla profilu użytkownika. Przekazuje je do narzędzia SDK przez standardowe wejście, bez wypisywania wartości w terminalu. Po zapisaniu ustawień kończy działanie. Powtórzenie polecenia dopisuje tylko brakujące wpisy.

Uruchom API w pierwszym terminalu.

```sh
dotnet run --project src/BlobChatStorage.Api -c Release --no-build --launch-profile demo
```

W drugim terminalu, również w głównym katalogu projektu, uruchom klienta.

```sh
dotnet run --project src/BlobChatStorage.BlazorWasm -c Release --no-build --launch-profile demo
```

Otwórz [klienta](http://localhost:51739). Wybierz **Wyślij jedną część**. Gdy zobaczysz 13%, odśwież kartę i wznów wysyłkę. Przeglądarka korzysta z [lokalnego API](http://localhost:5139). Po zakończeniu zatrzymaj oba procesy klawiszami Ctrl+C.

## Gdzie są ustawienia i pliki

[Magazyn deweloperski .NET](https://learn.microsoft.com/aspnet/core/security/app-secrets?view=aspnetcore-11.0) zapisuje ustawienia poza repozytorium w profilu systemowym. Zawartość pozostaje niezaszyfrowana. Korzystaj z niego tylko lokalnie. Aplikacji na serwerze przekaż ustawienia z zarządzanego magazynu sekretów. Dane dostępowe należą po stronie API. Pliki klienta w `wwwroot` trafiają do przeglądarki.

| Zmienna środowiskowa serwera | Działanie |
| --- | --- |
| `JWT__SecretKey` | Podpis tokenów logowania. Wymaga co najmniej 32 bajtów UTF-8. Brak wartości zatrzymuje start przed otwarciem bazy. |
| `SignedUrls__SecretKeyBase64` | Odrębny klucz podpisu linków. Po odczycie Base64 wymaga co najmniej 32 bajtów. Przy pustej wartości operacje na podpisanych linkach są wyłączone. |
| `Storage__RootPath` | Ścieżka do katalogu danych. W Development domyślnie jest to `BlobChatStorage/Development` w katalogu lokalnych danych użytkownika. |
| `Storage__AtRestEncryptionEnabled` | Po włączeniu aplikacja wymaga `Storage__AtRestEncryptionKeyBase64` o długości dokładnie 32 bajtów po odczycie Base64. Ten klucz zapewnia operator. |
| `POSTGRES_CONNECTION` lub `ConnectionStrings__Postgres` | Połączenie z osobną bazą dla aplikacji. Bez wskazania PostgreSQL lokalny profil używa dwóch plików SQLite. |

W magazynie .NET zamiast podwójnego podkreślenia stosuj dwukropek, np. `JWT:SecretKey`. Zmienne środowiskowe mają pierwszeństwo. Jeśli pusta zmienna przesłania zapisany wpis, popraw ją w terminalu uruchamiającym proces. [Walidacja](../src/BlobChatStorage.Api/StartupSettings.cs) wskazuje nazwę błędnego ustawienia.

### Istniejąca instalacja

Przed zmianą wersji zatrzymaj serwer i zachowaj kopię całego katalogu danych. Dotyczy to również starszego katalogu `storage` wewnątrz projektu. Przenieś dane robocze poza drzewo Git przed aktualizacją takiej kopii. Zachowaj razem pliki, metadane, obie bazy SQLite i kolejkę. Przy PostgreSQL wykonaj też spójną kopię bazy. Wskaż istniejący katalog przez `Storage__RootPath`.

Przed pierwszym startem nowej wersji przekaż dotychczasowe ustawienia podpisu i szyfrowania z własnej konfiguracji. Nowy profil demonstracyjny ma inne klucze, więc wcześniejsze tokeny i linki mogą przestać działać. Do odczytu zaszyfrowanych danych potrzebny jest pierwotny klucz. Polecenie `--init-local` nie odtwarza go ani nie zmienia danych. Istniejące konta zachowują hasła i role.

## Opcjonalne konto administratora

Pusty magazyn startuje bez użytkowników. Jeśli chcesz sprawdzić operacje administracyjne, zatrzymaj API i w nowej sesji PowerShell 7 podaj nowy adres oraz hasło do lokalnego konta. Zachowaj te dane u siebie. Nie używaj hasła z innej usługi.

```powershell
try {
    $env:BootstrapAdmin__Email = Read-Host "Adres nowego konta"
    $env:BootstrapAdmin__Password = Read-Host "Hasło" -MaskInput
    dotnet run --project src/BlobChatStorage.Api -c Release --no-build --launch-profile demo
}
finally {
    Remove-Item Env:BootstrapAdmin__Email, Env:BootstrapAdmin__Password -ErrorAction SilentlyContinue
}
```

Po pierwszym uruchomieniu zatrzymaj serwer i uruchom go zwyczajnie. [Inicjalizacja konta](../src/BlobChatStorage.Api/Auth/BootstrapAdmin.cs) zakłada użytkownika i nadaje rolę w jednej transakcji. Przy kolejnym starcie pozostawia istniejącego administratora bez zmian. Gdy adres należy do zwykłego użytkownika albo brakuje jednego z ustawień, start zostaje zatrzymany.

Starszy [interaktywny klient konsolowy](../src/BlobChatStorage.ConsoleTest/Program.cs) czyta pary `BLOBCHAT_USER_EMAIL`, `BLOBCHAT_USER_PASSWORD` i `BLOBCHAT_ADMIN_EMAIL`, `BLOBCHAT_ADMIN_PASSWORD` wyłącznie ze środowiska swojego procesu. Te zmienne służą do logowania na istniejące konta. Kalkulator w katalogu głównym działa bez logowania.

## Opcjonalny PostgreSQL

Użyj wcześniej utworzonej, pustej bazy przeznaczonej dla tej aplikacji oraz roli uprawnionej do utworzenia tabel w tej bazie. Przekaż połączenie wyłącznie do procesu API. W nowej sesji PowerShell 7 bez wcześniejszych ustawień możesz je wprowadzić bez zapisywania wartości w historii poleceń.

```powershell
try {
    $env:POSTGRES_CONNECTION = Read-Host "Połączenie PostgreSQL" -MaskInput
    $env:DOTNET_ENVIRONMENT = "Development"
    dotnet run --project src/BlobChatStorage.Api -c Release --no-build --no-launch-profile -- --urls http://localhost:5139
}
finally {
    Remove-Item Env:POSTGRES_CONNECTION, Env:DOTNET_ENVIRONMENT -ErrorAction SilentlyContinue
}
```

[Start bazy](../src/BlobChatStorage.Api/StartupDatabase.cs) tworzy w pustej bazie tabele plików i kont w jednej transakcji. W istniejącej bazie oczekuje obu schematów. Jeśli któregoś brakuje, sprawdź wersję i kopię zapasową przed migracją. Zmiana połączenia nie przenosi zawartości SQLite. Pliki i kolejka nadal korzystają z lokalnego katalogu danych.
