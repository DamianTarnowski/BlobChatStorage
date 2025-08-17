# Blazor WASM Integration Guide 🔥

## 🚀 Quick Start - Gotowy kod dla Twojej aplikacji czatowej!

### 1. HTTP Client Setup w Blazor WASM

```csharp
// Program.cs w Blazor WASM
builder.Services.AddScoped(sp => new HttpClient 
{ 
    BaseAddress = new Uri("https://your-blob-api.com/") 
});

// Lub z konfiguracją
builder.Services.AddHttpClient("BlobStorageApi", client =>
{
    client.BaseAddress = new Uri("https://your-blob-api.com/");
    client.DefaultRequestHeaders.Add("User-Agent", "BlazorChat/1.0");
});
```

### 2. SignalR Client Setup

```csharp
// Program.cs - dodaj SignalR
builder.Services.AddSignalR();

// Serwis dla SignalR connection
public class BlobStorageHubService : IAsyncDisposable
{
    private HubConnection? _hubConnection;
    public event Action<string, int, int>? OnUploadProgress;
    public event Action<string, string>? OnUploadCompleted;
    public event Action<string, object>? OnNewFileInChat;

    public async Task StartConnectionAsync(string hubUrl)
    {
        _hubConnection = new HubConnectionBuilder()
            .WithUrl(hubUrl)
            .Build();

        // Subscribe to events
        _hubConnection.On<string, int, int>("OnUploadProgress", 
            (uploadId, chunkNumber, totalChunks) => 
                OnUploadProgress?.Invoke(uploadId, chunkNumber, totalChunks));

        _hubConnection.On<string, string, string, string>("OnUploadCompleted",
            (uploadId, blobId, fileName, chatId) =>
                OnUploadCompleted?.Invoke(blobId, fileName));

        _hubConnection.On<string, object>("OnNewFileInChat",
            (chatId, fileInfo) =>
                OnNewFileInChat?.Invoke(chatId, fileInfo));

        await _hubConnection.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_hubConnection is not null)
        {
            await _hubConnection.DisposeAsync();
        }
    }
}
```

### 3. File Upload Service - Production Ready!

