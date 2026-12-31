
using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Kadr;
using Microsoft.AspNetCore.SignalR.Client;

namespace BlobChatStorage.ConsoleTest
{
    class Program
    {
        private static readonly HttpClient _httpClient = new HttpClient { BaseAddress = new Uri("http://localhost:5139") };

        static async Task Main(string[] args)
        {
            WriteBanner();
            Console.WriteLine("Wybierz scenariusze do uruchomienia. 0 = wszystkie, Q = wyjście\n");

            // Pre-login (domyślny user i admin) – ułatwia większość scenariuszy
            var userEmail = "user@demo.com";
            var userPass = "user123";
            var adminEmail = "admin@demo.com";
            var adminPass = "admin123";

            var userToken = await GetJwtToken(userEmail, userPass);
            if (string.IsNullOrEmpty(userToken))
            {
                Console.WriteLine("[ERR] Nie udało się zalogować użytkownika domyślnego.");
            }
            var adminToken = await GetJwtToken(adminEmail, adminPass);

            while (true)
            {
                PrintMenu();
                Console.Write("Twój wybór: ");
                var input = Console.ReadLine()?.Trim();
                if (string.IsNullOrEmpty(input)) continue;

                if (string.Equals(input, "q", StringComparison.OrdinalIgnoreCase))
                    break;

                if (input == "0" || input.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    await RunAllScenarios(userToken, adminToken);
                    continue;
                }

                foreach (var choice in input.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    switch (choice)
                    {
                        case "1":
                            await RunAuthScenario();
                            break;
                        case "2":
                            await RunBasicUploadScenario(userToken);
                            break;
                        case "3":
                            await RunChunkedUploadScenario(userToken);
                            break;
                        case "4":
                            await RunThumbnailScenario(userToken);
                            break;
                        case "5":
                            await RunCompressionEndToEnd(userToken);
                            break;
                        case "6":
                            if (!string.IsNullOrEmpty(adminToken))
                                await ListAllFilesAsAdmin(adminToken);
                            else
                                Console.WriteLine("[WARN] Brak ważnego admin token – pomińnięto.");
                            break;
                        case "7":
                            await RunPresignedUploadScenario(userToken);
                            break;
                        case "8":
                            await RunSignedDownloadScenario(userToken);
                            break;
                        case "9":
                            await RunChunkedResumeScenario(userToken);
                            break;
                        case "10":
                            await RunEtagScenario(userToken);
                            break;
                        // przeniesione niżej – unikamy duplikacji etykiet case
                        case "u":
                        case "U":
                            await RunModuleUploads(userToken);
                            break;
                        case "m":
                        case "M":
                            await RunModuleMultimedia(userToken);
                            break;
                        case "l":
                        case "L":
                            await RunModuleLinks(userToken);
                            break;
                        case "a":
                        case "A":
                            await RunModuleAdmin(userToken, adminToken);
                            break;
                        case "11":
                            await RunVideoScenario(userToken);
                            break;
                        case "12":
                            await RunStressScenario(userToken);
                            break;
                        case "13":
                            await RunSignedOnceScenario(userToken);
                            break;
                        case "14":
                            await RunPreviewScenario(userToken);
                            break;
                        case "15":
                            await RunVideoVariantsScenario(userToken);
                            break;
                        case "s":
                        case "S":
                            await RunSignalRScenario(userToken);
                            break;
                        case "c":
                        case "C":
                            await ConfigureAsync();
                            break;
                        case "x":
                        case "X":
                            Console.Clear();
                            WriteBanner();
                            break;
                        default:
                            Console.WriteLine($"[WARN] Nieznana opcja: {choice}");
                            break;
                    }
                }
            }

            Console.WriteLine("Zakończono.");
        }

        private static void PrintMenu()
        {
            Console.WriteLine();
            WriteSection("Podstawowe");
            Console.WriteLine("  0) Wszystkie scenariusze");
            Console.WriteLine("  1) Auth: login + validate + refresh");
            Console.WriteLine("  2) Upload prosty: upload + download + list (chat 'demo-chat')");
            Console.WriteLine("  3) Upload chunked: initiate → chunks → status → finalize");
            Console.WriteLine("  9) Chunked resume: upload połowy → /resume → dokończ → HEAD probe");
            Console.WriteLine("  U) Moduł: Uploady (2,3,9)");
            WriteSection("Multimedia");
            Console.WriteLine("  4) Miniaturki: upload obrazu → generate → pobierz Small");
            Console.WriteLine("  5) Kompresja: info → compress → info → download → stats → delete");
            Console.WriteLine("  11) Wideo: upload próbki → transkodowanie → pobierz wariant");
            Console.WriteLine("  M) Moduł: Multimedia (4,5,11)");
            WriteSection("Linki podpisane i cache");
            Console.WriteLine("  7) Presigned upload: POST /uploads/presign → PUT /uploads/presigned");
            Console.WriteLine("  8) Signed download: POST /files/{blob}/signed-url → GET /signed/{token}");
            Console.WriteLine("  10) ETag test: If-None-Match → 304 Not Modified");
            Console.WriteLine("  13) Signed once: jednorazowy podpisany link (drugi GET = used_token)");
            Console.WriteLine("  L) Moduł: Linki i cache (7,8,10)");
            WriteSection("Administracja i narzędzia");
            Console.WriteLine("  6) Admin: lista wszystkich plików");
            Console.WriteLine("  12) Stress: równoległe uploady (domyślnie 20)");
            Console.WriteLine("  A) Moduł: Admin + Stress (6,12)");
            Console.WriteLine("  14) Preview: test /preview/{blobId}");
            Console.WriteLine("  15) Video variants: lista wariantów wideo");
            Console.WriteLine("  S) SignalR: subskrypcja /uploadHub (podgląd zdarzeń)");
            Console.WriteLine("     [Dev] AV simulate: nazwij plik z sufiksem .infected lub zawierający 'eicar' aby wywołać kwarantannę (423)");
            Console.WriteLine("  C) Konfiguracja (BaseUrl, loginy)");
            Console.WriteLine("  X) Wyczyść ekran");
            Console.WriteLine("  Q) Wyjście");
        }

