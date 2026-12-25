using BlobChatStorage.Api.Services;
using ImageMagick;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;

namespace BlobChatStorage.Api.Tests;

public sealed class TransferApiTests(BlobApiFactory factory) : IClassFixture<BlobApiFactory>
{
    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        using (response)
        {
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
    }

    private static async Task<string> StartAsync(HttpClient client)
    {
        var created = await ReadAsync(await client.PostAsync(
            "/chunked/initiate?fileName=sample.txt&chatId=field&totalSize=7&chunkSize=3", null));
        Assert.Equal(3, created.GetProperty("totalChunks").GetInt32());
        return created.GetProperty("uploadId").GetString()!;
    }

    private static async Task<HttpResponseMessage> PartAsync(HttpClient client, string id, int index, string text)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(text)), "chunk", "part.bin");
        return await client.PostAsync($"/chunked/{id}/chunk/{index}", form);
    }

    [Fact]
    public async Task OutOfOrderProgressUsesBytesInBothHttpAndSignalR()
    {
        using var client = factory.CreateClient();
        var id = await StartAsync(client);
        await using var hub = new HubConnectionBuilder().WithUrl(new Uri(client.BaseAddress!, "uploadHub"), o =>
        {
            o.Transports = HttpTransportType.LongPolling;
            o.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
        }).Build();

        var progress = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = hub.On<string, int, int, double>("OnChunkUploaded", (transfer, index, count, percent) =>
        {
            if (transfer == id && index == 2 && count == 3) progress.TrySetResult(percent);
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await hub.StartAsync(timeout.Token);
        await hub.InvokeAsync("JoinUploadGroup", id, timeout.Token);
        var last = await ReadAsync(await PartAsync(client, id, 2, "g"));
        Assert.Equal(1, last.GetProperty("uploadedBytes").GetInt64());
        Assert.Equal(14.3, last.GetProperty("percent").GetDouble(), 1);
        Assert.Equal(14.3, await progress.Task.WaitAsync(timeout.Token), 1);

        var retry = await ReadAsync(await PartAsync(client, id, 2, "g"));
        Assert.Equal(1, retry.GetProperty("confirmedParts").GetInt32());
        using var conflict = await PartAsync(client, id, 2, "x");
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var status = await ReadAsync(await client.GetAsync($"/chunked/{id}/status"));
        Assert.Equal("1/3", status.GetProperty("progress").GetString());
        Assert.Equal([0, 1], status.GetProperty("missingChunks").EnumerateArray().Select(i => i.GetInt32()));
        Assert.Equal(1, status.GetProperty("uploadedBytes").GetInt64());
    }

    [Fact]
    public async Task ASecondHostRecoversTheReceiptsAndReplaysCompletion()
    {
        var store = Directory.CreateTempSubdirectory("blob-chat-tests-");
        await using var reopened = new BlobApiFactory(store, keepStore: false);
        string id;
        await using (var first = new BlobApiFactory(store, keepStore: true))
        {
            using var initial = first.CreateClient();
            id = await StartAsync(initial);
            await ReadAsync(await PartAsync(initial, id, 2, "g"));
            await ReadAsync(await PartAsync(initial, id, 0, "abc"));
        }

        using var client = reopened.CreateClient();
        var status = await ReadAsync(await client.GetAsync($"/chunked/{id}/resume"));
        Assert.Equal([0, 2], status.GetProperty("uploadedChunks").EnumerateArray().Select(i => i.GetInt32()));
        Assert.Equal(4, status.GetProperty("uploadedBytes").GetInt64());
        Assert.True(status.GetProperty("canResume").GetBoolean());
        var next = await ReadAsync(await client.GetAsync($"/chunked/{id}/next-missing"));
        Assert.Equal(1, next.GetProperty("nextChunk").GetInt32());
        using var early = await client.PostAsync($"/chunked/{id}/finalize", null);
        Assert.Equal(HttpStatusCode.BadRequest, early.StatusCode);

        var complete = await ReadAsync(await PartAsync(client, id, 1, "def"));
        Assert.Equal(100, complete.GetProperty("percent").GetDouble());
        var calls = await Task.WhenAll(client.PostAsync($"/chunked/{id}/finalize", null),
            client.PostAsync($"/chunked/{id}/finalize", null));
        var stored = await ReadAsync(calls[0]);
        var repeated = await ReadAsync(calls[1]);
        var blobId = stored.GetProperty("blobId").GetString();
        Assert.False(string.IsNullOrWhiteSpace(blobId));
        Assert.Equal(blobId, repeated.GetProperty("blobId").GetString());
        Assert.Equal("abcdefg", await client.GetStringAsync($"/download/{blobId}"));
        var listing = await ReadAsync(await client.GetAsync("/files/field"));
        Assert.Single(listing.EnumerateArray());
        var finished = await ReadAsync(await client.GetAsync($"/chunked/{id}/status"));
        Assert.False(finished.GetProperty("canResume").GetBoolean());
        Assert.Equal(blobId, finished.GetProperty("finalBlobId").GetString());
        Assert.Equal(7, finished.GetProperty("uploadedBytes").GetInt64());
        using var cancel = await client.DeleteAsync($"/chunked/{id}");
        Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
        Assert.Equal("abcdefg", await client.GetStringAsync($"/download/{blobId}"));
    }

    private static async Task<string> UploadAsync(HttpClient client, string name, byte[] bytes)
    {
        var start = await ReadAsync(await client.PostAsync(
            $"/chunked/initiate?fileName={name}&chatId=field&totalSize={bytes.Length}&chunkSize={bytes.Length}", null));
        var id = start.GetProperty("uploadId").GetString();
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(bytes), "chunk", "part.bin");
        await ReadAsync(await client.PostAsync($"/chunked/{id}/chunk/0", form));
        var file = await ReadAsync(await client.PostAsync($"/chunked/{id}/finalize", null));
        return file.GetProperty("blobId").GetString()!;
    }

    private static async Task WaitForWorkAsync(DirectoryInfo root, string blobId)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var path = Path.Combine(root.FullName, ".processing", blobId);
        while (File.Exists(path + ".work"))
            await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token);
        Assert.False(File.Exists(path + ".failed"));
    }

    [Fact]
    public async Task RestartFinishesInterruptedWorkOnceEvenWhenTheSuccessReceiptWasLost()
    {
        var root = Directory.CreateTempSubdirectory("blob-chat-tests-");
        await using var reopened = new BlobApiFactory(root, keepStore: false);
        string fileId;
        using var image = new MagickImage(MagickColors.Gold, 32, 16);
        var bytes = image.ToByteArray(MagickFormat.Png);
        await using (var first = new BlobApiFactory(root, keepStore: true, pauseWorker: true))
        {
            using var initial = first.CreateClient();
            fileId = await UploadAsync(initial, "sample.png", bytes);
            Assert.Equal(0, (await ReadAsync(await initial.GetAsync($"/thumbnails/{fileId}"))).GetArrayLength());
            Assert.Equal(bytes, await initial.GetByteArrayAsync($"/download/{fileId}"));
        }

        var marker = Path.Combine(root.FullName, ".processing", fileId + ".work");
        Assert.True(File.Exists(marker));
        await using (var second = new BlobApiFactory(root, keepStore: true))
        {
            using var client = second.CreateClient();
            await WaitForWorkAsync(root, fileId);
            Assert.Equal(3, (await ReadAsync(await client.GetAsync($"/thumbnails/{fileId}"))).GetArrayLength());
            Assert.Equal(1, (await ReadAsync(await client.GetAsync($"/compression/{fileId}/all"))).GetArrayLength());
        }

        // Recreate only the unacknowledged intent. All bytes and rows come
        // from the real encoder. The next host must reuse the existing variants.
        using (new ProcessingJournal(root.FullName).Stage(fileId)) { }
        using var final = reopened.CreateClient();
        await WaitForWorkAsync(root, fileId);
        Assert.Equal(3, (await ReadAsync(await final.GetAsync($"/thumbnails/{fileId}"))).GetArrayLength());
        Assert.Equal(1, (await ReadAsync(await final.GetAsync($"/compression/{fileId}/all"))).GetArrayLength());
        Assert.Equal(bytes, await final.GetByteArrayAsync($"/download/{fileId}"));
    }

    [Fact]
    public async Task ASecondJournalCannotClaimTheFileDuringPublication()
    {
        var root = Directory.CreateTempSubdirectory("blob-chat-tests-");
        await using var host = new BlobApiFactory(root, keepStore: false);
        var id = Guid.NewGuid().ToString();
        var journal = new ProcessingJournal(root.FullName);
        using (journal.Stage(id))
        {
            using var client = host.CreateClient();
            Assert.True((await client.GetAsync("/")).IsSuccessStatusCode);
            Assert.True(File.Exists(Path.Combine(root.FullName, ".processing", id + ".work")));
        }
        // There is no metadata row, as after a rollback.
        await WaitForWorkAsync(root, id);
        Assert.False(File.Exists(Path.Combine(root.FullName, ".processing", id + ".work")));
    }

    private sealed class VideoFact : FactAttribute
    {
        public VideoFact()
        {
            if (Environment.GetEnvironmentVariable("BLOBCHAT_TEST_FFMPEG") != "1")
                Skip = "Set BLOBCHAT_TEST_FFMPEG=1 with FFmpeg and ffprobe on PATH.";
        }
    }

    [VideoFact]
    public async Task VideoGetsOneSetOfConfiguredBitratesAndThumbnails()
    {
        var root = Directory.CreateTempSubdirectory("blob-chat-tests-");
        await using var host = new BlobApiFactory(root, keepStore: false);
        using var client = host.CreateClient();
        var path = Path.Combine(root.FullName, "clip.mp4");
        var start = new System.Diagnostics.ProcessStartInfo("ffmpeg") { UseShellExecute = false };
        foreach (var arg in new[] { "-v", "error", "-nostdin", "-f", "lavfi", "-i",
            "color=c=red:s=256x144:r=10:d=0.5", "-an", "-c:v", "libx264", "-threads", "2", path })
            start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start)!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        var fileId = await UploadAsync(client, "clip.mp4", await File.ReadAllBytesAsync(path));
        await WaitForWorkAsync(root, fileId);
        var videos = await ReadAsync(await client.GetAsync($"/compression/{fileId}/video-variants"));
        Assert.Equal(new[] { 800, 1500, 3000 }, videos.EnumerateArray().Select(i => i.GetProperty("bitrateKbps").GetInt32()));
        Assert.All(videos.EnumerateArray(), item => Assert.Equal("144p", item.GetProperty("variantLabel").GetString()));
        Assert.Equal(3, (await ReadAsync(await client.GetAsync($"/thumbnails/{fileId}"))).GetArrayLength());
    }

    [Fact]
    public async Task RejoiningAChatReceivesItsReadyPreview()
    {
        using var client = factory.CreateClient();
        await using var hub = new HubConnectionBuilder().WithUrl(new Uri(client.BaseAddress!, "uploadHub"), o =>
        {
            o.Transports = HttpTransportType.LongPolling;
            o.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
        }).Build();

        var updates = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var ready = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = hub.On<string, JsonElement[]>("OnThumbnailsGenerated", (fileId, items) =>
        {
            if (items.Length == 3)
            {
                updates.Enqueue(fileId);
                ready.TrySetResult(fileId);
            }
        });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await hub.StartAsync(deadline.Token);
        await hub.InvokeAsync("JoinChatGroup", "field", deadline.Token);
        await hub.InvokeAsync("LeaveChatGroup", "field", deadline.Token);
        using var image = new MagickImage(MagickColors.Gold, 32, 16);
        var bytes = image.ToByteArray(MagickFormat.Png);
        var earlier = await UploadAsync(client, "old.png", bytes);
        await WaitForWorkAsync(new DirectoryInfo(factory.StoragePath), earlier);
        await hub.InvokeAsync("JoinChatGroup", "field", deadline.Token);
        var latest = await UploadAsync(client, "new.png", bytes);
        Assert.Equal(latest, await ready.Task.WaitAsync(deadline.Token));
        Assert.Equal([latest], updates);
    }

    [Fact]
    public async Task NewImageGetsReadablePreviewAfterFinalization()
    {
        using var client = factory.CreateClient();
        using var image = new MagickImage(MagickColors.Gold, 32, 16);
        var bytes = image.ToByteArray(MagickFormat.Png);
        var start = await ReadAsync(await client.PostAsync(
            $"/chunked/initiate?fileName=sample.png&chatId=field&totalSize={bytes.Length}&chunkSize=65536", null));
        var id = start.GetProperty("uploadId").GetString();
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(bytes), "chunk", "part.bin");
        await ReadAsync(await client.PostAsync($"/chunked/{id}/chunk/0", form));
        var file = await ReadAsync(await client.PostAsync($"/chunked/{id}/finalize", null));
        var fileId = file.GetProperty("blobId").GetString();
        Assert.Equal(bytes, await client.GetByteArrayAsync($"/download/{fileId}"));

        // The worker is asynchronous. Wait only for this file, under a fixed deadline.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while ((await ReadAsync(await client.GetAsync($"/thumbnails/{fileId}", deadline.Token))).GetArrayLength() < 3)
            await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token);

        using var preview = await client.GetAsync($"/thumbnails/{fileId}/Small", deadline.Token);
        preview.EnsureSuccessStatusCode();
        Assert.True(preview.Headers.CacheControl?.NoStore);
        Assert.Equal("image/webp", preview.Content.Headers.ContentType?.MediaType);
        using var decoded = new MagickImage(await preview.Content.ReadAsByteArrayAsync(deadline.Token));
        Assert.Equal(150u, decoded.Width);
        Assert.Equal(75u, decoded.Height);
        Assert.Equal(MagickFormat.WebP, decoded.Format);
    }

    [Fact]
    public async Task VisibilityChangesApplyToFreshAndConditionalDownloads()
    {
        using var client = factory.CreateClient();
        var id = await StartAsync(client);
        await ReadAsync(await PartAsync(client, id, 0, "abc"));
        await ReadAsync(await PartAsync(client, id, 1, "def"));
        await ReadAsync(await PartAsync(client, id, 2, "g"));
        var result = await ReadAsync(await client.PostAsync($"/chunked/{id}/finalize", null));
        var blob = result.GetProperty("blobId").GetString();
        using var downloaded = await client.GetAsync($"/download/{blob}");
        downloaded.EnsureSuccessStatusCode();
        Assert.NotNull(downloaded.Headers.ETag);
        await ReadAsync(await client.DeleteAsync($"/files/{blob}/soft?visibleFor=00:10:00"));
        Assert.Equal("abcdefg", await client.GetStringAsync($"/download/{blob}"));
        await ReadAsync(await client.PostAsync($"/files/{blob}/restore", null));
        await ReadAsync(await client.DeleteAsync($"/files/{blob}/soft"));
        using var cached = new HttpRequestMessage(HttpMethod.Get, $"/download/{blob}");
        cached.Headers.IfNoneMatch.Add(downloaded.Headers.ETag);
        using var hidden = await client.SendAsync(cached);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        await ReadAsync(await client.PostAsync($"/files/{blob}/restore", null));
        Assert.Equal("abcdefg", await client.GetStringAsync($"/download/{blob}"));
    }

    [Fact]
    public async Task CancelledSessionStaysClosed()
    {
        using var client = factory.CreateClient();
        var id = await StartAsync(client);
        await ReadAsync(await PartAsync(client, id, 0, "abc"));
        await ReadAsync(await client.DeleteAsync($"/chunked/{id}"));
        var state = await ReadAsync(await client.GetAsync($"/chunked/{id}/status"));
        Assert.Equal("Cancelled", state.GetProperty("status").GetString());
        Assert.False(state.GetProperty("canResume").GetBoolean());
        using var denied = await PartAsync(client, id, 1, "def");
        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        using var finish = await client.PostAsync($"/chunked/{id}/finalize", null);
        Assert.Equal(HttpStatusCode.Conflict, finish.StatusCode);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(7, 0)]
    [InlineData(7, -2)]
    [InlineData(16385, 1)]
    public async Task InvalidPlanIsRejectedBeforeCreatingAReceipt(long total, long part)
    {
        using var client = factory.CreateClient();
        using var result = await client.PostAsync(
            $"/chunked/initiate?fileName=sample.txt&chatId=field&totalSize={total}&chunkSize={part}", null);
        Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
    }
}
