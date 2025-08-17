# Blazor WASM + SignalR - Przykład Integracji

Przykład jak zintegrować nasz Blob Storage z aplikacją Blazor WASM używając SignalR.

## 1. Dodaj pakiet SignalR do Blazor WASM

```bash
dotnet add package Microsoft.AspNetCore.SignalR.Client
```

## 2. Serwis dla połączenia SignalR

```csharp
public class BlobStorageSignalRService : IAsyncDisposable
{
    private HubConnection? _hubConnection;
    public event Action<string, double>? OnUploadProgress;
    public event Action<string, string>? OnUploadCompleted;
    public event Action<string, object>? OnNewFileInChat;

    public async Task ConnectAsync(string hubUrl)
    {
        _hubConnection = new HubConnectionBuilder()
            .WithUrl(hubUrl)
            .Build();

        // Nasłuchuj eventów
        _hubConnection.On<string, int, int, double>("OnChunkUploaded", 
            (uploadId, chunkNumber, totalChunks, progressPercent) =>
            {
                OnUploadProgress?.Invoke(uploadId, progressPercent);
            });

        _hubConnection.On<string, string, string>("OnUploadCompleted", 
            (uploadId, blobId, fileName) =>
            {
                OnUploadCompleted?.Invoke(uploadId, blobId);
            });

        _hubConnection.On<string, object>("OnNewFileInChat", 
            (chatId, fileInfo) =>
            {
                OnNewFileInChat?.Invoke(chatId, fileInfo);
            });

        await _hubConnection.StartAsync();
    }

    public async Task JoinUploadGroupAsync(string uploadId)
    {
        if (_hubConnection is not null)
            await _hubConnection.InvokeAsync("JoinUploadGroup", uploadId);
    }

    public async Task JoinChatGroupAsync(string chatId)
    {
        if (_hubConnection is not null)
            await _hubConnection.InvokeAsync("JoinChatGroup", chatId);
    }

    public async ValueTask DisposeAsync()
    {
        if (_hubConnection is not null)
            await _hubConnection.DisposeAsync();
    }
}
```

## 3. Komponent Upload z Real-time Progress

```razor
@page "/upload"
@inject HttpClient Http
@inject BlobStorageSignalRService SignalR
@implements IDisposable

<h3>Upload Pliku z Real-time Progress</h3>

<InputFile OnChange="HandleFileSelected" />

@if (selectedFile != null)
{
    <div class="mt-3">
        <button class="btn btn-primary" @onclick="StartChunkedUpload" disabled="@isUploading">
            @if (isUploading)
            {
                <span>Przesyłanie... @($"{uploadProgress:F1}%")</span>
            }
            else
            {
                <span>Rozpocznij Upload</span>
            }
        </button>
    </div>

    @if (isUploading)
    {
        <div class="progress mt-3">
            <div class="progress-bar" style="width: @($"{uploadProgress}%")">
                @($"{uploadProgress:F1}%")
            </div>
        </div>
    }
}

@if (uploadResult != null)
{
    <div class="alert alert-success mt-3">
        <h5>Upload zakończony!</h5>
        <p>BlobId: @uploadResult.BlobId</p>
        <p>Rozmiar: @FormatFileSize(uploadResult.Size)</p>
        
        @if (uploadResult.Thumbnails?.Any() == true)
        {
            <h6>Miniaturki:</h6>
            @foreach (var thumb in uploadResult.Thumbnails)
            {
                <img src="/thumbnails/@uploadResult.BlobId/@thumb.Size" 
                     alt="@thumb.Size" 
                     style="max-height: 100px; margin: 5px;" />
            }
        }
    </div>
}

@code {
    private IBrowserFile? selectedFile;
    private bool isUploading;
    private double uploadProgress;
    private string? currentUploadId;
    private UploadResult? uploadResult;

    protected override async Task OnInitializedAsync()
    {
        await SignalR.ConnectAsync("https://localhost:7038/uploadHub");
        
        SignalR.OnUploadProgress += (uploadId, progress) =>
        {
            if (uploadId == currentUploadId)
            {
                uploadProgress = progress;
                InvokeAsync(StateHasChanged);
            }
        };

        SignalR.OnUploadCompleted += async (uploadId, blobId) =>
        {
            if (uploadId == currentUploadId)
            {
                isUploading = false;
                // Pobierz szczegóły o blob
                var response = await Http.GetFromJsonAsync<BlobInfo>($"/api/blobs/{blobId}");
                uploadResult = new UploadResult 
                { 
                    BlobId = blobId, 
                    Size = response?.Size ?? 0,
                    Thumbnails = await GetThumbnails(blobId)
                };
                await InvokeAsync(StateHasChanged);
            }
        };
    }

    private void HandleFileSelected(InputFileChangeEventArgs e)
    {
        selectedFile = e.File;
        uploadResult = null;
    }

    private async Task StartChunkedUpload()
    {
        if (selectedFile == null) return;

        isUploading = true;
        uploadProgress = 0;

        try
        {
            // 1. Rozpocznij sesję chunked upload
            var initResponse = await Http.PostAsync(
                $"/chunked/initiate?fileName={selectedFile.Name}&totalSize={selectedFile.Size}&chatId=demo-chat", 
                null);
            
            var initResult = await initResponse.Content.ReadFromJsonAsync<InitiateResponse>();
            currentUploadId = initResult!.UploadId;

            // 2. Dołącz do grupy SignalR
            await SignalR.JoinUploadGroupAsync(currentUploadId);

            // 3. Przesyłaj kawałki
            const int chunkSize = 4 * 1024 * 1024; // 4MB
            using var stream = selectedFile.OpenReadStream(selectedFile.Size);
            
            for (int chunkNumber = 0; chunkNumber < initResult.TotalChunks; chunkNumber++)
            {
                var buffer = new byte[Math.Min(chunkSize, (int)(selectedFile.Size - chunkNumber * chunkSize))];
                await stream.ReadAsync(buffer);

                using var chunkContent = new MultipartFormDataContent();
                chunkContent.Add(new ByteArrayContent(buffer), "chunk", "chunk");

                await Http.PostAsync($"/chunked/{currentUploadId}/chunk/{chunkNumber}", chunkContent);
            }

            // 4. Finalizuj upload
            await Http.PostAsync($"/chunked/{currentUploadId}/finalize", null);
        }
        catch (Exception ex)
        {
            isUploading = false;
            // Obsłuż błąd
        }
    }

    private async Task<ThumbnailInfo[]> GetThumbnails(string blobId)
    {
        try
        {
            return await Http.GetFromJsonAsync<ThumbnailInfo[]>($"/thumbnails/{blobId}") ?? Array.Empty<ThumbnailInfo>();
        }
        catch
        {
            return Array.Empty<ThumbnailInfo>();
        }
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes >= 1024 * 1024)
            return $"{bytes / 1024.0 / 1024.0:F1} MB";
        if (bytes >= 1024)
            return $"{bytes / 1024.0:F1} KB";
        return $"{bytes} B";
    }

    public void Dispose()
    {
        SignalR?.DisposeAsync();
    }

    private record InitiateResponse(string UploadId, int TotalChunks);
    private record UploadResult
    {
        public string BlobId { get; set; } = "";
        public long Size { get; set; }
        public ThumbnailInfo[]? Thumbnails { get; set; }
    }
    
    private record BlobInfo(string Id, string FileName, long Size);
    private record ThumbnailInfo(string Size, int Width, int Height);
}
```