        private static async Task RunAllScenarios(string? userToken, string? adminToken)
        {
            Console.WriteLine("[ALL] Start kompletnego przebiegu\n");
            await RunAuthScenario();
            await RunBasicUploadScenario(userToken ?? await GetJwtToken("user@demo.com", "user123"));
            await RunChunkedUploadScenario(userToken ?? await GetJwtToken("user@demo.com", "user123"));
            await RunThumbnailScenario(userToken ?? await GetJwtToken("user@demo.com", "user123"));
            await RunCompressionEndToEnd(userToken ?? await GetJwtToken("user@demo.com", "user123"));
            if (!string.IsNullOrEmpty(adminToken))
                await ListAllFilesAsAdmin(adminToken);
            var ensured = userToken ?? await GetJwtToken("user@demo.com", "user123");
            await RunPresignedUploadScenario(ensured);
            await RunSignedDownloadScenario(ensured);
            await RunChunkedResumeScenario(ensured);
            await RunEtagScenario(ensured);
            Console.WriteLine("\n[ALL] Zakończono");
        }

        private static async Task RunAuthScenario()
        {
            Console.WriteLine("[AUTH] Login → Validate → Refresh");
            await ValidateAndRefreshToken();
        }

        private static async Task RunBasicUploadScenario(string? token)
        {
            Console.WriteLine("[UPLOAD] Upload → Download → List (chat: demo-chat)");
            if (string.IsNullOrEmpty(token))
            {
                Console.WriteLine("[UPLOAD] Brak tokenu użytkownika – próbuję zalogować...");
                token = await GetJwtToken("user@demo.com", "user123");
                if (string.IsNullOrEmpty(token))
                {
                    Console.WriteLine("[UPLOAD] Nie udało się uzyskać tokenu – przerwano.");
                    return;
                }
            }

            var blobId = await UploadFile(token, "test.txt", "This is a test file.");
            if (!string.IsNullOrEmpty(blobId))
            {
                await DownloadFile(token, blobId);
                await ListFiles(token, "demo-chat");
            }
        }

        private static async Task RunCompressionEndToEnd(string? token)
        {
            Console.WriteLine("[COMP] Kompresja end-to-end na świeżo wgranym pliku tekstowym");
            if (string.IsNullOrEmpty(token))
            {
                token = await GetJwtToken("user@demo.com", "user123");
                if (string.IsNullOrEmpty(token))
                {
                    Console.WriteLine("[COMP] Nie udało się uzyskać tokenu – przerwano.");
                    return;
                }
            }

            var blobId = await UploadFile(token, "compress_me.txt", new string('A', 2048));
            if (!string.IsNullOrEmpty(blobId))
            {
                await RunCompressionScenario(token, blobId);
            }
        }

