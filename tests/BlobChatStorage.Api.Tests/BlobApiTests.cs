using Microsoft.AspNetCore.Mvc.Testing;
using System.Text.Json;
using System.Text;
using System.Net;

namespace BlobChatStorage.Api.Tests;

public class BlobApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public BlobApiTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory;
        _client = _factory.CreateClient();
    }

    [Fact]
    public async Task UploadFile_ShouldReturnSuccess()
    {
        // Arrange
        var content = "Hello, World!"u8.ToArray();
        var fileName = "test.txt";
        var chatId = "test-chat";

        using var multipartContent = new MultipartFormDataContent();
        multipartContent.Add(new ByteArrayContent(content), "file", fileName);

        // Act
        var response = await _client.PostAsync($"/upload?chatId={chatId}", multipartContent);

        // Assert
        response.EnsureSuccessStatusCode();
        var responseContent = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(responseContent);
        string? blobId = null;
        if (doc.RootElement.TryGetProperty("blob", out var blobEl))
        {
            if (blobEl.TryGetProperty("id", out var idLower)) blobId = idLower.GetString();
            else blobId = blobEl.GetProperty("Id").GetString();
        }
        else if (doc.RootElement.TryGetProperty("id", out var idEl))
        {
            blobId = idEl.GetString();
        }
        Assert.False(string.IsNullOrEmpty(blobId));
        Assert.Contains(fileName, responseContent);
    }

    [Fact]
    public async Task SoftDelete_And_Restore_Endpoints_ShouldAffectListing_And_Download()
    {
        // Upload
        var content = "Hello, World!"u8.ToArray();
        var fileName = "soft.txt";
        var chatId = "ephemeral";

        using var mp = new MultipartFormDataContent();
        mp.Add(new ByteArrayContent(content), "file", fileName);
        var uploadResp = await _client.PostAsync($"/upload?chatId={chatId}", mp);
        uploadResp.EnsureSuccessStatusCode();
        var uploadJson = await uploadResp.Content.ReadAsStringAsync();
        using var doc2 = JsonDocument.Parse(uploadJson);
        string? blobId = null;
        if (doc2.RootElement.TryGetProperty("blob", out var blobEl))
        {
            if (blobEl.TryGetProperty("id", out var idLower)) blobId = idLower.GetString();
            else blobId = blobEl.GetProperty("Id").GetString();
        }
        else if (doc2.RootElement.TryGetProperty("id", out var idEl))
        {
            blobId = idEl.GetString();
        }

        // Soft delete
        var softResp = await _client.DeleteAsync($"/files/{blobId}/soft");
        softResp.EnsureSuccessStatusCode();

        // Listing should not include
        var listResp = await _client.GetAsync($"/files/{chatId}");
        listResp.EnsureSuccessStatusCode();
        var listJson = await listResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain(blobId, listJson);

        // Download should 404
        var dlResp = await _client.GetAsync($"/download/{blobId}");
        Assert.Equal(HttpStatusCode.NotFound, dlResp.StatusCode);

        // Restore
        var restoreResp = await _client.PostAsync($"/files/{blobId}/restore", null);
        restoreResp.EnsureSuccessStatusCode();

        // Listing should include
        var list2 = await _client.GetAsync($"/files/{chatId}");
        list2.EnsureSuccessStatusCode();
        var listJson2 = await list2.Content.ReadAsStringAsync();
        Assert.Contains(blobId!, listJson2);
    }

    [Fact]
    public async Task Expire_Endpoint_ShouldHideFromListing_And_Download()
    {
        var content = "TTL"u8.ToArray();
        var fileName = "ttl.txt";
        var chatId = "ephemeral";

        using var mp = new MultipartFormDataContent();
        mp.Add(new ByteArrayContent(content), "file", fileName);
        var uploadResp = await _client.PostAsync($"/upload?chatId={chatId}", mp);
        uploadResp.EnsureSuccessStatusCode();
        var uploadJson = await uploadResp.Content.ReadAsStringAsync();
        using var doc3 = JsonDocument.Parse(uploadJson);
        string? blobId = null;
        if (doc3.RootElement.TryGetProperty("blob", out var blobEl))
        {
            if (blobEl.TryGetProperty("id", out var idLower)) blobId = idLower.GetString();
            else blobId = blobEl.GetProperty("Id").GetString();
        }
        else if (doc3.RootElement.TryGetProperty("id", out var idEl))
        {
            blobId = idEl.GetString();
        }

        // Ustaw TTL na 1 sekundę i odczekaj
        var expireResp = await _client.PostAsync($"/files/{blobId}/expire?ttl=00:00:01", null);
        expireResp.EnsureSuccessStatusCode();
        await Task.Delay(1100);

        // Listing
        var listResp = await _client.GetAsync($"/files/{chatId}");
        listResp.EnsureSuccessStatusCode();
        var listJson = await listResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain(blobId, listJson);

        // Download 404
        var dlResp = await _client.GetAsync($"/download/{blobId}");
        Assert.Equal(HttpStatusCode.NotFound, dlResp.StatusCode);
    }

    [Fact]
    public async Task GetBlobs_ShouldReturnList()
    {
        // Act - Using correct endpoint path
        var response = await _client.GetAsync("/files/test-chat");

        // Assert
        response.EnsureSuccessStatusCode();
        var responseContent = await response.Content.ReadAsStringAsync();
        
        // Should return JSON array (even if empty)
        Assert.True(responseContent.StartsWith("[") && responseContent.EndsWith("]"));
    }

    [Fact]
    public async Task Signed_Download_ShouldWork_And_ValidateToken()
    {
        // Login admin to get JWT
        var loginPayload = new { Email = "admin@demo.com", Password = "admin123" };
        var loginResp = await _client.PostAsync("/auth/login", new StringContent(JsonSerializer.Serialize(loginPayload), Encoding.UTF8, "application/json"));
        loginResp.EnsureSuccessStatusCode();
        var loginJson = await loginResp.Content.ReadAsStringAsync();
        var loginRoot = JsonDocument.Parse(loginJson).RootElement;
        var token = loginRoot.TryGetProperty("accessToken", out var at)
            ? at.GetString()
            : loginRoot.GetProperty("AccessToken").GetString();
        _client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        // Upload zwykły
        var content = "Hello Signed"u8.ToArray();
        var fileName = "signed.txt";
        var chatId = "signed-chat";
        using var mp = new MultipartFormDataContent();
        mp.Add(new ByteArrayContent(content), "file", fileName);
        var up = await _client.PostAsync($"/upload?chatId={chatId}", mp);
        up.EnsureSuccessStatusCode();
        var upJson = await up.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(upJson);
        string? blobId = null;
        if (doc.RootElement.TryGetProperty("blob", out var blobObj))
        {
            blobId = blobObj.TryGetProperty("Id", out var idProp) ? idProp.GetString() : blobObj.GetProperty("id").GetString();
        }
        else
        {
            blobId = doc.RootElement.TryGetProperty("Id", out var idRoot) ? idRoot.GetString() : doc.RootElement.GetProperty("id").GetString();
        }

        // Wygeneruj signed URL
        var sigResp = await _client.PostAsync($"/files/{blobId}/signed-url", null);
        sigResp.EnsureSuccessStatusCode();
        var sigJson = await sigResp.Content.ReadAsStringAsync();
        var sigRoot = JsonDocument.Parse(sigJson).RootElement;
        var url = sigRoot.TryGetProperty("url", out var urlLower)
            ? urlLower.GetString()
            : sigRoot.GetProperty("Url").GetString();

        // Pobierz po signed URL
        var dl = await _client.GetAsync(url);
        dl.EnsureSuccessStatusCode();

        // Zły token
        var bad = await _client.GetAsync("/signed/invalidtoken.parts");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task Presigned_Upload_ShouldWork_And_Reject_BadMime()
    {
        // Login user
        var loginPayload = new { Email = "user@demo.com", Password = "user123" };
        var loginResp = await _client.PostAsync("/auth/login", new StringContent(JsonSerializer.Serialize(loginPayload), Encoding.UTF8, "application/json"));
        loginResp.EnsureSuccessStatusCode();
        var loginJson = await loginResp.Content.ReadAsStringAsync();
        var loginRoot = JsonDocument.Parse(loginJson).RootElement;
        var token = loginRoot.TryGetProperty("accessToken", out var at)
            ? at.GetString()
            : loginRoot.GetProperty("AccessToken").GetString();
        _client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        var chatId = "demo-chat"; // user@demo.com ma dostęp do demo-chat
        var fileName = "pu.txt";
        var payload = new { fileName, chatId, ttlSeconds = 120 };
        var body = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        var presign = await _client.PostAsync("/uploads/presign", body);
        presign.EnsureSuccessStatusCode();
        var presignJson = await presign.Content.ReadAsStringAsync();
        var presignRoot = JsonDocument.Parse(presignJson).RootElement;
        var url = presignRoot.TryGetProperty("url", out var urlLower)
            ? urlLower.GetString()
            : (presignRoot.TryGetProperty("Url", out var urlProp)
                ? urlProp.GetString()
                : presignRoot.GetProperty("UrlPath").GetString());

        // Ustal poprawny Content-Length, by token nie był odrzucany przez size_mismatch
        var payloadBytes = Encoding.UTF8.GetBytes("Hello World");
        var put = await _client.PutAsync(url, new ByteArrayContent(payloadBytes));
        var putBody = await put.Content.ReadAsStringAsync();
        Assert.True(put.IsSuccessStatusCode, $"Presigned PUT failed: {(int)put.StatusCode} {put.ReasonPhrase} Body: {putBody}");

        // Zły MIME (np. rozszerzenie nie dozwolone)
        var payload2 = new { fileName = "file.exe", chatId, size = 1 };
        var body2 = new StringContent(JsonSerializer.Serialize(payload2), Encoding.UTF8, "application/json");
        var presign2 = await _client.PostAsync("/uploads/presign", body2);
        Assert.Equal(HttpStatusCode.BadRequest, presign2.StatusCode);
    }

    [Fact]
    public async Task Chunked_FullFlow_Finalize_ShouldProduceBlob()
    {
        var chatId = "chunky";
        var fileName = "big.bin";
        var totalSize = 6;
        var chunk1 = new byte[] {1,2,3};
        var chunk2 = new byte[] {4,5,6};

        var init = await _client.PostAsync($"/chunked/initiate?fileName={fileName}&totalSize={totalSize}&chatId={chatId}&chunkSize=3", null);
        init.EnsureSuccessStatusCode();
        var initJson = await init.Content.ReadAsStringAsync();
        var root = JsonDocument.Parse(initJson).RootElement;
        var uploadId = root.TryGetProperty("UploadId", out var upId) ? upId.GetString() : root.GetProperty("uploadId").GetString();

        using var mp1 = new MultipartFormDataContent();
        mp1.Add(new ByteArrayContent(chunk1), "chunk", "c1");
        var up1 = await _client.PostAsync($"/chunked/{uploadId}/chunk/0", mp1);
        up1.EnsureSuccessStatusCode();

        using var mp2 = new MultipartFormDataContent();
        mp2.Add(new ByteArrayContent(chunk2), "chunk", "c2");
        var up2 = await _client.PostAsync($"/chunked/{uploadId}/chunk/1", mp2);
        up2.EnsureSuccessStatusCode();

        var fin = await _client.PostAsync($"/chunked/{uploadId}/finalize", null);
        fin.EnsureSuccessStatusCode();
        var finJson = await fin.Content.ReadAsStringAsync();
        Assert.Contains("blobid", finJson.ToLowerInvariant());
    }

    [Fact]
    public async Task Admin_Endpoints_ShouldRespond()
    {
        // Login admin
        var loginPayload = new { Email = "admin@demo.com", Password = "admin123" };
        var loginResp = await _client.PostAsync("/auth/login", new StringContent(JsonSerializer.Serialize(loginPayload), Encoding.UTF8, "application/json"));
        loginResp.EnsureSuccessStatusCode();
        var loginJson = await loginResp.Content.ReadAsStringAsync();
        var loginRoot = JsonDocument.Parse(loginJson).RootElement;
        var token = loginRoot.TryGetProperty("accessToken", out var at)
            ? at.GetString()
            : loginRoot.GetProperty("AccessToken").GetString();
        _client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        // Upload
        var content = "admin"u8.ToArray();
        var fileName = "admin.txt";
        var chatId = "adm";
        using var mp = new MultipartFormDataContent();
        mp.Add(new ByteArrayContent(content), "file", fileName);
        var up = await _client.PostAsync($"/upload?chatId={chatId}", mp);
        up.EnsureSuccessStatusCode();
        var upJson = await up.Content.ReadAsStringAsync();
        var docUp = JsonDocument.Parse(upJson).RootElement;
        var blobId = docUp.TryGetProperty("blob", out var b)
            ? (b.TryGetProperty("Id", out var idUp) ? idUp.GetString() : b.GetProperty("id").GetString())
            : (docUp.TryGetProperty("Id", out var idRoot2) ? idRoot2.GetString() : docUp.GetProperty("id").GetString());

        // Admin metadata (w środowisku testowym AllowAnonymous)
        var meta = await _client.GetAsync($"/admin/files/{blobId}");
        meta.EnsureSuccessStatusCode();

        var raw = await _client.GetAsync($"/admin/files/{blobId}/download");
        raw.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task ChunkedUpload_Initiate_ShouldReturnUploadId()
    {
        // Arrange
        var fileName = "large-file.txt";
        var totalSize = 1024L;
        var chatId = "test-chat";

        // Act
        var response = await _client.PostAsync(
            $"/chunked/initiate?fileName={fileName}&totalSize={totalSize}&chatId={chatId}", 
            null);

        // Assert
        response.EnsureSuccessStatusCode();
        var responseContent = await response.Content.ReadAsStringAsync();
        
        Assert.Contains("uploadid", responseContent.ToLowerInvariant());
        Assert.Contains("totalchunks", responseContent.ToLowerInvariant());
    }

    [Fact]
    public async Task HealthCheck_ShouldReturnOk()
    {
        // Act
        var response = await _client.GetAsync("/");

        // Assert
        response.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Download_ShouldReturn304_WhenIfNoneMatchMatches()
    {
        var content = "etag"u8.ToArray();
        var fileName = "etag.txt";
        var chatId = "etag-chat";
        using var mp = new MultipartFormDataContent();
        mp.Add(new ByteArrayContent(content), "file", fileName);
        var up = await _client.PostAsync($"/upload?chatId={chatId}", mp);
        up.EnsureSuccessStatusCode();
        var upJson = await up.Content.ReadAsStringAsync();
        var root = JsonDocument.Parse(upJson).RootElement;
        var blobId = root.TryGetProperty("blob", out var b)
            ? (b.TryGetProperty("Id", out var idUp) ? idUp.GetString() : b.GetProperty("id").GetString())
            : (root.TryGetProperty("Id", out var idRoot2) ? idRoot2.GetString() : root.GetProperty("id").GetString());

        var first = await _client.GetAsync($"/download/{blobId}");
        first.EnsureSuccessStatusCode();
        var etag = first.Headers.ETag?.Tag;
        Assert.False(string.IsNullOrEmpty(etag));

        var req = new HttpRequestMessage(HttpMethod.Get, $"/download/{blobId}");
        req.Headers.TryAddWithoutValidation("If-None-Match", etag);
        var second = await _client.SendAsync(req);
        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
    }

    [Fact]
    public async Task Chunked_Head_Probe_ShouldReturn204_ForUploadedChunk()
    {
        var chatId = "probe";
        var fileName = "big.bin";
        var totalSize = 6;
        var init = await _client.PostAsync($"/chunked/initiate?fileName={fileName}&totalSize={totalSize}&chatId={chatId}&chunkSize=3", null);
        init.EnsureSuccessStatusCode();
        var initJson = await init.Content.ReadAsStringAsync();
        var root = JsonDocument.Parse(initJson).RootElement;
        var uploadId = root.TryGetProperty("UploadId", out var upId) ? upId.GetString() : root.GetProperty("uploadId").GetString();

        using var mp1 = new MultipartFormDataContent();
        mp1.Add(new ByteArrayContent(new byte[]{1,2,3}), "chunk", "c1");
        var up1 = await _client.PostAsync($"/chunked/{uploadId}/chunk/0", mp1);
        up1.EnsureSuccessStatusCode();

        var head = new HttpRequestMessage(HttpMethod.Head, $"/chunked/{uploadId}/chunk/0");
        var headResp = await _client.SendAsync(head);
        Assert.Equal(HttpStatusCode.NoContent, headResp.StatusCode);
    }

    [Fact]
    public async Task Thumbnails_GetNonExistent_ShouldReturn404()
    {
        // Act
        var response = await _client.GetAsync("/thumbnails/non-existent-blob/Small");

        // Assert
        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
    }
}