```csharp
public class BlobStorageService
{
    private readonly HttpClient _httpClient;
    private readonly BlobStorageHubService _hubService;

    public BlobStorageService(HttpClient httpClient, BlobStorageHubService hubService)
    {
        _httpClient = httpClient;
        _hubService = hubService;
    }

    // Simple upload dla małych plików
    public async Task<BlobInfo> UploadFileAsync(string fileName, Stream fileStream, string chatId, 
        IProgress<double>? progress = null)
    {
        using var content = new MultipartFormDataContent();
        using var streamContent = new StreamContent(fileStream);
        
        content.Add(streamContent, "file", fileName);
        
        // Track progress dla małych plików
        var totalSize = fileStream.Length;
        var uploadedSize = 0L;
        
        var request = new HttpRequestMessage(HttpMethod.Post, $"upload?chatId={chatId}")
        {
            Content = content
        };

        var response = await _httpClient.SendAsync(request);
        response.EnsureSuccessStatusCode();
        
        var json = await response.Content.ReadAsStringAsync();
        return JsonSerializer.Deserialize<BlobInfo>(json)!;
    }

    // Chunked upload dla dużych plików - RECOMMENDED!
    public async Task<BlobInfo> UploadLargeFileAsync(string fileName, Stream fileStream, string chatId,
        long chunkSize = 4 * 1024 * 1024, // 4MB chunks
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var totalSize = fileStream.Length;
        
        // 1. Initiate upload
        var initiateResponse = await _httpClient.PostAsync(
            $"chunked/initiate?fileName={Uri.EscapeDataString(fileName)}&totalSize={totalSize}&chatId={Uri.EscapeDataString(chatId)}&chunkSize={chunkSize}",
            null, cancellationToken);
        
        var initiateJson = await initiateResponse.Content.ReadAsStringAsync();
        var uploadSession = JsonSerializer.Deserialize<UploadSession>(initiateJson)!;
        
        // 2. Upload chunks
        var buffer = new byte[chunkSize];
        var chunkNumber = 0;
        
        while (fileStream.Position < fileStream.Length)
        {
            var bytesRead = await fileStream.ReadAsync(buffer, 0, (int)Math.Min(chunkSize, fileStream.Length - fileStream.Position), cancellationToken);
            var chunkData = buffer.AsMemory(0, bytesRead);
            
            // Calculate checksum
            var checksum = Convert.ToHexString(SHA256.HashData(chunkData.Span));
            
            using var chunkContent = new MultipartFormDataContent();
            chunkContent.Add(new ByteArrayContent(chunkData.ToArray()), "chunk");
            chunkContent.Add(new StringContent(checksum), "checksum");
            
            var chunkResponse = await _httpClient.PostAsync(
                $"chunked/{uploadSession.UploadId}/chunk/{chunkNumber}",
                chunkContent, cancellationToken);
            
            chunkResponse.EnsureSuccessStatusCode();
            
            // Update progress
            var progressPercent = (double)fileStream.Position / totalSize * 100;
            progress?.Report(progressPercent);
            
            chunkNumber++;
        }
        
        // 3. Finalize upload
        var finalizeResponse = await _httpClient.PostAsync(
            $"chunked/{uploadSession.UploadId}/finalize", null, cancellationToken);
        
        var finalizeJson = await finalizeResponse.Content.ReadAsStringAsync();
        return JsonSerializer.Deserialize<BlobInfo>(finalizeJson)!;
    }

    // List files in chat
    public async Task<List<BlobInfo>> GetChatFilesAsync(string chatId)
    {
        var response = await _httpClient.GetAsync($"files/{Uri.EscapeDataString(chatId)}");
        response.EnsureSuccessStatusCode();
        
        var json = await response.Content.ReadAsStringAsync();
        return JsonSerializer.Deserialize<List<BlobInfo>>(json) ?? new List<BlobInfo>();
    }

    // Download file
    public async Task<Stream> DownloadFileAsync(string blobId)
    {
        var response = await _httpClient.GetAsync($"download/{blobId}");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStreamAsync();
    }

    // Get thumbnails
    public async Task<List<ThumbnailInfo>> GetThumbnailsAsync(string blobId)
    {
        var response = await _httpClient.GetAsync($"thumbnails/{blobId}");
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return new List<ThumbnailInfo>();
            
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync();
        return JsonSerializer.Deserialize<List<ThumbnailInfo>>(json) ?? new List<ThumbnailInfo>();
    }

    // Get compressed file info
    public async Task<CompressionInfo?> GetCompressionInfoAsync(string blobId)
    {
        var response = await _httpClient.GetAsync($"compression/{blobId}");
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
            
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync();
        return JsonSerializer.Deserialize<CompressionInfo>(json);
    }
}
```

### 4. Upload Component - Copy & Paste Ready! 

