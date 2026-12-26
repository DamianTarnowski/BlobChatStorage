# Blob Chat Storage

**English** · [Polski](README.pl.md) · [Transfer protocol](docs/TRANSFERS.md) · [Tests](docs/TESTING.md)

A chat attachment service that can finish an upload after a page refresh or an API restart. The browser checks which parts arrived, sends the gaps and lets you download the assembled file. The sample uses a synthetic mountain log and a local SQLite store.

**[Try the seven-byte upload](https://app.aidamian.uk/portfolio/#en/transfer)**. The last part arrived first. Confirm `abc`, then confirm `g` again. Which bytes are still missing? This calculation runs without sending a file.

![The sample paused after one of eight parts. The server has confirmed 32 KiB of 246.1 KiB.](docs/images/transfer.png)

The UI, console messages and detailed guides are in Polish. This page walks through the demo in English.

## The last part can arrive first

Split seven bytes into parts of three, three and one. If the last part arrives first, how much of the file is on the server? Run the same calculation the API and both user interfaces use.

`dotnet run --project BlobChatStorage.ConsoleTest -- 7 3 2`

`dotnet run --project BlobChatStorage.ConsoleTest -- --json 7 3 2 0 2`

The first command prints `Odebrano 1 z 7 B (14,3%).` That is **1 of 7 bytes (14.3%)**. The second acknowledges part 2 twice, but still counts just **4 of 7 bytes**. Only part 1 is missing. This console example uses no network services. Its inputs are file size, part size and zero-based part numbers.

**Try the Android calculator.** Start with 7 bytes in parts of 3. Tap **Odbierz ostatnią** and then **Część 1**. The filled widths follow the number of bytes each part contributes. The buttons use 1, 2 and 3. The console uses 0, 1 and 2.

[Android screenshots and build steps](docs/ANDROID.md) · [Shared progress display](src/BlobChatStorage.UI/TransferMeter.razor)

## Run the browser demo

Use a fresh checkout, the .NET 11 SDK and a local development environment without database overrides. From the repository root, restore and build the portable solution once.

`dotnet restore BlobChatStorage.slnf --locked-mode`

`dotnet build BlobChatStorage.slnf -c Release --no-restore`

For a new local profile, initialize the two signing settings once. The command writes only missing values to the .NET development store outside the checkout. It creates no users.

`dotnet run --project src/BlobChatStorage.Api -c Release --no-build --launch-profile demo -- --init-local`

Start the API at `http://localhost:5139`. The demo permits anonymous sample transfers. Use loopback and disposable files.

`dotnet run --project src/BlobChatStorage.Api -c Release --no-build --launch-profile demo`

The [local setup guide](docs/LOCAL_SETUP.md) covers existing stores, optional administrator accounts and a separate PostgreSQL database. The example below uses SQLite.

In a second terminal start the browser client.

`dotnet run --project src/BlobChatStorage.BlazorWasm -c Release --no-build --launch-profile demo`

[Open the client at localhost:51739](http://localhost:51739)

1. Click **Wyślij jedną część** to send just the first part of `szlak.csv`. The indicator should read 13%.
2. Refresh the same tab. You can also stop the API and restart it against the same directory.
3. Click **Wznów wysyłkę**. After assembly, click **Pobierz plik** to save the CSV.
4. Open **Podział pliku** to try arbitrary part order offline. [See the mobile layout](docs/images/mobile.png).

For your own file, reselect the original after a refresh. The client checks its contents before resuming. Closing the tab can discard the bookmark. The browser demo accepts one file up to 32 MiB. The [full guide](docs/TRANSFERS.md) covers storage location, retry behavior and the fallback if browser storage is unavailable.

## Where the guarantees come from

| Question | Code and evidence |
| --- | --- |
| What runs before the first upload? | [Configuration](src/BlobChatStorage.Api/StartupSettings.cs) and [startup tests](tests/BlobChatStorage.Api.Tests/StartupTests.cs) show how a fresh store differs from a restart. |
| How is progress calculated? | [Part sizes and receipts](src/BlobChatStorage.Core/Models/TransferPlan.cs) |
| What if a part arrives twice? | [Immutable part receipts](src/BlobChatStorage.Core/Services/SqliteChunkedUploadService.cs) and [concurrent retry cases](tests/BlobChatStorage.Core.Tests/Services/ResumableTransferTests.cs) |
| What if the completion response gets lost? | [The API](src/BlobChatStorage.Api/TransferResponses.cs) returns the existing file on retry. [The browser test](tests/browser/transfer.cjs) drops a real response after the commit. |
| Can one attachment expire and leave another intact? | [The storage service](src/BlobChatStorage.Core/Services/SqliteBlobService.cs) checks references before deleting shared bytes. |
| What happens to work in progress on restart? | [The local journal](docs/BACKGROUND_QUEUE.md) records the current step. [Integration tests](tests/BlobChatStorage.Api.Tests/TransferApiTests.cs) restart the host and verify the resulting files. |
| Do previews describe the actual bytes? | [Media tests](tests/BlobChatStorage.Core.Tests/Services/MediaRoundTripTests.cs) decode the output and check formats and dimensions. |

## Scope

The portable solution includes ASP.NET Core, EF Core, SQLite, SignalR, Blazor WebAssembly, a shared Razor library, a console client and two test projects. The optional MAUI app runs the offline calculator. Its platforms require their own workloads. The small console calculator above is independent of the interactive client under `src/`.

Photos use Magick.NET. Text variants use GZip. Video processing needs FFmpeg and ffprobe on the API host. The default development flow does not need those tools for a CSV. [Run the test matrix](docs/TESTING.md) to check media, restarts and browser behavior.

This walkthrough exercises one local store. It makes no claim about multi-host storage, live third-party integrations or production capacity. The [documentation index](docs/README.md) separates current instructions from the earlier deployment and design notes.