        private static async Task RunVideoScenario(string? token)
        {
            Console.WriteLine("[VIDEO] Upload → polling kompresji → download wariantu");
            if (string.IsNullOrEmpty(token))
            {
                token = await GetJwtToken("user@demo.com", "user123");
                if (string.IsNullOrEmpty(token)) { Console.WriteLine("[VIDEO] Brak tokenu – przerwano."); return; }
            }
            _httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            var videoPath = FindFirstExisting(new[] { "sample-video.mp4", "sample.mp4", "video.mp4", "sample.webm" });
            if (videoPath == null)
            {
                Console.WriteLine("[VIDEO] Brak pliku próbki wideo (np. sample-video.mp4) – pomijam.");
                return;
            }

            using var mp = new MultipartFormDataContent();
            await using var fs = System.IO.File.OpenRead(videoPath);
            var sc = new StreamContent(fs);
            sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("video/mp4");
            mp.Add(sc, "file", System.IO.Path.GetFileName(videoPath));
            mp.Add(new StringContent("demo-chat"), "chatId");
            var up = await _httpClient.PostAsync("/upload?chatId=demo-chat", mp);
            if (!up.IsSuccessStatusCode) { Console.WriteLine($"[VIDEO] upload failed: {up.StatusCode}"); return; }
            var res = await up.Content.ReadFromJsonAsync<UploadResult>();
            var blobId = res?.Blob?.Id;
            if (string.IsNullOrEmpty(blobId)) { Console.WriteLine("[VIDEO] brak blobId"); return; }

            // Polluj info o kompresji (transcoding)
            var start = DateTime.UtcNow;
            while ((DateTime.UtcNow - start).TotalSeconds < 90)
            {
                var info = await _httpClient.GetAsync($"/compression/{blobId}");
                if (info.IsSuccessStatusCode)
                {
                    var body = await info.Content.ReadAsStringAsync();
                    if (!string.IsNullOrWhiteSpace(body) && body.IndexOf("Video", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        Console.WriteLine("[VIDEO] Wariant wideo dostępny – pobieram");
                        var dl = await _httpClient.GetAsync($"/compression/{blobId}/download");
                        Console.WriteLine($"[VIDEO] download: {dl.StatusCode}; bytes: {(dl.IsSuccessStatusCode ? (await dl.Content.ReadAsByteArrayAsync()).Length : 0)}");
                        return;
                    }
                }
                await Task.Delay(2000);
            }
            Console.WriteLine("[VIDEO] Timeout oczekiwania na transkodowanie.");
        }

        private static async Task RunPresignedUploadScenario(string? token)
        {
            Console.WriteLine("[PRESIGNED] Presign → PUT → verify");
            if (string.IsNullOrEmpty(token))
            {
                token = await GetJwtToken("user@demo.com", "user123");
                if (string.IsNullOrEmpty(token)) { Console.WriteLine("[PRESIGNED] Brak tokenu – przerwano."); return; }
            }
            _httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            var fileName = "presigned.txt";
            var chatId = "demo-chat";
            var presignResp = await _httpClient.PostAsJsonAsync("/uploads/presign", new { fileName, chatId, ttlSeconds = 300 });
            if (!presignResp.IsSuccessStatusCode) { Console.WriteLine($"[PRESIGNED] presign failed: {presignResp.StatusCode}"); return; }
            var presignJson = await presignResp.Content.ReadFromJsonAsync<dynamic>();
            var url = presignJson?.Url?.ToString() ?? presignJson?.UrlPath?.ToString();
            if (string.IsNullOrEmpty(url)) { Console.WriteLine("[PRESIGNED] brak url"); return; }

            var payload = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("Hello Presigned"));
            using var client = new HttpClient { BaseAddress = _httpClient.BaseAddress };
            var put = await client.PutAsync(url, payload);
            Console.WriteLine($"[PRESIGNED] PUT status: {put.StatusCode}");
        }

        private static async Task RunSignedDownloadScenario(string? token)
        {
            Console.WriteLine("[SIGNED] POST signed-url → GET /signed/{token}");
            if (string.IsNullOrEmpty(token))
            {
                token = await GetJwtToken("user@demo.com", "user123");
                if (string.IsNullOrEmpty(token)) { Console.WriteLine("[SIGNED] Brak tokenu – przerwano."); return; }
            }
            // najpierw wgraj plik
            var blobId = await UploadFile(token!, "signed.txt", "Signed Content");
            if (string.IsNullOrEmpty(blobId)) { Console.WriteLine("[SIGNED] upload failed"); return; }
            _httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            // wygeneruj krótko-żyjący URL (TTL=2s)
            var sig = await _httpClient.PostAsync($"/files/{blobId}/signed-url?ttlSeconds=2", null);
            if (!sig.IsSuccessStatusCode) { Console.WriteLine($"[SIGNED] create signed url failed: {sig.StatusCode}"); return; }
            var sigJson = await sig.Content.ReadFromJsonAsync<dynamic>();
            var url = sigJson?.Url?.ToString();
            if (string.IsNullOrEmpty(url)) { Console.WriteLine("[SIGNED] brak Url"); return; }
            using var client = new HttpClient { BaseAddress = _httpClient.BaseAddress };
            var dl = await client.GetAsync(url);
            Console.WriteLine($"[SIGNED] download status: {dl.StatusCode}");

            // poczekaj aż wygaśnie i sprawdź błąd "expired"
            await Task.Delay(3000);
            var dl2 = await client.GetAsync(url);
            Console.WriteLine($"[SIGNED] after expiry: {dl2.StatusCode}");
        }

        private static async Task RunSignedOnceScenario(string? token)
        {
            Console.WriteLine("[SIGNED-ONCE] POST signed-url?once=true → 2x GET /signed/{token}");
            if (string.IsNullOrEmpty(token))
            {
                token = await GetJwtToken("user@demo.com", "user123");
                if (string.IsNullOrEmpty(token)) { Console.WriteLine("[SIGNED-ONCE] Brak tokenu – przerwano."); return; }
            }
            var blobId = await UploadFile(token!, "once.txt", "Once content");
            if (string.IsNullOrEmpty(blobId)) { Console.WriteLine("[SIGNED-ONCE] upload failed"); return; }
            _httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            var sig = await _httpClient.PostAsync($"/files/{blobId}/signed-url?once=true", null);
            if (!sig.IsSuccessStatusCode) { Console.WriteLine($"[SIGNED-ONCE] create signed url failed: {sig.StatusCode}"); return; }
            var sigJson = await sig.Content.ReadFromJsonAsync<dynamic>();
            var url = sigJson?.Url?.ToString();
            if (string.IsNullOrEmpty(url)) { Console.WriteLine("[SIGNED-ONCE] brak Url"); return; }
            using var client = new HttpClient { BaseAddress = _httpClient.BaseAddress };
            var first = await client.GetAsync(url);
            Console.WriteLine($"[SIGNED-ONCE] first GET: {first.StatusCode}");
            var second = await client.GetAsync(url);
            var body2 = await second.Content.ReadAsStringAsync();
            Console.WriteLine($"[SIGNED-ONCE] second GET: {second.StatusCode}; body: {body2}");
        }

