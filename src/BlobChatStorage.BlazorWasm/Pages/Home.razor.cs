using System.Globalization;
using System.Text;
using System.Text.Json;
using BlobChatStorage.BlazorWasm.Services;
using BlobChatStorage.Core.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;

namespace BlobChatStorage.BlazorWasm.Pages;

public partial class Home : IAsyncDisposable
{
    private const int MaxBytes = 32 * 1024 * 1024;
    private const string SampleName = "szlak.csv";
    private const string SampleVersion = "szlak-1";
    private static readonly byte[] Sample = BuildSample();

    [Inject] private TransferClient Client { get; set; } = null!;
    [Inject] private FileDownloads Downloads { get; set; } = null!;
    [Inject] private IJSRuntime JS { get; set; } = null!;

    private readonly CancellationTokenSource lifetime = new();
    private InputFile? picker;
    private IJSObjectReference? selected;
    private Bookmark? ticket;
    private string? finalId;
    private string name = SampleName;
    private string stamp = SampleVersion;
    private bool sample = true;
    private bool recover, lost, pauseRequested, volatileSession;
    private string? error;
    private string? activity = "Wczytywanie…";
    private int? sendingPart;
    private CancellationTokenSource? activePart;
    private int pickerVersion;
    private TransferPlan plan = SamplePlan;
    private TransferProgress progress = default!;

    private bool Busy => activity is not null;
    private bool Done => finalId is not null;
    private bool NeedsFile => !sample && selected is null && !Done;
    private bool CanSelect => !Busy && !Done && !recover && !lost && (ticket is null || NeedsFile);
    private string StorageKey => $"bcs.transfer:{Client.Endpoint.AbsoluteUri}:{TransferClient.Chat}";
    private CancellationToken Life => lifetime.Token;

    private static byte[] BuildSample()
    {
        var csv = new StringBuilder("sekunda,wysokosc_m,wiatr_kmh\n");
        for (int i = 0; i < 18000; i++)
        {
            csv.Append(i.ToString("D5", CultureInfo.InvariantCulture)).Append(',')
                .Append(1220 + Math.Min(i, 17999 - i) / 10).Append(',').Append(10 + i % 25).Append('\n');
        }
        return Encoding.UTF8.GetBytes(csv.ToString());
    }