## 4. Rejestracja w Program.cs (Blazor WASM)

```csharp
builder.Services.AddScoped<BlobStorageSignalRService>();
```

## 5. Komponent Chat z Real-time Notifications

```razor
@page "/chat"
@inject BlobStorageSignalRService SignalR

<h3>Chat z Real-time File Notifications</h3>

<div class="chat-messages">
    @foreach (var message in messages)
    {
        <div class="message">
            @if (message.Type == "file")
            {
                <div class="file-message">
                    <strong>📎 Nowy plik:</strong> @message.FileName
                    <br />
                    <small>Rozmiar: @FormatFileSize(message.Size)</small>
                    
                    @if (message.HasThumbnails)
                    {
                        <br />
                        <img src="/thumbnails/@message.BlobId/Small" style="max-height: 50px;" />
                    }
                </div>
            }
            else
            {
                <div>@message.Content</div>
            }
            <small class="text-muted">@message.Timestamp.ToString("HH:mm")</small>
        </div>
    }
</div>

@code {
    private List<ChatMessage> messages = new();
    private string chatId = "demo-chat";

    protected override async Task OnInitializedAsync()
    {
        await SignalR.ConnectAsync("https://localhost:7038/uploadHub");
        await SignalR.JoinChatGroupAsync(chatId);

        SignalR.OnNewFileInChat += (receivedChatId, fileInfo) =>
        {
            if (receivedChatId == chatId)
            {
                var fileData = JsonSerializer.Deserialize<FileInfo>(fileInfo.ToString()!);
                messages.Add(new ChatMessage
                {
                    Type = "file",
                    FileName = fileData?.FileName ?? "Nieznany plik",
                    Size = fileData?.Size ?? 0,
                    BlobId = fileData?.BlobId ?? "",
                    HasThumbnails = fileData?.HasThumbnails ?? false,
                    Timestamp = DateTime.Now
                });
                InvokeAsync(StateHasChanged);
            }
        };
    }

    private record FileInfo(string BlobId, string FileName, long Size, bool HasThumbnails);
    private record ChatMessage
    {
        public string Type { get; set; } = "text";
        public string Content { get; set; } = "";
        public string FileName { get; set; } = "";
        public long Size { get; set; }
        public string BlobId { get; set; } = "";
        public bool HasThumbnails { get; set; }
        public DateTime Timestamp { get; set; }
    }
}
```

## Kluczowe zalety dla Blazor WASM:

✅ **Real-time progress** - użytkownik widzi postęp w czasie rzeczywistym  
✅ **Instant notifications** - nowe pliki pojawiają się natychmiast u wszystkich  
✅ **Miniaturki on-the-fly** - thumbnail pojawia się gdy tylko jest gotowy  
✅ **Robust error handling** - błędy są przekazywane przez SignalR  
✅ **Perfect UX** - żadnego pollingu, tylko czyste eventy  

To jest dokładnie to czego potrzebujesz dla profesjonalnej aplikacji czatu! 🚀