        private static async Task RunPreviewScenario(string? token)
        {
            Console.WriteLine("[PREVIEW] Upload → GET /preview/{blobId}");
            if (string.IsNullOrEmpty(token)) { token = await GetJwtToken("user@demo.com", "user123"); if (string.IsNullOrEmpty(token)) return; }
            var blobId = await UploadFile(token!, "preview.txt", "Preview content");
            if (string.IsNullOrEmpty(blobId)) return;
            _httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            var resp = await _httpClient.GetAsync($"/preview/{blobId}");
            Console.WriteLine($"[PREVIEW] status: {resp.StatusCode}");
        }

        private static async Task RunVideoVariantsScenario(string? token)
        {
            Console.WriteLine("[VIDEO-VARIANTS] Upload → poll /compression/{blobId}/video-variants");
            if (string.IsNullOrEmpty(token)) { token = await GetJwtToken("user@demo.com", "user123"); if (string.IsNullOrEmpty(token)) return; }
            _httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            var videoPath = FindFirstExisting(new[] { "sample-video.mp4", "sample.mp4", "video.mp4", "sample.webm" });
            if (videoPath == null)
            {
                Console.WriteLine("[VIDEO-VARIANTS] Brak pliku próbki wideo – pomijam.");
                return;
            }
            using var mp = new MultipartFormDataContent();
            await using var fs = System.IO.File.OpenRead(videoPath);
            var sc = new StreamContent(fs);
            sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("video/mp4");
            mp.Add(sc, "file", System.IO.Path.GetFileName(videoPath));
            mp.Add(new StringContent("demo-chat"), "chatId");
            var up = await _httpClient.PostAsync("/upload?chatId=demo-chat", mp);
            if (!up.IsSuccessStatusCode) { Console.WriteLine($"[VIDEO-VARIANTS] upload failed: {up.StatusCode}"); return; }
            var res = await up.Content.ReadFromJsonAsync<UploadResult>();
            var blobId = res?.Blob?.Id;
            if (string.IsNullOrEmpty(blobId)) { Console.WriteLine("[VIDEO-VARIANTS] brak blobId"); return; }

            var start = DateTime.UtcNow;
            while ((DateTime.UtcNow - start).TotalSeconds < 90)
            {
                var vr = await _httpClient.GetAsync($"/compression/{blobId}/video-variants");
                if (vr.IsSuccessStatusCode)
                {
                    var text = await vr.Content.ReadAsStringAsync();
                    if (!string.IsNullOrWhiteSpace(text) && text.Contains("VariantLabel", StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine($"[VIDEO-VARIANTS] {text}");
                        return;
                    }
                }
                await Task.Delay(2000);
            }
            Console.WriteLine("[VIDEO-VARIANTS] Timeout oczekiwania na warianty.");
        }

        private static async Task RunChunkedResumeScenario(string? token)
        {
            Console.WriteLine("[RESUME] Upload połowy → /resume → dokończ → HEAD probe");
            if (string.IsNullOrEmpty(token)) { token = await GetJwtToken("user@demo.com", "user123"); if (string.IsNullOrEmpty(token)) return; }
            _httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            var totalSize = 1_200_000;
            var data = new byte[totalSize];
            new Random(7).NextBytes(data);
            var fileName = "resume.bin";
            var chatId = "demo-chat";
            var chunkSize = 256 * 1024;
            var initResp = await _httpClient.PostAsync($"/chunked/initiate?fileName={Uri.EscapeDataString(fileName)}&totalSize={totalSize}&chatId={Uri.EscapeDataString(chatId)}&chunkSize={chunkSize}", new StringContent(""));
            if (!initResp.IsSuccessStatusCode) { Console.WriteLine("[RESUME] initiate failed"); return; }
            var init = await initResp.Content.ReadFromJsonAsync<ChunkInitResult>();
            if (init == null) return;

            // wyślij połowę
            for (int i = 0; i < init.TotalChunks / 2; i++)
            {
                int offset = i * init.ChunkSize;
                int length = Math.Min(init.ChunkSize, totalSize - offset);
                using var form = new MultipartFormDataContent();
                var bytes = new byte[length]; Buffer.BlockCopy(data, offset, bytes, 0, length);
                using var bc = new ByteArrayContent(bytes);
                bc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                form.Add(bc, "chunk", $"chunk_{i}.bin");
                var up = await _httpClient.PostAsync($"/chunked/{init.UploadId}/chunk/{i}", form);
                if (!up.IsSuccessStatusCode) { Console.WriteLine($"[RESUME] upload chunk {i} failed: {up.StatusCode}"); return; }
            }

            // resume info
            var resume = await _httpClient.GetAsync($"/chunked/{init.UploadId}/resume");
            Console.WriteLine($"[RESUME] resume status: {resume.StatusCode}");

            // next-missing
            var next = await _httpClient.GetAsync($"/chunked/{init.UploadId}/next-missing");
            Console.WriteLine($"[RESUME] next-missing: {next.StatusCode} → {await next.Content.ReadAsStringAsync()}");

            // probe HEAD istniejącego chunku 0
            var headReq = new HttpRequestMessage(HttpMethod.Head, $"/chunked/{init.UploadId}/chunk/0");
            var headResp = await _httpClient.SendAsync(headReq);
            Console.WriteLine($"[RESUME] HEAD chunk0: {headResp.StatusCode}");

            // doślij resztę
            for (int i = init.TotalChunks / 2; i < init.TotalChunks; i++)
            {
                int offset = i * init.ChunkSize;
                int length = Math.Min(init.ChunkSize, totalSize - offset);
                using var form = new MultipartFormDataContent();
                var bytes = new byte[length]; Buffer.BlockCopy(data, offset, bytes, 0, length);
                using var bc = new ByteArrayContent(bytes);
                bc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                form.Add(bc, "chunk", $"chunk_{i}.bin");
                var up = await _httpClient.PostAsync($"/chunked/{init.UploadId}/chunk/{i}", form);
                if (!up.IsSuccessStatusCode) { Console.WriteLine($"[RESUME] upload chunk {i} failed: {up.StatusCode}"); return; }
            }
            var fin = await _httpClient.PostAsync($"/chunked/{init.UploadId}/finalize", new StringContent(""));
            Console.WriteLine($"[RESUME] finalize: {fin.StatusCode}");
        }

        private static async Task RunEtagScenario(string? token)
        {
            Console.WriteLine("[ETAG] If-None-Match 304 test");
            if (string.IsNullOrEmpty(token)) { token = await GetJwtToken("user@demo.com", "user123"); if (string.IsNullOrEmpty(token)) return; }
            var blobId = await UploadFile(token!, "etag_console.txt", "etag");
            if (string.IsNullOrEmpty(blobId)) return;
            _httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            var first = await _httpClient.GetAsync($"/download/{blobId}");
            if (!first.IsSuccessStatusCode) { Console.WriteLine("[ETAG] first GET failed"); return; }
            var etag = first.Headers.ETag?.Tag;
            var req = new HttpRequestMessage(HttpMethod.Get, $"/download/{blobId}");
            if (!string.IsNullOrEmpty(etag)) req.Headers.TryAddWithoutValidation("If-None-Match", etag);
            var second = await _httpClient.SendAsync(req);
            Console.WriteLine($"[ETAG] second GET: {second.StatusCode}");
        }

        private static async Task RunSignalRScenario(string? token)
        {
            Console.WriteLine("[SIG] Połączenie z /uploadHub i subskrypcja zdarzeń");
            if (string.IsNullOrEmpty(token)) { token = await GetJwtToken("user@demo.com", "user123"); if (string.IsNullOrEmpty(token)) return; }
            var hub = new HubConnectionBuilder()
                .WithUrl(new Uri(_httpClient.BaseAddress!, "/uploadHub"), opts =>
                {
                    opts.AccessTokenProvider = () => Task.FromResult(token)!;
                })
                .WithAutomaticReconnect()
                .Build();

            hub.On<string, int, int, double>("OnChunkUploaded", (uploadId, chunk, total, pct) =>
            {
                Console.WriteLine($"[SIG] Chunk {chunk+1}/{total} ({pct}%) for {uploadId}");
            });
            hub.On<string>("OnUploadFinalizing", uploadId => Console.WriteLine($"[SIG] Finalizing {uploadId}"));
            hub.On<string, string, string>("OnUploadCompleted", (uploadId, blobId, fileName) => Console.WriteLine($"[SIG] Completed {uploadId} → {blobId} ({fileName})"));
            hub.On<string, object[]>("OnThumbnailsGenerated", (blobId, thumbs) => Console.WriteLine($"[SIG] Thumbs ready for {blobId}"));
            hub.On<string, object>("OnNewFileInChat", (chatId, fileInfo) => Console.WriteLine($"[SIG] New file in chat {chatId}"));

            await hub.StartAsync();
            Console.WriteLine("[SIG] Połączono. (Enter aby zakończyć nasłuch)");
            Console.ReadLine();
            await hub.DisposeAsync();
        }

        private static async Task ValidateAndRefreshToken()
        {
            // Weryfikacja tokenu
            var validateResp = await _httpClient.GetAsync("/auth/validate");
            Console.WriteLine($"Validate token status: {validateResp.StatusCode}");

            // Pobierz tokeny świeże (z loginu)
            var login = await _httpClient.PostAsJsonAsync("/auth/login", new LoginRequest { Email = "user@demo.com", Password = "user123" });
            var tokenData = await login.Content.ReadFromJsonAsync<TokenData>();
            if (tokenData?.RefreshToken != null)
            {
                var refreshResp = await _httpClient.PostAsJsonAsync("/auth/refresh", new RefreshRequest { RefreshToken = tokenData.RefreshToken });
                Console.WriteLine($"Refresh token status: {refreshResp.StatusCode}");
            }
        }

        private static async Task<string?> GetJwtToken(string email, string password)
        {
            var loginRequest = new LoginRequest { Email = email, Password = password };
            var response = await _httpClient.PostAsJsonAsync("/auth/login", loginRequest);

            if (response.IsSuccessStatusCode)
            {
                var tokenData = await response.Content.ReadFromJsonAsync<TokenData>();
                return tokenData?.AccessToken;
            }

            return null;
        }

        private static async Task<string> UploadFile(string token, string fileName, string fileContent)
        {
            _httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            using var content = new MultipartFormDataContent();
            var bytes = System.Text.Encoding.UTF8.GetBytes(fileContent);
            using var byteContent = new ByteArrayContent(bytes);
            byteContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/plain");
            content.Add(byteContent, "file", fileName);

            // Dla zgodności: przekaż chatId zarówno w query, jak i w form-data
            content.Add(new StringContent("demo-chat"), "chatId");
            var response = await _httpClient.PostAsync("/upload?chatId=demo-chat", content);

            if (response.IsSuccessStatusCode)
            {
                Console.WriteLine("File uploaded successfully.");
                var result = await response.Content.ReadFromJsonAsync<UploadResult>();
                return result?.Blob?.Id;
            }
            else
            {
                var error = await response.Content.ReadAsStringAsync();
                Console.WriteLine($"Failed to upload file. Status code: {response.StatusCode}. Body: {error}");
                return null;
            }
        }

        private static async Task ListFiles(string token, string chatId)
        {
            _httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            var response = await _httpClient.GetAsync($"/files/{chatId}");

            if (response.IsSuccessStatusCode)
            {
                var files = await response.Content.ReadFromJsonAsync<System.Collections.Generic.List<object>>();
                Console.WriteLine($"Files in chat '{chatId}':");
                foreach (var file in files)
                {
                    Console.WriteLine(file);
                }
            }
            else
            {
                Console.WriteLine($"Failed to list files. Status code: {response.StatusCode}");
            }
        }

        private static async Task DownloadFile(string token, string blobId)
        {
            _httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            // test Range: bytes=0-99
            var req = new HttpRequestMessage(HttpMethod.Get, $"/download/{blobId}");
            req.Headers.TryAddWithoutValidation("Range", "bytes=0-99");
            var response = await _httpClient.SendAsync(req);

            if (response.IsSuccessStatusCode)
            {
                var bytes = await response.Content.ReadAsByteArrayAsync();
                Console.WriteLine($"Downloaded bytes: {bytes.Length}; Status: {response.StatusCode}; Accept-Ranges: {string.Join(',', response.Content.Headers.GetValues("Accept-Ranges"))}");
            }
            else
            {
                Console.WriteLine($"Failed to download file. Status code: {response.StatusCode}");
            }
        }

        private static async Task RunCompressionScenario(string token, string blobId)
        {
            _httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            // Info przed kompresją
            var infoBefore = await _httpClient.GetAsync($"/compression/{blobId}");
            Console.WriteLine($"Compression info (before): {infoBefore.StatusCode}");

            // Wyzwól kompresję (WebP 90)
            var options = new CompressionOptions { Quality = 90, PreferredType = "WebP" };
            var compressResp = await _httpClient.PostAsJsonAsync($"/compression/{blobId}/compress", options);
            Console.WriteLine($"Compress status: {compressResp.StatusCode}");

            // Info po kompresji
            var infoAfter = await _httpClient.GetAsync($"/compression/{blobId}");
            Console.WriteLine($"Compression info (after): {infoAfter.StatusCode}");

            // Pobierz skompresowany plik
            var downloadCompressed = await _httpClient.GetAsync($"/compression/{blobId}/download");
            var compressedBytes = downloadCompressed.IsSuccessStatusCode ? (await downloadCompressed.Content.ReadAsByteArrayAsync()).Length : 0;
            Console.WriteLine($"Compressed download: {downloadCompressed.StatusCode}; bytes: {compressedBytes}");

            // Statystyki
            var statsResp = await _httpClient.GetAsync("/compression/stats");
            Console.WriteLine($"Compression stats: {statsResp.StatusCode}");

            // Cleanup
            var deleteResp = await _httpClient.DeleteAsync($"/compression/{blobId}");
            Console.WriteLine($"Compression delete: {deleteResp.StatusCode}");
        }

        private static async Task RunChunkedUploadScenario(string token)
        {
            _httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            // Dane testowe 2.5 MB
            var totalSize = 2_500_000;
            var data = new byte[totalSize];
            new Random(42).NextBytes(data);
            var fileName = "bigfile.bin";
            var chatId = "demo-chat";

            // 1) initiate
            var initResp = await _httpClient.PostAsync($"/chunked/initiate?fileName={Uri.EscapeDataString(fileName)}&totalSize={totalSize}&chatId={Uri.EscapeDataString(chatId)}&chunkSize={512*1024}", new StringContent(""));
            if (!initResp.IsSuccessStatusCode)
            {
                Console.WriteLine($"Chunked initiate failed: {initResp.StatusCode}");
                return;
            }
            var init = await initResp.Content.ReadFromJsonAsync<ChunkInitResult>();
            if (init == null)
            {
                Console.WriteLine("Chunked initiate returned null body");
                return;
            }

            // 2) upload chunks
            int chunkSize = init.ChunkSize;
            int totalChunks = init.TotalChunks;
            for (int chunkNumber = 0; chunkNumber < totalChunks; chunkNumber++)
            {
                int offset = chunkNumber * chunkSize;
                int length = Math.Min(chunkSize, totalSize - offset);
                using var form = new MultipartFormDataContent();
                var chunkBytes = new byte[length];
                Buffer.BlockCopy(data, offset, chunkBytes, 0, length);
                using var chunkContent = new ByteArrayContent(chunkBytes);
                chunkContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                form.Add(chunkContent, "chunk", $"chunk_{chunkNumber}.bin");

                var upResp = await _httpClient.PostAsync($"/chunked/{init.UploadId}/chunk/{chunkNumber}", form);
                if (!upResp.IsSuccessStatusCode)
                {
                    var body = await upResp.Content.ReadAsStringAsync();
                    Console.WriteLine($"Upload chunk {chunkNumber} failed: {upResp.StatusCode}. Body: {body}");
                    return;
                }
            }

            // 3) status
            var statusResp = await _httpClient.GetAsync($"/chunked/{init.UploadId}/status");
            Console.WriteLine($"Chunked status: {statusResp.StatusCode}");

            // 4) finalize
            var finResp = await _httpClient.PostAsync($"/chunked/{init.UploadId}/finalize", new StringContent(""));
            Console.WriteLine($"Finalize status: {finResp.StatusCode}");
        }

        private static async Task RunModuleUploads(string? token)
        {
            Console.WriteLine("[MODULE:UPLOADS]");
            var ensured = token ?? await GetJwtToken("user@demo.com", "user123");
            if (string.IsNullOrEmpty(ensured)) { Console.WriteLine("[MODULE:UPLOADS] Brak tokenu – przerwano."); return; }
            await RunBasicUploadScenario(ensured);
            await RunChunkedUploadScenario(ensured);
            await RunChunkedResumeScenario(ensured);
        }

        private static async Task RunModuleMultimedia(string? token)
        {
            Console.WriteLine("[MODULE:MULTIMEDIA]");
            var ensured = token ?? await GetJwtToken("user@demo.com", "user123");
            if (string.IsNullOrEmpty(ensured)) { Console.WriteLine("[MODULE:MULTIMEDIA] Brak tokenu – przerwano."); return; }
            await RunThumbnailScenario(ensured);
            await RunCompressionEndToEnd(ensured);
            await RunVideoScenario(ensured);
        }

        private static async Task RunModuleLinks(string? token)
        {
            Console.WriteLine("[MODULE:LINKS]");
            var ensured = token ?? await GetJwtToken("user@demo.com", "user123");
            if (string.IsNullOrEmpty(ensured)) { Console.WriteLine("[MODULE:LINKS] Brak tokenu – przerwano."); return; }
            await RunPresignedUploadScenario(ensured);
            await RunSignedDownloadScenario(ensured);
            await RunEtagScenario(ensured);
        }

        private static async Task RunModuleAdmin(string? userToken, string? adminToken)
        {
            Console.WriteLine("[MODULE:ADMIN]");
            var ensuredAdmin = adminToken ?? await GetJwtToken("admin@demo.com", "admin123");
            if (!string.IsNullOrEmpty(ensuredAdmin))
            {
                await ListAllFilesAsAdmin(ensuredAdmin);
            }
            else
            {
                Console.WriteLine("[MODULE:ADMIN] Brak admin token – pomijam listę.");
            }
            await RunStressScenario(userToken);
        }

        private static async Task RunThumbnailScenario(string token)
        {
            _httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            var imagePath = FindFileUpwards("test_image.jpg");
            if (imagePath == null || !System.IO.File.Exists(imagePath))
            {
                // Wygeneruj prosty obraz testowy (JPEG 400x300) bez zależności Drawing/Fonts
                imagePath = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), "test_image.jpg");
                var photo = (PhotoResult.Done)Photo.Process(CreateBmp(400, 300), new PhotoRequest { Output = PhotoOutput.Jpeg });
                await System.IO.File.WriteAllBytesAsync(imagePath, photo.Bytes);
            }