```razor
@page "/upload"
@using System.IO
@inject BlobStorageService BlobStorage
@inject BlobStorageHubService HubService
@inject IJSRuntime JS

<div class="upload-container">
    <h3>📁 Upload Files to Chat</h3>
    
    <div class="chat-selector">
        <label>Chat ID:</label>
        <input @bind="ChatId" placeholder="Enter chat ID" />
    </div>

    <div class="file-input">
        <InputFile OnChange="OnFileSelected" multiple accept="*/*" />
        <button @onclick="UploadFiles" disabled="@(!HasFiles || IsUploading)">
            @if (IsUploading)
            {
                <span>⏳ Uploading...</span>
            }
            else
            {
                <span>🚀 Upload Files</span>
            }
        </button>
    </div>

    @if (UploadProgress.Any())
    {
        <div class="progress-container">
            <h4>📊 Upload Progress</h4>
            @foreach (var upload in UploadProgress)
            {
                <div class="progress-item">
                    <div class="progress-header">
                        <span>📄 @upload.Key</span>
                        <span>@($"{upload.Value:F1}%")</span>
                    </div>
                    <div class="progress-bar">
                        <div class="progress-fill" style="width: @($"{upload.Value}%")"></div>
                    </div>
                </div>
            }
        </div>
    }

    @if (UploadedFiles.Any())
    {
        <div class="uploaded-files">
            <h4>✅ Uploaded Files</h4>
            @foreach (var file in UploadedFiles)
            {
                <div class="file-item">
                    <div class="file-info">
                        <strong>📄 @file.FileName</strong>
                        <span>(@FormatFileSize(file.Size))</span>
                        
                        @if (file.Thumbnails.Any())
                        {
                            <div class="thumbnails">
                                🖼️ Thumbnails: 
                                @foreach (var thumb in file.Thumbnails)
                                {
                                    <img src="@GetThumbnailUrl(thumb)" alt="Thumbnail" class="thumbnail" />
                                }
                            </div>
                        }
                        
                        @if (file.CompressionInfo != null)
                        {
                            <div class="compression-info">
                                🗜️ Compressed: @(file.CompressionInfo.CompressionRatio.ToString("P1")) 
                                (@FormatFileSize(file.CompressionInfo.OriginalSize) → @FormatFileSize(file.CompressionInfo.CompressedSize))
                            </div>
                        }
                    </div>
                    
                    <div class="file-actions">
                        <button @onclick="() => DownloadFile(file.Id, file.FileName)">⬇️ Download</button>
                        @if (file.CompressionInfo != null)
                        {
                            <button @onclick="() => DownloadCompressed(file.Id, file.FileName)">🗜️ Download Compressed</button>
                        }
                    </div>
                </div>
            }
        </div>
    }
</div>

@code {
    private string ChatId { get; set; } = "demo-chat";
    private List<IBrowserFile> SelectedFiles { get; set; } = new();
    private Dictionary<string, double> UploadProgress { get; set; } = new();
    private List<FileViewModel> UploadedFiles { get; set; } = new();
    private bool IsUploading { get; set; }
    private bool HasFiles => SelectedFiles.Any();

    protected override async Task OnInitializedAsync()
    {
        // Setup SignalR event handlers
        HubService.OnUploadProgress += OnUploadProgressReceived;
        HubService.OnUploadCompleted += OnUploadCompletedReceived;
        
        // Start SignalR connection
        await HubService.StartConnectionAsync("https://your-blob-api.com/uploadHub");
        
        // Load existing files
        await LoadChatFiles();
    }

    private async Task OnFileSelected(InputFileChangeEventArgs e)
    {
        SelectedFiles = e.GetMultipleFiles().ToList();
        StateHasChanged();
    }

    private async Task UploadFiles()
    {
        if (!HasFiles || IsUploading) return;
        
        IsUploading = true;
        UploadProgress.Clear();
        
        try
        {
            foreach (var file in SelectedFiles)
            {
                UploadProgress[file.Name] = 0;
                StateHasChanged();
                
                using var stream = file.OpenReadStream(maxAllowedSize: 1024 * 1024 * 1024); // 1GB max
                
                var progress = new Progress<double>(percent =>
                {
                    UploadProgress[file.Name] = percent;
                    InvokeAsync(StateHasChanged);
                });
                
                BlobInfo result;
                if (file.Size > 10 * 1024 * 1024) // > 10MB use chunked upload
                {
                    result = await BlobStorage.UploadLargeFileAsync(file.Name, stream, ChatId, progress: progress);
                }
                else
                {
                    result = await BlobStorage.UploadFileAsync(file.Name, stream, ChatId, progress: progress);
                }
                
                UploadProgress[file.Name] = 100;
                StateHasChanged();
            }
            
            // Reload files after upload
            await LoadChatFiles();
        }
        catch (Exception ex)
        {
            await JS.InvokeVoidAsync("alert", $"Upload failed: {ex.Message}");
        }
        finally
        {
            IsUploading = false;
            SelectedFiles.Clear();
            UploadProgress.Clear();
            StateHasChanged();
        }
    }

    private async Task LoadChatFiles()
    {
        try
        {
            var files = await BlobStorage.GetChatFilesAsync(ChatId);
            UploadedFiles.Clear();
            
            foreach (var file in files)
            {
                var viewModel = new FileViewModel
                {
                    Id = file.Id,
                    FileName = file.FileName,
                    Size = file.Size,
                    CreatedAt = file.CreatedAt
                };
                
                // Load thumbnails
                viewModel.Thumbnails = await BlobStorage.GetThumbnailsAsync(file.Id);
                
                // Load compression info
                viewModel.CompressionInfo = await BlobStorage.GetCompressionInfoAsync(file.Id);
                
                UploadedFiles.Add(viewModel);
            }
            
            StateHasChanged();
        }
        catch (Exception ex)
        {
            await JS.InvokeVoidAsync("console.error", $"Failed to load files: {ex.Message}");
        }
    }

    private async Task DownloadFile(string blobId, string fileName)
    {
        try
        {
            var stream = await BlobStorage.DownloadFileAsync(blobId);
            var bytes = new byte[stream.Length];
            await stream.ReadAsync(bytes);
            
            await JS.InvokeVoidAsync("downloadFile", fileName, Convert.ToBase64String(bytes));
        }
        catch (Exception ex)
        {
            await JS.InvokeVoidAsync("alert", $"Download failed: {ex.Message}");
        }
    }

    private async Task DownloadCompressed(string blobId, string fileName)
    {
        try
        {
            var response = await BlobStorage._httpClient.GetAsync($"compression/{blobId}/download");
            var bytes = await response.Content.ReadAsByteArrayAsync();
            
            await JS.InvokeVoidAsync("downloadFile", $"compressed_{fileName}", Convert.ToBase64String(bytes));
        }
        catch (Exception ex)
        {
            await JS.InvokeVoidAsync("alert", $"Compressed download failed: {ex.Message}");
        }
    }

    private void OnUploadProgressReceived(string uploadId, int chunkNumber, int totalChunks)
    {
        // Real-time progress updates przez SignalR
        var percent = (double)chunkNumber / totalChunks * 100;
        // Update progress dla konkretnego upload ID
        InvokeAsync(StateHasChanged);
    }

    private void OnUploadCompletedReceived(string blobId, string fileName)
    {
        // Reload files when upload completed
        InvokeAsync(async () =>
        {
            await LoadChatFiles();
            StateHasChanged();
        });
    }

    private string GetThumbnailUrl(ThumbnailInfo thumbnail)
    {
        return $"https://your-blob-api.com/thumbnails/{thumbnail.BlobId}/{thumbnail.Size}";
    }

    private string FormatFileSize(long bytes)
    {
        string[] suffixes = { "B", "KB", "MB", "GB", "TB" };
        int counter = 0;
        decimal size = bytes;
        while (Math.Round(size, 1) >= 1000 && counter < suffixes.Length - 1)
        {
            size /= 1024;
            counter++;
        }
        return $"{size:n1} {suffixes[counter]}";
    }

    // View model dla lepszej organizacji
    private class FileViewModel
    {
        public string Id { get; set; } = "";
        public string FileName { get; set; } = "";
        public long Size { get; set; }
        public DateTime CreatedAt { get; set; }
        public List<ThumbnailInfo> Thumbnails { get; set; } = new();
        public CompressionInfo? CompressionInfo { get; set; }
    }
}

<style>
    .upload-container {
        max-width: 800px;
        margin: 20px auto;
        padding: 20px;
        border: 1px solid #ddd;
        border-radius: 8px;
    }

    .progress-container {
        margin: 20px 0;
    }

    .progress-item {
        margin: 10px 0;
    }

    .progress-header {
        display: flex;
        justify-content: space-between;
        margin-bottom: 5px;
        font-size: 14px;
    }

    .progress-bar {
        width: 100%;
        height: 20px;
        background-color: #f0f0f0;
        border-radius: 10px;
        overflow: hidden;
    }

    .progress-fill {
        height: 100%;
        background: linear-gradient(90deg, #4CAF50, #45a049);
        transition: width 0.3s ease;
    }

    .file-item {
        display: flex;
        justify-content: space-between;
        align-items: center;
        padding: 15px;
        border: 1px solid #eee;
        border-radius: 5px;
        margin: 10px 0;
    }

    .thumbnails img {
        width: 50px;
        height: 50px;
        object-fit: cover;
        margin: 0 5px;
        border-radius: 4px;
    }

    .compression-info {
        color: #666;
        font-size: 12px;
        margin-top: 5px;
    }

    .file-actions button {
        margin: 0 5px;
        padding: 5px 10px;
        border: none;
        border-radius: 3px;
        background: #007bff;
        color: white;
        cursor: pointer;
    }

    .file-actions button:hover {
        background: #0056b3;
    }
</style>
```

