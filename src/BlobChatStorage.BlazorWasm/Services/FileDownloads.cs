using Microsoft.JSInterop;

namespace BlobChatStorage.BlazorWasm.Services;

public sealed class FileDownloads(HttpClient http, IJSRuntime js)
{
    public async Task<string?> SaveAsync(string id, string fileName, CancellationToken ct = default)
    {
        try
        {
            using var response = await http.GetAsync($"download/{Uri.EscapeDataString(id)}",
                HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                return "Plik jest niedostępny. Sprawdź dostęp do rozmowy i odśwież listę.";
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var reference = new DotNetStreamReference(stream, leaveOpen: true);
            await js.InvokeVoidAsync("blobFiles.save", ct, fileName, reference);
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is JSException or HttpRequestException or IOException or OperationCanceledException)
        {
            return "Nie udało się pobrać pliku. Spróbuj ponownie.";
        }
    }
}