            using var content = new MultipartFormDataContent();
            await using var fs = System.IO.File.OpenRead(imagePath);
            var streamContent = new StreamContent(fs);
            streamContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
            content.Add(streamContent, "file", System.IO.Path.GetFileName(imagePath));
            content.Add(new StringContent("demo-chat"), "chatId");

            var uploadResp = await _httpClient.PostAsync("/upload?chatId=demo-chat", content);
            if (!uploadResp.IsSuccessStatusCode)
            {
                Console.WriteLine($"Image upload failed: {uploadResp.StatusCode}");
                return;
            }

            var result = await uploadResp.Content.ReadFromJsonAsync<UploadResult>();
            var blobId = result?.Blob?.Id;
            if (string.IsNullOrEmpty(blobId))
            {
                Console.WriteLine("No blob id returned for image");
                return;
            }

            // Lista miniaturek
            var thumbsResp = await _httpClient.GetAsync($"/thumbnails/{blobId}");
            Console.WriteLine($"Thumbnails list status: {thumbsResp.StatusCode}");

            // Spróbuj wymusić generację miniaturek
            var genResp = await _httpClient.PostAsync($"/thumbnails/{blobId}/generate", new StringContent(""));
            Console.WriteLine($"Generate thumbnails status: {genResp.StatusCode}");