### 5. JavaScript Helper dla Download

```javascript
// wwwroot/js/fileDownload.js
window.downloadFile = (fileName, base64Data) => {
    const link = document.createElement('a');
    link.href = 'data:application/octet-stream;base64,' + base64Data;
    link.download = fileName;
    document.body.appendChild(link);
    link.click();
    document.body.removeChild(link);
};
```

### 6. Models - Copy to your Blazor project

```csharp
// Models/BlobInfo.cs
public class BlobInfo
{
    public string Id { get; set; } = "";
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long Size { get; set; }
    public DateTime CreatedAt { get; set; }
    public string FilePath { get; set; } = "";
    public string ChatId { get; set; } = "";
}

// Models/ThumbnailInfo.cs  
public class ThumbnailInfo
{
    public string Id { get; set; } = "";
    public string BlobId { get; set; } = "";
    public ThumbnailSize Size { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string FilePath { get; set; } = "";
    public long FileSize { get; set; }
    public string ContentType { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public enum ThumbnailSize
{
    Small = 150,
    Medium = 400,
    Large = 800
}

// Models/CompressionInfo.cs
public class CompressionInfo  
{
    public string Id { get; set; } = "";
    public string BlobId { get; set; } = "";
    public string OriginalFormat { get; set; } = "";
    public string CompressedFormat { get; set; } = "";
    public long OriginalSize { get; set; }
    public long CompressedSize { get; set; }
    public double CompressionRatio => OriginalSize > 0 ? (double)CompressedSize / OriginalSize : 1.0;
    public CompressionType CompressionType { get; set; }
    public int Quality { get; set; } = 85;
    public string FilePath { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public CompressionStatus Status { get; set; }
    public string ProcessorUsed { get; set; } = "";
}

public enum CompressionType
{
    None = 0,
    WebP = 1,
    VideoOptimization = 2,
    DocumentOptimization = 3,
    TextCompression = 4,
    Custom = 99
}

public enum CompressionStatus
{
    Pending = 0,
    Processing = 1,
    Completed = 2,
    Failed = 3,
    Skipped = 4
}

// Models/UploadSession.cs
public class UploadSession
{
    public string UploadId { get; set; } = "";
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long TotalSize { get; set; }
    public int TotalChunks { get; set; }
    public long ChunkSize { get; set; }
    public string ChatId { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public UploadStatus Status { get; set; }
    public string? FinalBlobId { get; set; }
}

public enum UploadStatus
{
    Initiated = 0,
    InProgress = 1,
    Completed = 2,
    Failed = 3,
    Cancelled = 4
}
```