    protected override void OnInitialized() => progress = plan.Measure([]);

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender) return;
        try
        {
            var json = await JS.InvokeAsync<string?>("blobFiles.bookmark", Life, StorageKey);
            if (json is not null &&
                JsonSerializer.Deserialize(json, TransferJson.Default.Bookmark) is { } saved &&
                Guid.TryParseExact(saved.Id, "D", out _) && !string.IsNullOrEmpty(saved.Stamp))
            {
                ticket = saved;
                recover = true;
                await RefreshAsync();
            }
        }
        catch (JsonException) when (ticket is null)
        {
            await ForgetAsync();
            error = "Nie udało się odczytać zapisanego postępu. Możesz zacząć od nowa.";
        }
        catch (Exception ex) when (IsTransportError(ex)) { TransportError(); }
        finally
        {
            if (lost && !lifetime.IsCancellationRequested) await ForgetAsync();
            activity = null;
            if (!lifetime.IsCancellationRequested) StateHasChanged();
        }
    }

    private async Task RememberAsync()
    {
        if (ticket is null || string.IsNullOrEmpty(stamp)) { volatileSession = true; return; }
        var json = JsonSerializer.Serialize(ticket, TransferJson.Default.Bookmark);
        try { volatileSession = await JS.InvokeAsync<string?>("blobFiles.bookmark", Life, StorageKey, json) != json; }
        catch (JSException) { volatileSession = true; }
    }

    private async Task ForgetAsync()
    {
        recover = false;
        ticket = null;
        volatileSession = false;
        try { await JS.InvokeVoidAsync("blobFiles.bookmark", Life, StorageKey, null); }
        catch (JSException) { error = "Nie udało się wyczyścić zapisu w tej karcie."; }
    }

    private async Task ResetAsync()
    {
        if (Busy) return;
        await RunAsync("Przygotowywanie…", async () =>
        {
            await ForgetAsync();
            if (selected is not null) await selected.DisposeAsync();
            selected = null;
            finalId = null;
            recover = lost = false;
            UseSample();
        });
    }

    private Task PickAsync(InputFileChangeEventArgs selection)
    {
        if (!CanSelect) return Task.CompletedTask;
        return RunAsync("Sprawdzanie pliku…", async () =>
        {
            // A rejected path can be picked again after the user edits its contents.
            pickerVersion++;
            if (selection.FileCount != 1)
            {
                error = "Wybierz jeden plik.";
                return;
            }
            var input = selection.File;
            if (input.Size is <= 0 or > MaxBytes || input.Name.Length is 0 or > 500)
            {
                error = "Wybierz niepusty plik do 32 MiB z nazwą do 500 znaków.";
                return;
            }
            if (ticket is not null && (input.Name != name || input.Size != plan.TotalBytes))
            {
                error = "Wskaż ten sam plik, od którego rozpoczęto transfer.";
                return;
            }

            IJSObjectReference? file = null;
            try
            {
                file = await JS.InvokeAsync<IJSObjectReference>("blobFiles.capture", Life, picker!.Element);
                var identity = await file.InvokeAsync<string>("stamp", Life);
                if (ticket is not null && identity != ticket.Stamp)
                {
                    error = "Plik ma inną zawartość. Wybierz oryginał lub anuluj ten transfer.";
                    return;
                }
                if (selected is not null) await selected.DisposeAsync();
                if (ticket is null)
                {
                    var size = Math.Clamp((input.Size + 7) / 8, 32 * 1024, 512 * 1024);
                    if (TransferPlan.Create(input.Size, size) is not TransferPlan next)
                    {
                        error = "Nie można podzielić tego pliku. Wybierz inny.";
                        return;
                    }
                    plan = next;
                    progress = plan.Measure([]);
                }
                selected = file;
                stamp = identity;
                sample = false;
                name = input.Name;
            }
            catch (JSException)
            {
                error = "Nie można odczytać tego pliku. Wskaż go ponownie.";
            }
            finally
            {
                if (file is not null && selected != file) await file.DisposeAsync();
            }
        });
    }

    private bool Accepted<T>(Reply<T> reply, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out T? value)
        where T : class
    {
        if (reply is TransferRefusal refusal)
        {
            error = refusal.Message;
            lost = ticket is not null && refusal.Code == "gone";
            value = null;
            return false;
        }
        if (reply.Value is not T ok) throw new JsonException();
        value = ok;
        return true;
    }

    private async Task<bool> RefreshAsync()
    {
        if (ticket is null || !Accepted(await Client.ReadAsync(ticket.Id, Life), out var state)) return false;
        if (state.UploadId != ticket.Id || state.TotalSize > MaxBytes || state.ChunkSize > 512 * 1024 ||
            TransferPlan.Create(state.TotalSize, state.ChunkSize) is not TransferPlan restored ||
            state.UploadedChunks is null || string.IsNullOrEmpty(state.FileName))
            throw new JsonException();

        var confirmed = restored.Measure(state.UploadedChunks);
        if (confirmed.UploadedBytes != state.UploadedBytes ||
            (ticket.Sample && (ticket.Stamp != SampleVersion || state.FileName != SampleName ||
                              state.TotalSize != Sample.Length)) ||
            (!recover && (state.FileName != name || state.TotalSize != plan.TotalBytes || state.ChunkSize != plan.ChunkSize)))
            throw new JsonException();

        sample = ticket.Sample;
        name = state.FileName;
        stamp = ticket.Stamp;
        plan = restored;
        progress = confirmed;
        recover = false;
        if (state.FinalBlobId is { Length: > 0 } id)
        {
            finalId = id;
            await ForgetAsync();
            return false;
        }
        lost = !state.CanResume;
        if (lost) error = "Sesja wygasła lub została anulowana. Możesz zacząć od nowa.";
        return !lost;
    }

    private Task SendAsync(bool single) => RunAsync("Łączenie…", async () =>
    {
        if (Done || NeedsFile || recover || lost) return;
        if (ticket is null)
        {
            if (!Accepted(await Client.StartAsync(name, plan, Life), out var start)) return;
            if (start.TotalChunks != plan.Count || start.ChunkSize != plan.ChunkSize ||
                !Guid.TryParseExact(start.UploadId, "D", out _)) throw new JsonException();
            ticket = new(start.UploadId, sample, stamp);
            await RememberAsync();
        }
        else if (!await RefreshAsync()) return;

        if (ticket is null) return;
        var id = ticket.Id;
        foreach (var number in progress.MissingChunks)
        {
            sendingPart = number;
            activity = $"Wysyłanie części {number + 1} z {plan.Count}…";
            StateHasChanged();
            var offset = checked((int)(number * plan.ChunkSize));
            var length = checked((int)plan.SizeOf(number));
            byte[] bytes;
            try
            {
                bytes = sample
                    ? Sample.AsSpan(offset, length).ToArray()
                    : await selected!.InvokeAsync<byte[]>("read", Life, offset, length);
            }
            catch (JSException)
            {
                if (selected is not null) await selected.DisposeAsync();
                selected = null;
                error = "Przeglądarka utraciła dostęp do pliku. Wybierz ponownie oryginał.";
                return;
            }
            if (bytes.Length != length) throw new IOException();

            if (pauseRequested) return;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Life);
            timeout.CancelAfter(TimeSpan.FromSeconds(35));
            activePart = timeout;
            PartReceipt? receipt;
            try
            {
                if (!Accepted(await Client.PutAsync(id, number, bytes, timeout.Token), out receipt)) return;
            }
            catch (Exception ex) when (pauseRequested && ex is OperationCanceledException or HttpRequestException)
            {
                // The server may have received the bytes. A resume re-reads its receipts.
                return;
            }
            finally { activePart = null; }
            var measured = plan.Measure([.. progress.UploadedChunks, number]);
            if (receipt.ChunkNumber != number || receipt.UploadedBytes != measured.UploadedBytes)
            {
                if (await RefreshAsync())
                    error = "Postęp zmienił się w innym oknie. Sprawdź potwierdzone części i wznów.";
                return;
            }
            progress = measured;
            if (!progress.Complete && (single || pauseRequested)) return;
        }

        sendingPart = null;
        activity = "Scalanie pliku…";
        StateHasChanged();
        if (!Accepted(await Client.FinishAsync(id, Life), out var result)) return;
        if (string.IsNullOrEmpty(result.BlobId) || result.Size != plan.TotalBytes || result.FileName != name)
            throw new JsonException();
        finalId = result.BlobId;
        await ForgetAsync();
    });

    private Task CheckAsync() => RunAsync("Pobieranie postępu…", async () => { await RefreshAsync(); });

    private Task StopAsync() => RunAsync("Anulowanie…", async () =>
    {
        if (ticket is not null && Accepted(await Client.CancelAsync(ticket.Id, Life), out _))
        {
            await ForgetAsync();
            recover = lost = false;
            progress = plan.Measure([]);
            if (NeedsFile) UseSample();
        }
    });

    private async Task PauseAsync()
    {
        pauseRequested = true;
        if (activePart is not null) await activePart.CancelAsync();
    }

    private Task DownloadAsync() => RunAsync("Pobieranie…", async () =>
    {
        if (finalId is not null) error = await Downloads.SaveAsync(finalId, name, Life);
    });

    private async Task RunAsync(string status, Func<Task> action)
    {
        if (Busy || lifetime.IsCancellationRequested) return;
        activity = status;
        error = null;
        try { await action(); }
        catch (Exception ex) when (IsTransportError(ex)) { TransportError(); }
        finally
        {
            if (lost && !lifetime.IsCancellationRequested) await ForgetAsync();
            activity = null;
            pauseRequested = false;
            sendingPart = null;
        }
    }

    private static bool IsTransportError(Exception ex) =>
        ex is HttpRequestException or JSException or OperationCanceledException or JsonException or IOException;

    private void TransportError()
    {
        if (lifetime.IsCancellationRequested) return;
        error = ticket is null
            ? "Nie udało się połączyć z serwerem. Sprawdź adres i spróbuj ponownie."
            : "Brak potwierdzenia z serwera. Przy wznowieniu sprawdzimy, które części dotarły.";
    }

    private static TransferPlan SamplePlan => TransferPlan.Create(Sample.LongLength, 32 * 1024) is TransferPlan ready
        ? ready : throw new InvalidOperationException("Nieprawidłowy plik przykładowy.");

    private void UseSample()
    {
        sample = true;
        stamp = SampleVersion;
        name = SampleName;
        plan = SamplePlan;
        progress = plan.Measure([]);
    }

    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync();
        if (selected is not null) await selected.DisposeAsync();
        lifetime.Dispose();
    }
}