            // Pobierz miniaturkę Small
            var smallThumbResp = await _httpClient.GetAsync($"/thumbnails/{blobId}/Small");
            Console.WriteLine($"Small thumbnail status: {smallThumbResp.StatusCode}; bytes: {(smallThumbResp.IsSuccessStatusCode ? (await smallThumbResp.Content.ReadAsByteArrayAsync()).Length : 0)}");
        }

        /// <summary>Jasnoniebieska bitmapa 24-bitowa z czerwonym kwadratem 100x100 od (50,50). Szerokość musi być podzielna przez 4.</summary>
        private static byte[] CreateBmp(int width, int height)
        {
            var bmp = new byte[54 + width * height * 3];
            "BM"u8.CopyTo(bmp);
            BitConverter.TryWriteBytes(bmp.AsSpan(2), bmp.Length);
            bmp[10] = 54; // początek pikseli
            bmp[14] = 40; // długość nagłówka
            BitConverter.TryWriteBytes(bmp.AsSpan(18), width);
            BitConverter.TryWriteBytes(bmp.AsSpan(22), -height); // minus: wiersze od góry
            bmp[26] = 1;
            bmp[28] = 24; // bity na piksel
            for (int i = 0; i < width * height; i++)
            {
                var red = i % width is >= 50 and < 150 && i / width is >= 50 and < 150;
                ReadOnlySpan<byte> bgr = red ? [0, 0, 255] : [230, 216, 173];
                bgr.CopyTo(bmp.AsSpan(54 + i * 3));
            }
            return bmp;
        }