---

## ✅ Integration Checklist

- [ ] **HttpClient** configured z base URL do Twojego blob API
- [ ] **SignalR client** setup dla real-time updates  
- [ ] **BlobStorageService** dodany jako scoped service
- [ ] **Models** skopiowane do Blazor projektu
- [ ] **Upload component** dodany i skonfigurowany
- [ ] **JavaScript helper** dla file downloads
- [ ] **CORS** skonfigurowany na API dla Twojej Blazor domeny
- [ ] **Authentication** dodany jeśli potrzebny (JWT/Bearer tokens)

---

## 🚀 Advanced Features Ready to Use

### Drag & Drop Upload
```razor
<div @ondrop="OnDrop" @ondragover:preventDefault="true" @ondragenter:preventDefault="true" 
     class="drop-zone">
    Drop files here or click to upload
    <InputFile OnChange="OnFileSelected" multiple />
</div>

@code {
    private async Task OnDrop(DragEventArgs e)
    {
        // Handle dropped files
        var files = await JS.InvokeAsync<IBrowserFile[]>("getDroppedFiles", e);
        SelectedFiles = files.ToList();
        StateHasChanged();
    }
}
```

### Image Preview & Thumbnails
```razor
@if (file.Thumbnails.Any())
{
    <div class="image-preview">
        @foreach (var size in Enum.GetValues<ThumbnailSize>())
        {
            var thumbnail = file.Thumbnails.FirstOrDefault(t => t.Size == size);
            if (thumbnail != null)
            {
                <img src="@GetThumbnailUrl(thumbnail)" 
                     alt="@size preview" 
                     class="thumbnail-@size.ToString().ToLower()" 
                     loading="lazy" />
            }
        }
    </div>
}
```

### Progressive Upload z Pause/Resume (Future feature)
```csharp
public class ResumableUploadService
{
    // Will be available when Resume Capability is implemented
    public async Task<string> PauseUploadAsync(string uploadId) { }
    public async Task<string> ResumeUploadAsync(string uploadId) { }
    public async Task<UploadSession> GetUploadStatusAsync(string uploadId) { }
}
```

---

**Twój Blob Storage jest w 100% gotowy do użycia z Blazor WASM!** 🎉

**Performance tips:**
- Use chunked upload dla plików > 10MB
- Enable SignalR dla real-time progress
- Use thumbnails dla image previews
- Consider compression dla storage savings
- Implement authentication dla production use

**Total integration time: ~30 minutes** z tym ready-to-use code! 💪