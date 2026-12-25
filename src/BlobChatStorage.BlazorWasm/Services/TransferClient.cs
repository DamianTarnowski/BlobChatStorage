using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using BlobChatStorage.Core.Models;

namespace BlobChatStorage.BlazorWasm.Services;

internal sealed record Started(string UploadId, int TotalChunks, long ChunkSize);
internal sealed record PartReceipt(int ChunkNumber, long UploadedBytes);
internal sealed record Stored(string BlobId, string FileName, long Size);
internal sealed record Cancelled(string Message);
internal sealed record UploadState(string UploadId, string FileName, long TotalSize, long ChunkSize,
    int[] UploadedChunks, long UploadedBytes, bool CanResume, string? FinalBlobId);
internal sealed record Bookmark(string Id, bool Sample, string Stamp);
internal union Reply<T>(T, TransferRefusal) where T : class;

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Started))]
[JsonSerializable(typeof(PartReceipt))]
[JsonSerializable(typeof(Stored))]
[JsonSerializable(typeof(Cancelled))]
[JsonSerializable(typeof(UploadState))]
[JsonSerializable(typeof(Bookmark))]
internal partial class TransferJson : JsonSerializerContext;

/// <summary>One attempt per user action. A resume starts with the server's receipt list.</summary>
internal sealed class TransferClient(HttpClient http)
{
    public const string Chat = "demo-chat";
    public Uri Endpoint => http.BaseAddress!;

    public Task<Reply<Started>> StartAsync(string name, TransferPlan plan, CancellationToken ct) =>
        SendAsync(new(HttpMethod.Post, $"chunked/initiate?fileName={Uri.EscapeDataString(name)}" +
            $"&chatId={Chat}&totalSize={plan.TotalBytes}&chunkSize={plan.ChunkSize}"), TransferJson.Default.Started, ct);

    public Task<Reply<UploadState>> ReadAsync(string id, CancellationToken ct) =>
        SendAsync(new(HttpMethod.Get, PathFor(id) + "/resume"), TransferJson.Default.UploadState, ct);

    public Task<Reply<PartReceipt>> PutAsync(string id, int index, byte[] bytes, CancellationToken ct)
    {
        var data = new MultipartFormDataContent { { new ByteArrayContent(bytes), "chunk", "part.bin" } };
        return SendAsync(new(HttpMethod.Post, $"{PathFor(id)}/chunk/{index}") { Content = data },
            TransferJson.Default.PartReceipt, ct);
    }

    public Task<Reply<Stored>> FinishAsync(string id, CancellationToken ct) =>
        SendAsync(new(HttpMethod.Post, PathFor(id) + "/finalize"), TransferJson.Default.Stored, ct);

    public Task<Reply<Cancelled>> CancelAsync(string id, CancellationToken ct) =>
        SendAsync(new(HttpMethod.Delete, PathFor(id)), TransferJson.Default.Cancelled, ct);

    private static string PathFor(string id) => "chunked/" + Uri.EscapeDataString(id);

    private async Task<Reply<T>> SendAsync<T>(HttpRequestMessage request, JsonTypeInfo<T> type, CancellationToken ct)
        where T : class
    {
        using (request)
        using (var response = await http.SendAsync(request, ct))
        {
            if (response.IsSuccessStatusCode)
            {
                var result = await response.Content.ReadFromJsonAsync(type, ct);
                if (result is not null) return result;
                throw new JsonException();
            }

            return response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => new TransferRefusal("signin", "Zaloguj się, aby wysłać plik."),
                HttpStatusCode.Forbidden => new TransferRefusal("access", "To konto nie ma dostępu do tej rozmowy."),
                HttpStatusCode.NotFound or HttpStatusCode.Gone =>
                    new TransferRefusal("gone", "Sesja wygasła lub została usunięta. Zacznij nowy transfer."),
                HttpStatusCode.Conflict => new TransferRefusal("conflict", "Stan sesji się zmienił. Odśwież postęp."),
                HttpStatusCode.TooManyRequests => new TransferRefusal("limit", "Odczekaj minutę przed kolejną próbą."),
                HttpStatusCode.RequestEntityTooLarge =>
                    new TransferRefusal("size", "Plik przekracza limit serwera."),
                HttpStatusCode.BadRequest =>
                    new TransferRefusal("invalid", "Serwer odrzucił dane. Sprawdź plik i odśwież postęp."),
                _ => new TransferRefusal("busy", "Serwer jest chwilowo niedostępny. Spróbuj ponownie za chwilę.")
            };
        }
    }
}