        private static string? FindFileUpwards(string fileName)
        {
            var dir = AppContext.BaseDirectory;
            for (int i = 0; i < 8; i++)
            {
                var candidate = System.IO.Path.Combine(dir, fileName);
                if (System.IO.File.Exists(candidate)) return candidate;
                var parent = System.IO.Directory.GetParent(dir)?.FullName;
                if (string.IsNullOrEmpty(parent)) break;
                dir = parent;
            }
            return null;
        }

        private static string? FindFirstExisting(string[] candidates)
        {
            foreach (var c in candidates)
            {
                var p = FindFileUpwards(c);
                if (p != null) return p;
            }
            return null;
        }

        private static async Task ListAllFilesAsAdmin(string adminToken)
        {
            _httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", adminToken);
            var resp = await _httpClient.GetAsync("/files");
            Console.WriteLine($"Admin list all files: {resp.StatusCode}");
        }

        private static async Task RunStressScenario(string? token)
        {
            Console.Write("[STRESS] Ile równoległych uploadów? (domyślnie 20): ");
            var s = Console.ReadLine();
            if (!int.TryParse(s, out var n) || n <= 0) n = 20;

            if (string.IsNullOrEmpty(token))
            {
                token = await GetJwtToken("user@demo.com", "user123");
                if (string.IsNullOrEmpty(token)) { Console.WriteLine("[STRESS] Brak tokenu – przerwano."); return; }
            }

            Console.WriteLine($"[STRESS] Start {n} uploadów...");
            var tasks = new System.Collections.Generic.List<Task>();
            for (int i = 0; i < n; i++)
            {
                var localI = i;
                tasks.Add(Task.Run(async () =>
                {
                    var id = await UploadFile(token!, $"stress_{localI}.txt", new string('S', 1024));
                    if (!string.IsNullOrEmpty(id))
                    {
                        // minimalna walidacja – HEAD/GET
                        await DownloadFile(token!, id);
                    }
                }));
            }
            await Task.WhenAll(tasks);
            Console.WriteLine("[STRESS] Zakończono");
        }

