# The last two bytes

[Po polsku](#po-polsku) · [Browser demo](../README.md#run-the-browser-demo) · [Protocol](TRANSFERS.md)

The offline calculator uses the same part sizes and receipt logic as the browser and the API. It simulates receipt on the device. It does not upload a file or require a server.

<p align="center">
  <a href="images/android-last.png"><img src="images/android-last.png" width="31%" alt="One of seven bytes received. Only the short last segment is filled, at 14.3%." /></a>
  <a href="images/android-order.png"><img src="images/android-order.png" width="31%" alt="Four of seven bytes received. The middle part is still empty. Progress is 57.1%." /></a>
  <a href="images/android-tail.png"><img src="images/android-tail.png" width="31%" alt="The calculator shows 8,388,608 out of 8,388,610 bytes. Two bytes are missing." /></a>
</p>

## Try the calculator

1. Start with **7** bytes split into parts of **3**. Tap **Odbierz ostatnią**. The last part holds just one byte and occupies one seventh of the track.
2. Tap **Część 1**. Four bytes have arrived. Tap **Odbierz resztę** to fill the three-byte gap.
3. Type `8388610` for the file size and `4194304` for the part size. This gives two parts of 4 MiB and a final part of 2 bytes.
4. Select the first two parts. Both the total and the received size round to 8 MiB. The calculator shows exact counts and `>99,9%` (over 99.9%). The last two bytes still matter. In the actual upload flow the client also waits for the server to confirm assembly.

To try your own file, tap **Przywróć przykład** and then **Użyj rozmiaru z dysku**. Choose a local test file. The calculator uses its size and starts with a 4 MiB part size. The result depends on the selected file.

The meter uses at most sixteen groups. Each group takes a share of the track proportional to its bytes. For a group of several parts, its fill represents the confirmed share within that group. A short tick keeps very small remainders visible. Buttons for individual parts are available up to 32 parts.

## Build for Android

Use the .NET 11 SDK, the MAUI Android workload, JDK 21, the Android SDK and build tools for API 37. The following commands start in the repository root. Set the SDK and JDK paths for your installation if MSBuild does not find them.

Install the workload if needed with `dotnet workload install maui-android`. In Bash, build a Release APK for an x86-64 emulator with the following command.

```bash
cd src/BlobChatStorage.MauiApp
dotnet build -f net11.0-android \
  -c Release -r android-x64 \
  -p:AndroidPackageFormats=apk
```

For ARM64, use `android-arm64` in place of `android-x64`. From the app folder, find the signed local package under `bin/Release/net11.0-android/` in the matching runtime directory. Use a disposable Android emulator to install the APK. No database or API configuration is required on the device.

**Exercise recorded on 26 December 2026.** Both Release packages passed signature, ZIP and ELF alignment checks for 16 KiB pages. The x86-64 app also ran in airplane mode on an Android emulator with 16 KiB pages. The screenshots show the Polish UI in light and dark modes. Physical phones, ARM64 execution and Apple targets were outside this check.

[Project file](../src/BlobChatStorage.MauiApp/BlobChatStorage.MauiApp.csproj) · [Calculator](../src/BlobChatStorage.UI/TransferPlanner.razor) · [Meter](../src/BlobChatStorage.UI/TransferMeter.razor) · [Byte arithmetic](../src/BlobChatStorage.Core/Models/TransferPlan.cs)

## Po polsku

Aplikacja MAUI pozwala prześledzić odbiór części pliku w trybie samolotowym. W przeglądarce ten sam kalkulator otwiera się w zakładce **Podział pliku**.

1. Pozostaw początkowe wartości `7` i `3`. Naciśnij **Odbierz ostatnią**. Na pasku wypełni się jedna siódma szerokości.
2. Wybierz **Część 1**. Masz 4 z 7 bajtów. W środku paska pozostaje luka na trzy bajty.
3. Ustaw `8388610` bajtów i rozmiar części `4194304`. Po zaznaczeniu dwóch pierwszych części brakuje dwóch bajtów. Wartości po zaokrągleniu byłyby identyczne. Dlatego kalkulator pokazuje dokładne liczby.
4. Wybierz **Odbierz resztę**. Dopiero teraz zobaczysz 100%. Podczas rzeczywistej wysyłki do zakończenia operacji potrzebne jest jeszcze potwierdzenie scalenia przez API.

[Zrzut pierwszego kroku](images/android-last.png) · [Cztery bajty](images/android-order.png) · [Brakujące dwa bajty](images/android-tail.png)

Instrukcja kompilacji powyżej dotyczy SDK .NET 11, pakietu narzędzi MAUI dla Androida, JDK 21 i Android SDK z narzędziami API 37. Do próby na emulatorze użyj wariantu `android-x64`. Sam kalkulator działa lokalnie i do odczytu rozmiaru wybranego pliku nie potrzebuje serwera.

[Opis transferu](TRANSFERS.md) · [Testy](TESTING.md#przeglądarki) · [Uruchomienie serwera i klienta](../README.pl.md#uruchom-w-przeglądarce)