        private static async Task ConfigureAsync()
        {
            Console.WriteLine("[CONFIG] Aktualny BaseAddress: " + _httpClient.BaseAddress);
            Console.Write("[CONFIG] Nowy BaseAddress (Enter aby pominąć): ");
            var addr = Console.ReadLine();
            if (!string.IsNullOrWhiteSpace(addr))
            {
                try { _httpClient.BaseAddress = new Uri(addr); Console.WriteLine("[CONFIG] Zmiana zapisana."); }
                catch { Console.WriteLine("[CONFIG] Nieprawidłowy URL – pominięto."); }
            }
        }

        private static void WriteBanner()
        {
            var old = Console.ForegroundColor;
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine("============================================");
            Console.WriteLine("      Blob Chat Storage – Console Test");
            Console.WriteLine("============================================");
            Console.ForegroundColor = old;
        }

        private static void WriteSection(string title)
        {
            var old = Console.ForegroundColor;
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine(title);
            Console.ForegroundColor = old;
        }

    public class LoginRequest
    {
        public required string Email { get; set; }
        public required string Password { get; set; }
    }

    public class TokenData
    {
        [JsonPropertyName("accessToken")]
        public required string AccessToken { get; set; }
        [JsonPropertyName("refreshToken")]
        public string? RefreshToken { get; set; }
        [JsonPropertyName("expiresAt")]
        public DateTime? ExpiresAt { get; set; }
        [JsonPropertyName("tokenType")]
        public string? TokenType { get; set; }
    }

    public class UploadResult
    {
        public required BlobInfo Blob { get; set; }
    }

    public class BlobInfo
    {
        public required string Id { get; set; }
    }

    public class RefreshRequest
    {
        public string RefreshToken { get; set; } = string.Empty;
    }

    public class ChunkInitResult
    {
        public string UploadId { get; set; } = string.Empty;
        public int TotalChunks { get; set; }
        public int ChunkSize { get; set; }
    }

    public class CompressionOptions
    {
        public int Quality { get; set; }
        public string PreferredType { get; set; } = "WebP";
    }
    }
}
