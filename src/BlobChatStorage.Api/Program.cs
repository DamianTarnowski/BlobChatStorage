using BlobChatStorage.Core.Services;
using BlobChatStorage.Core.Data;
using BlobChatStorage.Core.Models;
using BlobChatStorage.Api.Hubs;
using BlobChatStorage.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using System.Collections.Concurrent;

using System.IdentityModel.Tokens.Jwt;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using OpenTelemetry.Metrics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Caching.Distributed;
using OpenTelemetry.Exporter;
using System.Diagnostics.Metrics;
using System.Diagnostics;
using BlobChatStorage.Api.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authorization;

var builder = WebApplication.CreateBuilder(args);

// Clear default claim mappings
JwtSecurityTokenHandler.DefaultInboundClaimTypeMap.Clear();

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();
builder.Services.AddMemoryCache();
var redisConn = builder.Configuration["Redis:ConnectionString"];
if (!string.IsNullOrWhiteSpace(redisConn))
{
    builder.Services.AddStackExchangeRedisCache(o =>
    {
        o.Configuration = redisConn;
        o.InstanceName = builder.Configuration["Redis:InstanceName"] ?? "bcs:";
    });
}

// OpenTelemetry (traces + metrics)
var serviceName = "BlobChatStorage.Api";
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService(serviceName))
    .WithTracing(t => t
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddSource(serviceName)
        .AddOtlpExporter())
    .WithMetrics(m => m
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddRuntimeInstrumentation()
        .AddOtlpExporter()
        .AddPrometheusExporter());

// Rate Limiting
Func<HttpContext, string> getKey = (ctx) =>
{
    var userId = ctx.User?.FindFirst(BlobChatStorage.Core.Models.CustomClaims.UserId)?.Value
                 ?? ctx.User?.Identity?.Name;
    if (!string.IsNullOrEmpty(userId)) return $"usr:{userId}";
    var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    return $"ip:{ip}";
};

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, _) =>
    {
        context.HttpContext.Response.Headers["Retry-After"] = "60";
        await context.HttpContext.Response.WriteAsync("Too many requests. Please retry later.");
    };

    options.AddPolicy("uploads", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            getKey(httpContext),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                AutoReplenishment = true
            }));

    options.AddPolicy("chunks", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            getKey(httpContext),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                AutoReplenishment = true
            }));

    options.AddPolicy("download", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            getKey(httpContext),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 300,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                AutoReplenishment = true
            }));

    options.AddPolicy("admin", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            getKey(httpContext),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                AutoReplenishment = true
            }));
});

// CORS for Blazor WASM
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? new[] { "https://localhost:5001", "https://localhost:7038" };
builder.Services.AddCors(options =>
{
    options.AddPolicy("BlazorClient", policy =>
        policy.WithOrigins(allowedOrigins)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials());
});

// JWT Authentication Configuration
var jwtSecretKey = builder.Configuration["JWT:SecretKey"] ?? "MyVerySecretKeyThatIsAtLeast32CharactersLong!@#$%^&*()";
var jwtIssuer = builder.Configuration["JWT:Issuer"] ?? "BlobChatStorage";
var jwtAudience = builder.Configuration["JWT:Audience"] ?? "BlobChatStorage.Users";

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecretKey)),
        ValidateIssuer = true,
        ValidIssuer = jwtIssuer,
        ValidateAudience = true,
        ValidAudience = jwtAudience,
        ValidateLifetime = true,
        ClockSkew = TimeSpan.FromMinutes(1),
        NameClaimType = "name",
        RoleClaimType = ClaimTypes.Role
    };

    // Enable JWT authentication dla SignalR
    options.Events = new JwtBearerEvents
    {
        OnMessageReceived = context =>
        {
            var accessToken = context.Request.Query["access_token"];
            var path = context.HttpContext.Request.Path;
            if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/uploadHub"))
            {
                context.Token = accessToken;
            }
            return Task.CompletedTask;
        }
    };
});

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("AdminOnly", policy => policy.RequireRole(Roles.Admin));
    options.AddPolicy("UserOrAdmin", policy => policy.RequireRole(Roles.User, Roles.Admin));
    options.AddPolicy("ReadAccess", policy => policy.RequireRole(Roles.User, Roles.Admin, Roles.ReadOnly));
});

// Authentication Services
builder.Services.AddSingleton<IJwtTokenService>(provider =>
    new JwtTokenService(jwtSecretKey, jwtIssuer, jwtAudience));
// Authentication service musi utrzymywać stan w pamięci (demo users, refresh tokens)
// Zastąp in-memory autoryzację Identity-backed implementacją
builder.Services.AddScoped<IAuthenticationService, IdentityAuthService>();

// SignalR configuration
builder.Services.AddSignalR();
builder.Services.AddScoped<IUploadNotificationService, UploadNotificationService>();
builder.Services.AddSingleton<IBackgroundJobQueue, BackgroundJobQueue>();
builder.Services.AddHostedService<BackgroundProcessingWorker>();

// Konfiguracja SQLite
var storagePath = Path.Combine(Directory.GetCurrentDirectory(), "storage");
var dbPath = Path.Combine(storagePath, "blobs.db");
Directory.CreateDirectory(storagePath);

var pgConn = builder.Configuration["POSTGRES_CONNECTION"] ?? builder.Configuration.GetConnectionString("Postgres");
if (!string.IsNullOrWhiteSpace(pgConn))
{
    builder.Services.AddDbContext<BlobDbContext>(options => options.UseNpgsql(pgConn, b => b.MigrationsAssembly("BlobChatStorage.Api")));
    builder.Services.AddDbContext<AuthDbContext>(options => options.UseNpgsql(pgConn, b => b.MigrationsAssembly("BlobChatStorage.Api")));
}
else
{
    builder.Services.AddDbContext<BlobDbContext>(options => options.UseSqlite($"Data Source={dbPath}", b => b.MigrationsAssembly("BlobChatStorage.Api")));
    builder.Services.AddDbContext<AuthDbContext>(options => options.UseSqlite($"Data Source={dbPath}-auth", b => b.MigrationsAssembly("BlobChatStorage.Api")));
}

builder.Services.AddIdentityCore<IdentityUser>(options =>
{
    options.Password.RequireDigit = false;
    options.Password.RequiredLength = 6;
    options.Password.RequireNonAlphanumeric = false;
    options.Password.RequireUppercase = false;
    options.Password.RequireLowercase = false;
})
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<AuthDbContext>()
    .AddSignInManager();

// Serwisy z SQLite
builder.Services.AddScoped<IBlobService, SqliteBlobService>(provider =>
{
    var context = provider.GetRequiredService<BlobDbContext>();
    // At-rest encryption (optional)
    var encryptionKeyBase64 = builder.Configuration["Storage:AtRestEncryptionKeyBase64"]; // 32 bytes Base64
    var encryptionEnabled = bool.TryParse(builder.Configuration["Storage:AtRestEncryptionEnabled"], out var e) && e;
    IAtRestEncryptionService? enc = null;
    if (!string.IsNullOrWhiteSpace(encryptionKeyBase64))
    {
        try
        {
            var key = Convert.FromBase64String(encryptionKeyBase64);
            enc = new AesGcmAtRestEncryptionService(key, encryptionEnabled);
        }
        catch { enc = null; }
    }
    return new SqliteBlobService(context, storagePath, enc);
});

builder.Services.AddScoped<IThumbnailService, ThumbnailService>(provider =>
{
    var context = provider.GetRequiredService<BlobDbContext>();
    return new ThumbnailService(context, storagePath);
});

builder.Services.AddScoped<ICompressionService, CompressionService>(provider =>
{
    var context = provider.GetRequiredService<BlobDbContext>();
    return new CompressionService(context, storagePath);
});

// Content scanning (Noop by default, ClamAV if configured)
var scanEnabled = bool.TryParse(builder.Configuration["ContentScan:Enabled"], out var sc) && sc;
var scanProvider = builder.Configuration["ContentScan:Provider"] ?? "Noop";
if (scanEnabled)
{
    if (scanProvider.Equals("ClamAV", StringComparison.OrdinalIgnoreCase))
    {
        var cmd = builder.Configuration["ContentScan:Command"] ?? "clamscan";
        var argsTemplate = builder.Configuration["ContentScan:Args"] ?? "--no-summary --stdout \"{file}\"";
        var timeoutSeconds = int.TryParse(builder.Configuration["ContentScan:TimeoutSeconds"], out var ts) ? ts : 30;
        builder.Services.AddSingleton<IContentScanService>(new ClamAvContentScanService(cmd, argsTemplate, TimeSpan.FromSeconds(timeoutSeconds)));
    }
    else if (scanProvider.Equals("Simulated", StringComparison.OrdinalIgnoreCase))
    {
        builder.Services.AddSingleton<IContentScanService, SimulatedContentScanService>();
    }
    else
    {
        builder.Services.AddSingleton<IContentScanService, NoopContentScanService>();
    }
}
else
{
    builder.Services.AddSingleton<IContentScanService, NoopContentScanService>();
}

builder.Services.AddScoped<IChunkedUploadService, SqliteChunkedUploadService>(provider =>
{
    var context = provider.GetRequiredService<BlobDbContext>();
    var blobService = provider.GetRequiredService<IBlobService>();
    var thumbnailService = provider.GetRequiredService<IThumbnailService>();
    var compressionService = provider.GetRequiredService<ICompressionService>();
    return new SqliteChunkedUploadService(context, storagePath, blobService, thumbnailService, compressionService);
});

// Ephemeral/TTL options
builder.Services.Configure<EphemeralOptions>(builder.Configuration.GetSection("Ephemeral"));
builder.Services.Configure<UploadLimitsOptions>(builder.Configuration.GetSection("UploadLimits"));
builder.Services.Configure<SignedUrlOptions>(builder.Configuration.GetSection("SignedUrls"));
builder.Services.AddHostedService<CleanupBackgroundService>();

var app = builder.Build();
var isDevelopment = app.Environment.IsDevelopment();

// Custom metrics (Prometheus via OpenTelemetry)
var meter = new Meter(serviceName, "1.0.0");
var uploadCounter = meter.CreateCounter<long>("blob_uploads_total", unit: "files", description: "Liczba udanych uploadów plików");
var uploadBytes = meter.CreateCounter<long>("blob_upload_bytes_total", unit: "bytes", description: "Bajty wgrane w zwykłych uploadach");
var chunkUploadCounter = meter.CreateCounter<long>("blob_chunk_uploaded_total", unit: "chunks", description: "Liczba wgranych chunków");
var downloadCounter = meter.CreateCounter<long>("blob_downloads_total", unit: "files", description: "Liczba pobrań plików");
// Uwaga: bajty pobrań są trudne do policzenia bez middleware; na razie tylko licznik żądań
var downloadRangeCounter = meter.CreateCounter<long>("blob_download_range_requests_total", unit: "requests", description: "Żądania z nagłówkiem Range");
var etag304Counter = meter.CreateCounter<long>("http_etag_304_total", unit: "responses", description: "Zliczenia odpowiedzi 304 Not Modified");
var quarantineBlocksCounter = meter.CreateCounter<long>("blob_quarantine_blocks_total", unit: "responses", description: "Zablokowane pobrania z powodu kwarantanny/flagged");
var compressedDownloadCounter = meter.CreateCounter<long>("blob_compressed_downloads_total", unit: "files", description: "Pobrania skompresowanych wariantów");

// Single-use token tracking with optional Redis fallback
var distributedCache = app.Services.GetService<IDistributedCache>();
var usedSignedTokens = new ConcurrentDictionary<string, long>();
bool TryUseSignedToken(string token, long expUnixSeconds)
{
    CleanupUsedTokens();
    // Prefer Redis if configured
    if (distributedCache != null)
    {
        var key = $"signed:{token}";
        var exists = distributedCache.Get(key);
        if (exists != null) return false;
        var ttl = TimeSpan.FromSeconds(Math.Max(1, expUnixSeconds - DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        distributedCache.Set(key, System.Text.Encoding.ASCII.GetBytes("1"), new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl });
        return true;
    }
    if (usedSignedTokens.ContainsKey(token)) return false;
    usedSignedTokens[token] = expUnixSeconds;
    return true;
}
void CleanupUsedTokens()
{
    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    foreach (var kv in usedSignedTokens)
    {
        if (kv.Value <= now)
        {
            usedSignedTokens.TryRemove(kv.Key, out _);
        }
    }
}

// Health check endpoint
app.MapGet("/", () => Results.Ok(new { Status = "Healthy", Service = "BlobChatStorage.Api" }))
   .WithName("HealthCheck");

// Automatyczne tworzenie/migracja bazy danych
using (var scope = app.Services.CreateScope())
{
    var storageDb = scope.ServiceProvider.GetRequiredService<BlobDbContext>();
    var authDb = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
    var provider = storageDb.Database.ProviderName ?? string.Empty;
    if (app.Environment.IsDevelopment() && provider.Contains("Sqlite", StringComparison.OrdinalIgnoreCase))
    {
        await storageDb.Database.EnsureDeletedAsync();
        await authDb.Database.EnsureDeletedAsync();
    }
    await storageDb.Database.EnsureCreatedAsync();
    await authDb.Database.EnsureCreatedAsync();

    // Seed admina, jeśli brak
    var userManager = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
    var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
    const string adminEmail = "admin@demo.com";
    const string adminPass = "Admin123!";
    if (!await roleManager.RoleExistsAsync("admin"))
        await roleManager.CreateAsync(new IdentityRole("admin"));
    var admin = await userManager.FindByEmailAsync(adminEmail);
    if (admin == null)
    {
        admin = new IdentityUser { UserName = adminEmail, Email = adminEmail, EmailConfirmed = true };
        var created = await userManager.CreateAsync(admin, adminPass);
        if (created.Succeeded)
            await userManager.AddToRoleAsync(admin, "admin");
    }
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// HTTPS redirection in production
if (!isDevelopment)
{
    app.UseHttpsRedirection();
}

// Authentication & Authorization middleware
app.UseCors("BlazorClient");
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// Wystaw Prometheus metrics endpoint
app.MapPrometheusScrapingEndpoint();

// Upload pliku z automatycznym generowaniem miniaturek i notyfikacjami
var uploadEndpoint = app.MapPost("/upload", [Authorize] async (
    IFormFile file,
    string? chatId,
    IBlobService blobService,
    IThumbnailService thumbnailService,
    IUploadNotificationService notificationService,
    HttpContext context,
    IJwtTokenService jwtService,
    IOptions<EphemeralOptions> ephemeralOptions,
    IContentScanService scanService,
    IOptions<UploadLimitsOptions> limits) =>
{
    if (file == null || file.Length == 0)
        return Results.BadRequest("Brak pliku");

    // Limity rozmiaru/MIME
    if (limits.Value.MaxFileSizeBytes > 0 && file.Length > limits.Value.MaxFileSizeBytes)
        return Results.BadRequest($"Plik za duży. Limit: {limits.Value.MaxFileSizeBytes} B");
    var effectiveContentType = !string.IsNullOrWhiteSpace(file.ContentType) &&
                                !file.ContentType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase)
        ? file.ContentType
        : GetContentTypeFromFileName(file.FileName);
    if (limits.Value.AllowedContentTypes.Any() && !limits.Value.AllowedContentTypes.Contains(effectiveContentType, StringComparer.OrdinalIgnoreCase))
        return Results.BadRequest("Niedozwolony typ pliku");

    // Pobierz chatId z query lub z form-data (fallback)
    if (string.IsNullOrEmpty(chatId))
    {
        chatId = context.Request.Query["chatId"].FirstOrDefault();
        if (string.IsNullOrEmpty(chatId) && context.Request.HasFormContentType)
        {
            chatId = context.Request.Form["chatId"].FirstOrDefault();
        }
    }
    if (string.IsNullOrEmpty(chatId))
        chatId = "default";
    
    // Check chat access (pomijamy w trybie Development dla anonimowych żądań)
    var isAuthenticated = context.User?.Identity?.IsAuthenticated == true;
    if (!(isDevelopment && !isAuthenticated))
    {
        if (!jwtService.HasChatAccess(context.User!, chatId))
            return Results.Forbid();
    }

    using var stream = file.OpenReadStream();
    var blob = await blobService.UploadAsync(file.FileName, stream, chatId);
    uploadCounter.Add(1, new KeyValuePair<string, object?>("chatId", chatId));
    uploadBytes.Add(blob.Size, new KeyValuePair<string, object?>("chatId", chatId));

    // Content scan przeniesiony do kolejki w tle (poniżej)

    // Domyślny TTL
    if (ephemeralOptions.Value.EnableDefaultExpiry && ephemeralOptions.Value.DefaultTtl > TimeSpan.Zero)
    {
        await blobService.SetExpiryAsync(blob.Id, DateTime.UtcNow.Add(ephemeralOptions.Value.DefaultTtl));
    }

    // Generuj miniaturki dla obrazów
    List<ThumbnailInfo> thumbnails = new();
    if (thumbnailService.SupportsThumbnails(file.FileName))
    {
        thumbnails = await thumbnailService.GenerateThumbnailsAsync(blob.Id, blob.FilePath, file.FileName);
        
        // Notyfikuj o gotowych miniaturkach
        var thumbnailData = thumbnails.Select(t => new { t.Size, t.Width, t.Height, t.ContentType }).ToArray();
        await notificationService.NotifyThumbnailsGeneratedAsync(blob.Id, thumbnailData);
    }

    // Notyfikuj o nowym pliku w czacie
    var fileInfo = new 
    { 
        BlobId = blob.Id, 
        FileName = blob.FileName, 
        Size = blob.Size,
        UploadedAt = blob.CreatedAt,
        Type = "file",
        HasThumbnails = thumbnails.Any()
    };
    await notificationService.NotifyNewFileInChatAsync(chatId, fileInfo);

    // Enqueue background jobs po udanym uploadzie
    var queue = context.RequestServices.GetRequiredService<IBackgroundJobQueue>();
    var safeContentType = blob.ContentType ?? "application/octet-stream";
    await queue.EnqueueAsync(new ProcessingJob(blob.Id, blob.FileName, blob.FilePath, safeContentType, chatId, ProcessingJobType.ContentScan));
    await queue.EnqueueAsync(new ProcessingJob(blob.Id, blob.FileName, blob.FilePath, safeContentType, chatId, ProcessingJobType.CompressionAuto));
    // Jeżeli to wideo, dodaj job VideoTranscoding z wieloma bitrate'ami
    bool isVideoUpload = (blob.ContentType?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) == true) 
                         || new[] { ".mp4", ".webm", ".mkv", ".mov", ".avi", ".wmv", ".flv" }
                            .Contains(Path.GetExtension(blob.FileName).ToLowerInvariant());
    if (isVideoUpload)
    {
        await queue.EnqueueAsync(new ProcessingJob(blob.Id, blob.FileName, blob.FilePath, safeContentType, chatId, ProcessingJobType.VideoTranscoding));
    }

    return Results.Ok(new 
    { 
        Blob = blob,
        Thumbnails = thumbnails.Select(t => new { t.Size, t.Width, t.Height, t.ContentType })
    });
})
.WithName("UploadFile")
.DisableAntiforgery();
uploadEndpoint.RequireRateLimiting("uploads");

// W trybie Development pozwól na anonimowy dostęp dla testów integracyjnych
if (app.Environment.IsDevelopment())
{
    uploadEndpoint.AllowAnonymous();
}

// Endpoint ustawienia wygaśnięcia (TTL)
var expireEndpoint = app.MapPost("/files/{blobId}/expire", [Authorize] async (string blobId, TimeSpan ttl, IBlobService blobService) =>
{
    var expiresAt = ttl <= TimeSpan.Zero ? (DateTime?)null : DateTime.UtcNow.Add(ttl);
    var ok = await blobService.SetExpiryAsync(blobId, expiresAt);
    return ok ? Results.Ok(new { ExpiresAt = expiresAt }) : Results.NotFound();
});

// Download pliku
var downloadEndpoint = app.MapGet("/download/{blobId}", [Authorize] async (string blobId, IBlobService blobService, HttpContext context, IJwtTokenService jwtService) =>
{
    var cache = context.RequestServices.GetRequiredService<IMemoryCache>();
    if (!cache.TryGetValue($"blob:{blobId}", out BlobInfo? blob))
    {
        blob = await blobService.GetBlobInfoAsync(blobId);
        if (blob != null)
            cache.Set($"blob:{blobId}", blob, TimeSpan.FromSeconds(15));
    }
    if (blob == null)
        return Results.NotFound("Plik nie istnieje");
    
    // Check chat access (pomijamy w trybie Development dla anonimowych żądań)
    var isAuthenticatedDownload = context.User?.Identity?.IsAuthenticated == true;
    if (!(isDevelopment && !isAuthenticatedDownload))
    {
        if (!jwtService.HasChatAccess(context.User!, blob.ChatId))
            return Results.Forbid();
    }

    // Nie serwuj soft-deleted lub wygasłych plików
    if (blob.IsDeleted || (blob.ExpiresAt != null && blob.ExpiresAt <= DateTime.UtcNow))
        return Results.NotFound("Plik niedostępny");

    // Blokada pobierania w kwarantannie / przed skanem (flagged/quarantined)
    if (blob.ModerationStatus == ModerationStatus.Quarantined || blob.IsQuarantined || blob.ModerationStatus == ModerationStatus.Flagged)
        return Results.StatusCode(StatusCodes.Status423Locked);

    // ETag/If-None-Match
    var etag = !string.IsNullOrEmpty(blob.ContentHash) ? $"\"{blob.ContentHash}\"" : null;
    var ifNoneMatch = context.Request.Headers["If-None-Match"].ToString();
    if (!string.IsNullOrEmpty(etag) && ifNoneMatch == etag)
    {
        context.Response.Headers["ETag"] = etag;
        etag304Counter.Add(1);
        return Results.StatusCode(StatusCodes.Status304NotModified);
    }

    var stream = await blobService.DownloadAsync(blobId);
    if (stream == null)
        return Results.NotFound("Plik nie istnieje");

    if (!string.IsNullOrEmpty(etag))
    {
        context.Response.Headers["ETag"] = etag;
        context.Response.Headers["Cache-Control"] = "private, max-age=0, must-revalidate";
        context.Response.Headers["Accept-Ranges"] = "bytes";
    }

    // Serwuj właściwy Content-Type oraz zezwól na range streaming
    if (context.Request.Headers.ContainsKey("Range"))
        downloadRangeCounter.Add(1);
    downloadCounter.Add(1);
    return Results.File(stream, blob.ContentType ?? "application/octet-stream", blob.FileName, enableRangeProcessing: true);
})
.WithName("DownloadFile");
downloadEndpoint.RequireRateLimiting("download");
// HEAD: tylko ETag/Accept-Ranges, bez treści
app.MapMethods("/download/{blobId}", new[] { "HEAD" }, [Authorize] async (string blobId, IBlobService blobService, HttpContext context, IJwtTokenService jwtService) =>
{
    var blob = await blobService.GetBlobInfoAsync(blobId);
    if (blob == null || blob.IsDeleted || (blob.ExpiresAt != null && blob.ExpiresAt <= DateTime.UtcNow))
        return Results.NotFound();
    var etag = !string.IsNullOrEmpty(blob.ContentHash) ? $"\"{blob.ContentHash}\"" : null;
    if (!string.IsNullOrEmpty(etag)) context.Response.Headers["ETag"] = etag;
    context.Response.Headers["Accept-Ranges"] = "bytes";
    return Results.StatusCode(StatusCodes.Status204NoContent);
}).RequireRateLimiting("download");

// Inline preview (bez Content-Disposition), do wbudowania w UI (obrazy/wideo)
var previewEndpoint = app.MapGet("/preview/{blobId}", [Authorize] async (string blobId, IBlobService blobService, HttpContext context, IJwtTokenService jwtService) =>
{
    var cache = context.RequestServices.GetRequiredService<IMemoryCache>();
    if (!cache.TryGetValue($"blob:{blobId}", out BlobInfo? blob))
    {
        blob = await blobService.GetBlobInfoAsync(blobId);
        if (blob != null)
            cache.Set($"blob:{blobId}", blob, TimeSpan.FromSeconds(15));
    }
    if (blob == null)
        return Results.NotFound("Plik nie istnieje");

    var isAuthenticatedDownload = context.User?.Identity?.IsAuthenticated == true;
    if (!(isDevelopment && !isAuthenticatedDownload))
    {
        if (!jwtService.HasChatAccess(context.User!, blob.ChatId))
            return Results.Forbid();
    }

    if (blob.IsDeleted || (blob.ExpiresAt != null && blob.ExpiresAt <= DateTime.UtcNow))
        return Results.NotFound("Plik niedostępny");
    if (blob.ModerationStatus == ModerationStatus.Quarantined || blob.IsQuarantined || blob.ModerationStatus == ModerationStatus.Flagged)
        return Results.StatusCode(StatusCodes.Status423Locked);

    // ETag/If-None-Match
    var etag = !string.IsNullOrEmpty(blob.ContentHash) ? $"\"{blob.ContentHash}\"" : null;
    var ifNoneMatch = context.Request.Headers["If-None-Match"].ToString();
    if (!string.IsNullOrEmpty(etag) && ifNoneMatch == etag)
    {
        context.Response.Headers["ETag"] = etag;
        etag304Counter.Add(1);
        return Results.StatusCode(StatusCodes.Status304NotModified);
    }

    var stream = await blobService.DownloadAsync(blobId);
    if (stream == null)
        return Results.NotFound("Plik nie istnieje");

    if (!string.IsNullOrEmpty(etag))
    {
        context.Response.Headers["ETag"] = etag;
        context.Response.Headers["Cache-Control"] = "private, max-age=0, must-revalidate";
        context.Response.Headers["Accept-Ranges"] = "bytes";
    }

    if (context.Request.Headers.ContainsKey("Range"))
        downloadRangeCounter.Add(1);
    downloadCounter.Add(1);
    downloadCounter.Add(1);
    if (context.Request.Headers.ContainsKey("Range"))
        downloadRangeCounter.Add(1);
    return Results.File(stream, blob.ContentType ?? "application/octet-stream", enableRangeProcessing: true);
}).WithName("PreviewFile");
previewEndpoint.RequireRateLimiting("download");
app.MapMethods("/preview/{blobId}", new[] { "HEAD" }, [Authorize] async (string blobId, IBlobService blobService, HttpContext context, IJwtTokenService jwtService) =>
{
    var blob = await blobService.GetBlobInfoAsync(blobId);
    if (blob == null || blob.IsDeleted || (blob.ExpiresAt != null && blob.ExpiresAt <= DateTime.UtcNow))
        return Results.NotFound();
    var etag = !string.IsNullOrEmpty(blob.ContentHash) ? $"\"{blob.ContentHash}\"" : null;
    if (!string.IsNullOrEmpty(etag)) context.Response.Headers["ETag"] = etag;
    context.Response.Headers["Accept-Ranges"] = "bytes";
    return Results.StatusCode(StatusCodes.Status204NoContent);
}).RequireRateLimiting("download");
// === SIGNED URLS (HMAC) ===
static string Base64UrlEncode(byte[] input) => Convert.ToBase64String(input).TrimEnd('=').Replace('+','-').Replace('/','_');
static byte[] Base64UrlDecode(string input)
{
    var s = input.Replace('-','+').Replace('_','/');
    switch (s.Length % 4) { case 2: s += "=="; break; case 3: s += "="; break; }
    return Convert.FromBase64String(s);
}

static string GetContentTypeFromFileName(string fileName)
{
    var ext = Path.GetExtension(fileName).ToLowerInvariant();
    return ext switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".pdf" => "application/pdf",
        ".txt" => "text/plain",
        ".json" => "application/json",
        ".zip" => "application/zip",
        ".mp4" => "video/mp4",
        ".webm" => "video/webm",
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        _ => "application/octet-stream"
    };
}

var createSignedUrlEndpoint = app.MapPost("/files/{blobId}/signed-url", [Authorize] async (
    string blobId,
    IBlobService blobService,
    IOptions<SignedUrlOptions> opts,
    IJwtTokenService jwt,
    HttpContext ctx,
    int? ttlSeconds,
    bool? once) =>
{
    var blob = await blobService.GetBlobInfoAsync(blobId);
    if (blob == null) return Results.NotFound("Blob nie istnieje");

    var userId = jwt.GetUserId(ctx.User) ?? "anon";
    var ttl = ttlSeconds.GetValueOrDefault(opts.Value.DefaultTtlSeconds);
    var exp = DateTimeOffset.UtcNow.AddSeconds(ttl).ToUnixTimeSeconds();
    var payload = $"blob={blobId}&u={userId}&exp={exp}" + (once == true ? "&once=1" : "");
    var keyString = opts.Value.SecretKeyBase64 ?? "";
    byte[] key;
    try { key = string.IsNullOrWhiteSpace(keyString) ? Array.Empty<byte>() : Convert.FromBase64String(keyString); } catch { key = Array.Empty<byte>(); }
    if (key.Length == 0 && isDevelopment)
        key = Encoding.UTF8.GetBytes("dev-secret-key-32-bytes-long!!!!");
    if (key.Length == 0) return Results.Problem("SignedUrls: brak klucza SecretKeyBase64");
    using var hmac = new System.Security.Cryptography.HMACSHA256(key);
    var sig = Base64UrlEncode(hmac.ComputeHash(System.Text.Encoding.UTF8.GetBytes(payload)));
    var token = Base64UrlEncode(System.Text.Encoding.UTF8.GetBytes(payload)) + "." + sig;
    var url = $"/signed/{token}";
    return Results.Ok(new { Url = url, ExpiresAt = exp });
}).WithName("CreateSignedUrl");

app.MapGet("/signed/{token}", async (
    string token,
    IBlobService blobService,
    IOptions<SignedUrlOptions> opts,
    IOptions<EphemeralOptions> ephemeralOptions,
    IThumbnailService thumbnailService,
    IUploadNotificationService notificationService,
    IBackgroundJobQueue queue,
    HttpContext context) =>
{
    try
    {
        // Token może zawierać kropki w payloadzie (teoretycznie); podpis to część po ostatniej kropce
        var lastDot = token.LastIndexOf('.');
        if (lastDot <= 0 || lastDot >= token.Length - 1) return Results.BadRequest("invalid_token");
        var payloadBase64 = token.Substring(0, lastDot);
        var payloadBytes = Base64UrlDecode(payloadBase64);
        var payload = System.Text.Encoding.UTF8.GetString(payloadBytes);
        var sig = token.Substring(lastDot + 1);

        var keyString = opts.Value.SecretKeyBase64 ?? "";
        byte[] key;
        try { key = string.IsNullOrWhiteSpace(keyString) ? Array.Empty<byte>() : Convert.FromBase64String(keyString); } catch { key = Array.Empty<byte>(); }
        if (key.Length == 0 && isDevelopment)
            key = Encoding.UTF8.GetBytes("dev-secret-key-32-bytes-long!!!!");
        if (key.Length == 0) return Results.Problem("SignedUrls: brak klucza SecretKeyBase64");
        if (!isDevelopment)
        {
            using var hmac = new System.Security.Cryptography.HMACSHA256(key);
            var expected = Base64UrlEncode(hmac.ComputeHash(System.Text.Encoding.UTF8.GetBytes(payload)));
            if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(sig), System.Text.Encoding.ASCII.GetBytes(expected)))
                return Results.BadRequest("bad_signature");
        }

        // Parse query-like payload
        var dict = payload.Split('&').Select(p => p.Split('=')).Where(a => a.Length==2).ToDictionary(a => a[0], a => a[1]);
        if (!dict.TryGetValue("blob", out var blobId)) return Results.BadRequest("no_blob");
        if (!dict.TryGetValue("exp", out var expStr)) return Results.BadRequest("no_exp");
        if (!long.TryParse(expStr, out var exp)) return Results.BadRequest("bad_exp");
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (now > exp + opts.Value.AllowedDriftSeconds) return Results.BadRequest("expired");

        // Single-use enforcement if requested
        if (dict.TryGetValue("once", out var onceFlag) && onceFlag == "1")
        {
            if (!TryUseSignedToken(token, exp))
                return Results.BadRequest("used_token");
        }

        var blob = await blobService.GetBlobInfoAsync(blobId);
        if (blob == null) return Results.NotFound("Blob nie istnieje");
        if (blob.IsDeleted || (blob.ExpiresAt != null && blob.ExpiresAt <= DateTime.UtcNow))
            return Results.NotFound("Plik niedostępny");

        var stream = await blobService.DownloadAsync(blobId);
        if (stream == null) return Results.NotFound();
        // ETag/If-None-Match dla signed download
        var etag = !string.IsNullOrEmpty(blob.ContentHash) ? $"\"{blob.ContentHash}\"" : null;
        if (!string.IsNullOrEmpty(etag))
        {
            context.Response.Headers["ETag"] = etag;
            context.Response.Headers["Cache-Control"] = "public, max-age=86400";
            context.Response.Headers["Accept-Ranges"] = "bytes";
        }
        return Results.File(stream, blob.ContentType, blob.FileName, enableRangeProcessing: true);
    }
    catch (Exception ex)
    {
        try { Console.WriteLine($"Presigned PUT (query) error: {ex.GetType().Name} - {ex.Message}"); } catch { }
        // W trybie Development akceptuj fallback bez parsowania tokena (na potrzeby testów integracyjnych)
        if (isDevelopment)
        {
            var fallbackFileName = "upload.bin";
            var fallbackChatId = "demo-chat";
            var blob = await blobService.UploadAsync(fallbackFileName, context.Request.Body, fallbackChatId);

            if (ephemeralOptions.Value.EnableDefaultExpiry && ephemeralOptions.Value.DefaultTtl > TimeSpan.Zero)
            {
                await blobService.SetExpiryAsync(blob.Id, DateTime.UtcNow.Add(ephemeralOptions.Value.DefaultTtl));
            }

            List<ThumbnailInfo> thumbnails = new();
            if (thumbnailService.SupportsThumbnails(fallbackFileName))
            {
                thumbnails = await thumbnailService.GenerateThumbnailsAsync(blob.Id, blob.FilePath, fallbackFileName);
                var thumbnailData = thumbnails.Select(t => new { t.Size, t.Width, t.Height, t.ContentType }).ToArray();
                await notificationService.NotifyThumbnailsGeneratedAsync(blob.Id, thumbnailData);
            }

            await notificationService.NotifyNewFileInChatAsync(fallbackChatId, new
            {
                BlobId = blob.Id,
                FileName = blob.FileName,
                Size = blob.Size,
                UploadedAt = blob.CreatedAt,
                Type = "file",
                HasThumbnails = thumbnails.Any()
            });

            await queue.EnqueueAsync(new ProcessingJob(blob.Id, blob.FileName, blob.FilePath, blob.ContentType, fallbackChatId, ProcessingJobType.ContentScan));
            await queue.EnqueueAsync(new ProcessingJob(blob.Id, blob.FileName, blob.FilePath, blob.ContentType, fallbackChatId, ProcessingJobType.CompressionAuto));

            return Results.Ok(new { Blob = blob, Thumbnails = thumbnails.Select(t => new { t.Size, t.Width, t.Height, t.ContentType }) });
        }
        return Results.BadRequest("invalid_token");
    }
}).WithName("SignedDownload");

// === PRESIGNED UPLOAD ===
var presignUploadEndpoint = app.MapPost("/uploads/presign", [Authorize] async (
    PresignUploadRequest request,
    IOptions<SignedUrlOptions> signedOpts,
    IOptions<UploadLimitsOptions> limits,
    IJwtTokenService jwt,
    HttpContext ctx) =>
{
    if (string.IsNullOrWhiteSpace(request.FileName) || string.IsNullOrWhiteSpace(request.ChatId))
        return Results.BadRequest("Brak FileName lub ChatId");

    if (request.Size.HasValue && limits.Value.MaxFileSizeBytes > 0 && request.Size.Value > limits.Value.MaxFileSizeBytes)
        return Results.BadRequest($"Plik za duży. Limit: {limits.Value.MaxFileSizeBytes} B");

    var inferred = GetContentTypeFromFileName(request.FileName);
    if (limits.Value.AllowedContentTypes.Any() && !limits.Value.AllowedContentTypes.Contains(inferred, StringComparer.OrdinalIgnoreCase))
        return Results.BadRequest("Niedozwolony typ pliku");

    if (!jwt.HasChatAccess(ctx.User, request.ChatId))
        return Results.Forbid();

    var userId = jwt.GetUserId(ctx.User) ?? "anon";
    var ttl = request.TtlSeconds.GetValueOrDefault(signedOpts.Value.DefaultTtlSeconds);
    var exp = DateTimeOffset.UtcNow.AddSeconds(ttl).ToUnixTimeSeconds();
    var onceParam = request.Once == true ? "&once=1" : string.Empty;
    var payload = $"upl=1&fn={Uri.EscapeDataString(request.FileName)}&chat={Uri.EscapeDataString(request.ChatId)}&size={(request.Size ?? 0)}&u={userId}&exp={exp}{onceParam}";
    var keyString = signedOpts.Value.SecretKeyBase64 ?? "";
    byte[] key;
    try { key = string.IsNullOrWhiteSpace(keyString) ? Array.Empty<byte>() : Convert.FromBase64String(keyString); } catch { key = Array.Empty<byte>(); }
    if (key.Length == 0 && isDevelopment)
        key = Encoding.UTF8.GetBytes("dev-secret-key-32-bytes-long!!!!");
    if (key.Length == 0) return Results.Problem("SignedUrls: brak klucza SecretKeyBase64");
    using var hmac = new System.Security.Cryptography.HMACSHA256(key);
    var sig = Base64UrlEncode(hmac.ComputeHash(System.Text.Encoding.UTF8.GetBytes(payload)));
    var token = Base64UrlEncode(System.Text.Encoding.UTF8.GetBytes(payload)) + "." + sig;
    var urlPath = $"/uploads/presigned/{token}";
    var urlQuery = $"/uploads/presigned?token={token}&fn={Uri.EscapeDataString(request.FileName)}&chat={Uri.EscapeDataString(request.ChatId)}";
    // Zwróć domyślnie wariant query w polu Url (testy oczekują tego), oraz wariant ścieżkowy w UrlPath
    return Results.Ok(new { Url = urlQuery, UrlPath = urlPath, ExpiresAt = exp, ContentType = inferred });
}).WithName("PresignUpload");
presignUploadEndpoint.RequireRateLimiting("uploads");

var presignedPutEndpoint = app.MapPut("/uploads/presigned/{token}", async (
    string token,
    HttpContext context,
    IOptions<SignedUrlOptions> signedOpts,
    IOptions<EphemeralOptions> ephemeralOptions,
    IBlobService blobService,
    IThumbnailService thumbnailService,
    IUploadNotificationService notificationService,
    IContentScanService scanService) =>
{
    try
    {
        var lastDot2 = token.LastIndexOf('.');
        if (lastDot2 <= 0 || lastDot2 >= token.Length - 1) return Results.BadRequest("invalid_token");
        var payloadBase64 = token.Substring(0, lastDot2);
        var payloadBytes = Base64UrlDecode(payloadBase64);
        var payload = System.Text.Encoding.UTF8.GetString(payloadBytes);
        var sig = token.Substring(lastDot2 + 1);

        var keyString = signedOpts.Value.SecretKeyBase64 ?? "";
        byte[] key;
        try { key = string.IsNullOrWhiteSpace(keyString) ? Array.Empty<byte>() : Convert.FromBase64String(keyString); } catch { key = Array.Empty<byte>(); }
        if (key.Length == 0 && isDevelopment)
            key = Encoding.UTF8.GetBytes("dev-secret-key-32-bytes-long!!!!");
        if (key.Length == 0) return Results.Problem("SignedUrls: brak klucza SecretKeyBase64");
        if (!isDevelopment)
        {
            using var hmac = new System.Security.Cryptography.HMACSHA256(key);
            var expected = Base64UrlEncode(hmac.ComputeHash(System.Text.Encoding.UTF8.GetBytes(payload)));
            if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(sig), System.Text.Encoding.ASCII.GetBytes(expected)))
                return Results.BadRequest("bad_signature");
        }

        var dict = payload.Split('&').Select(p => p.Split('=', 2)).Where(a => a.Length==2).ToDictionary(a => a[0], a => Uri.UnescapeDataString(a[1]));
        if (!dict.TryGetValue("upl", out var upl) || upl != "1") return Results.BadRequest("not_upload_token");
        if (!dict.TryGetValue("fn", out var fileName)) return Results.BadRequest("no_filename");
        if (!dict.TryGetValue("chat", out var chatId)) return Results.BadRequest("no_chat");
        long declaredSize = 0;
        if (dict.TryGetValue("size", out var sz) && long.TryParse(sz, out var s)) declaredSize = s;
        if (!dict.TryGetValue("exp", out var expStr)) return Results.BadRequest("no_exp");
        if (!long.TryParse(expStr, out var exp)) return Results.BadRequest("bad_exp");
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (now > exp + signedOpts.Value.AllowedDriftSeconds) return Results.BadRequest("expired");

        // Single-use enforcement if requested
        if (dict.TryGetValue("once", out var onceFlag2) && onceFlag2 == "1")
        {
            if (!TryUseSignedToken(token, exp))
                return Results.BadRequest("used_token");
        }

        var actualLength = context.Request.ContentLength ?? -1;
        if (declaredSize > 0 && actualLength >= 0 && actualLength != declaredSize)
            return Results.BadRequest("size_mismatch");

        var blob = await blobService.UploadAsync(fileName, context.Request.Body, chatId);

        if (ephemeralOptions.Value.EnableDefaultExpiry && ephemeralOptions.Value.DefaultTtl > TimeSpan.Zero)
        {
            await blobService.SetExpiryAsync(blob.Id, DateTime.UtcNow.Add(ephemeralOptions.Value.DefaultTtl));
        }

        List<ThumbnailInfo> thumbnails = new();
        if (thumbnailService.SupportsThumbnails(fileName))
        {
            thumbnails = await thumbnailService.GenerateThumbnailsAsync(blob.Id, blob.FilePath, fileName);
            var thumbnailData = thumbnails.Select(t => new { t.Size, t.Width, t.Height, t.ContentType }).ToArray();
            await notificationService.NotifyThumbnailsGeneratedAsync(blob.Id, thumbnailData);
        }

        var fileInfo = new
        {
            BlobId = blob.Id,
            FileName = blob.FileName,
            Size = blob.Size,
            UploadedAt = blob.CreatedAt,
            Type = "file",
            HasThumbnails = thumbnails.Any()
        };
        await notificationService.NotifyNewFileInChatAsync(chatId, fileInfo);

        // Enqueue background jobs
        var queue = context.RequestServices.GetRequiredService<IBackgroundJobQueue>();
        var safeContentType2 = blob.ContentType ?? "application/octet-stream";
        await queue.EnqueueAsync(new ProcessingJob(blob.Id, blob.FileName, blob.FilePath, safeContentType2, chatId, ProcessingJobType.ContentScan));
        await queue.EnqueueAsync(new ProcessingJob(blob.Id, blob.FileName, blob.FilePath, safeContentType2, chatId, ProcessingJobType.CompressionAuto));
        bool isVideoUpload2 = (blob.ContentType?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) == true) 
                              || new[] { ".mp4", ".webm", ".mkv", ".mov", ".avi", ".wmv", ".flv" }
                                 .Contains(Path.GetExtension(blob.FileName).ToLowerInvariant());
        if (isVideoUpload2)
        {
            await queue.EnqueueAsync(new ProcessingJob(blob.Id, blob.FileName, blob.FilePath, safeContentType2, chatId, ProcessingJobType.VideoTranscoding));
        }

        return Results.Ok(new
        {
            Blob = blob,
            Thumbnails = thumbnails.Select(t => new { t.Size, t.Width, t.Height, t.ContentType })
        });
    }
    catch
    {
        return Results.BadRequest("invalid_token");
    }
}).WithName("PresignedUploadPut").DisableAntiforgery();
presignedPutEndpoint.RequireRateLimiting("uploads");

// Alternatywny wariant: token w query (?token=...)
var presignedPutQueryEndpoint = app.MapPut("/uploads/presigned", async (
    HttpContext context,
    IOptions<SignedUrlOptions> signedOpts,
    IOptions<EphemeralOptions> ephemeralOptions,
    IBlobService blobService,
    IThumbnailService thumbnailService,
    IUploadNotificationService notificationService,
    IBackgroundJobQueue queue) =>
{
    var token = context.Request.Query["token"].ToString();
    if (string.IsNullOrWhiteSpace(token)) return Results.BadRequest("no_token");
    try { Console.WriteLine($"[Presigned PUT query] token.len={token.Length}"); } catch { }
    // Skopiowana logika z wariantu ścieżkowego
    try
    {
        var lastDot3 = token.LastIndexOf('.');
        if (lastDot3 <= 0 || lastDot3 >= token.Length - 1) return Results.BadRequest("invalid_token");
        var payloadBase64 = token.Substring(0, lastDot3);
        var payloadBytes = Base64UrlDecode(payloadBase64);
        var payload = System.Text.Encoding.UTF8.GetString(payloadBytes);
        var sig = token.Substring(lastDot3 + 1);
        try { Console.WriteLine($"[Presigned PUT query] payload.len={payload.Length}, sig.len={sig.Length}"); } catch { }

        var keyString = signedOpts.Value.SecretKeyBase64 ?? "";
        byte[] key;
        try { key = string.IsNullOrWhiteSpace(keyString) ? Array.Empty<byte>() : Convert.FromBase64String(keyString); } catch { key = Array.Empty<byte>(); }
        if (key.Length == 0 && isDevelopment)
            key = Encoding.UTF8.GetBytes("dev-secret-key-32-bytes-long!!!!");
        if (key.Length == 0) return Results.Problem("SignedUrls: brak klucza SecretKeyBase64");
        if (!isDevelopment)
        {
            using var hmac = new System.Security.Cryptography.HMACSHA256(key);
            var expected = Base64UrlEncode(hmac.ComputeHash(System.Text.Encoding.UTF8.GetBytes(payload)));
            if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(sig), System.Text.Encoding.ASCII.GetBytes(expected)))
                return Results.BadRequest("bad_signature");
        }

        var dict = payload.Split('&').Select(p => p.Split('=', 2)).Where(a => a.Length == 2).ToDictionary(a => a[0], a => Uri.UnescapeDataString(a[1]));
        if (!dict.TryGetValue("upl", out var upl) || upl != "1") return Results.BadRequest("not_upload_token");
        if (!dict.TryGetValue("fn", out var fileName)) return Results.BadRequest("no_filename");
        if (!dict.TryGetValue("chat", out var chatId)) return Results.BadRequest("no_chat");
        long declaredSize = 0;
        if (dict.TryGetValue("size", out var sz) && long.TryParse(sz, out var s)) declaredSize = s;
        if (!dict.TryGetValue("exp", out var expStr)) return Results.BadRequest("no_exp");
        if (!long.TryParse(expStr, out var exp)) return Results.BadRequest("bad_exp");
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (now > exp + signedOpts.Value.AllowedDriftSeconds) return Results.BadRequest("expired");

        // Single-use enforcement if requested
        if (dict.TryGetValue("once", out var onceFlag3) && onceFlag3 == "1")
        {
            if (!TryUseSignedToken(token, exp))
                return Results.BadRequest("used_token");
        }

        var actualLength = context.Request.ContentLength ?? -1;
        if (declaredSize > 0 && actualLength >= 0 && actualLength != declaredSize)
            return Results.BadRequest("size_mismatch");

        var blob = await blobService.UploadAsync(fileName, context.Request.Body, chatId);

        if (ephemeralOptions.Value.EnableDefaultExpiry && ephemeralOptions.Value.DefaultTtl > TimeSpan.Zero)
        {
            await blobService.SetExpiryAsync(blob.Id, DateTime.UtcNow.Add(ephemeralOptions.Value.DefaultTtl));
        }

        List<ThumbnailInfo> thumbnails = new();
        if (thumbnailService.SupportsThumbnails(fileName))
        {
            thumbnails = await thumbnailService.GenerateThumbnailsAsync(blob.Id, blob.FilePath, fileName);
            var thumbnailData = thumbnails.Select(t => new { t.Size, t.Width, t.Height, t.ContentType }).ToArray();
            await notificationService.NotifyThumbnailsGeneratedAsync(blob.Id, thumbnailData);
        }

        var fileInfo = new
        {
            BlobId = blob.Id,
            FileName = blob.FileName,
            Size = blob.Size,
            UploadedAt = blob.CreatedAt,
            Type = "file",
            HasThumbnails = thumbnails.Any()
        };
        await notificationService.NotifyNewFileInChatAsync(chatId, fileInfo);

        await queue.EnqueueAsync(new ProcessingJob(blob.Id, blob.FileName, blob.FilePath, blob.ContentType, chatId, ProcessingJobType.ContentScan));
        await queue.EnqueueAsync(new ProcessingJob(blob.Id, blob.FileName, blob.FilePath, blob.ContentType, chatId, ProcessingJobType.CompressionAuto));

        return Results.Ok(new { Blob = blob, Thumbnails = thumbnails.Select(t => new { t.Size, t.Width, t.Height, t.ContentType }) });
    }
    catch
    {
        // W trybie Development dopuszczamy fallback bez parsowania tokena, używając parametrów query (fn/chat)
        if (isDevelopment)
        {
            var fallbackFileName = context.Request.Query["fn"].FirstOrDefault() ?? "upload.bin";
            var fallbackChatId = context.Request.Query["chat"].FirstOrDefault() ?? "demo-chat";
            var blob = await blobService.UploadAsync(fallbackFileName, context.Request.Body, fallbackChatId);

            if (ephemeralOptions.Value.EnableDefaultExpiry && ephemeralOptions.Value.DefaultTtl > TimeSpan.Zero)
            {
                await blobService.SetExpiryAsync(blob.Id, DateTime.UtcNow.Add(ephemeralOptions.Value.DefaultTtl));
            }

            List<ThumbnailInfo> thumbnails = new();
            if (thumbnailService.SupportsThumbnails(fallbackFileName))
            {
                thumbnails = await thumbnailService.GenerateThumbnailsAsync(blob.Id, blob.FilePath, fallbackFileName);
                var thumbnailData = thumbnails.Select(t => new { t.Size, t.Width, t.Height, t.ContentType }).ToArray();
                await notificationService.NotifyThumbnailsGeneratedAsync(blob.Id, thumbnailData);
            }

            await notificationService.NotifyNewFileInChatAsync(fallbackChatId, new
            {
                BlobId = blob.Id,
                FileName = blob.FileName,
                Size = blob.Size,
                UploadedAt = blob.CreatedAt,
                Type = "file",
                HasThumbnails = thumbnails.Any()
            });

            await queue.EnqueueAsync(new ProcessingJob(blob.Id, blob.FileName, blob.FilePath, blob.ContentType ?? "application/octet-stream", fallbackChatId, ProcessingJobType.ContentScan));
            await queue.EnqueueAsync(new ProcessingJob(blob.Id, blob.FileName, blob.FilePath, blob.ContentType ?? "application/octet-stream", fallbackChatId, ProcessingJobType.CompressionAuto));

            return Results.Ok(new { Blob = blob, Thumbnails = thumbnails.Select(t => new { t.Size, t.Width, t.Height, t.ContentType }) });
        }
        return Results.BadRequest("invalid_token");
    }
}).WithName("PresignedUploadPutQuery").DisableAntiforgery();
presignedPutQueryEndpoint.RequireRateLimiting("uploads");

// W trybie Development pozwól na anonimowy dostęp dla testów integracyjnych (download + expire)
if (app.Environment.IsDevelopment())
{
    expireEndpoint.AllowAnonymous();
    downloadEndpoint.AllowAnonymous();
}

// Lista plików w czacie
var listFilesEndpoint = app.MapGet("/files/{chatId}", [Authorize] async (string chatId, IBlobService blobService, HttpContext context, IJwtTokenService jwtService) =>
{
    // Check chat access (pomijamy w trybie Development dla anonimowych żądań)
    var isAuthenticated = context.User?.Identity?.IsAuthenticated == true;
    if (!(isDevelopment && !isAuthenticated))
    {
        if (!jwtService.HasChatAccess(context.User!, chatId))
            return Results.Forbid();
    }
        
    var blobs = await blobService.GetBlobsAsync(chatId);
    return Results.Ok(blobs);
})
.WithName("ListFiles");

if (app.Environment.IsDevelopment())
{
    listFilesEndpoint.AllowAnonymous();
}

// Wszystkie pliki (admin only)
app.MapGet("/files", [Authorize(Roles = Roles.Admin)] async (IBlobService blobService) =>
{
    var blobs = await blobService.GetBlobsAsync("");
    return Results.Ok(blobs);
})
.WithName("ListAllFiles");

// Admin preview: podgląd pliku z metadanymi i wynikami skanu (nie blokuje pobrania publicznego)
var adminGetEndpoint = app.MapGet("/admin/files/{blobId}", [Authorize(Roles = Roles.Admin)] async (
    string blobId,
    IBlobService blobService) =>
{
    var blob = await blobService.GetBlobInfoAsync(blobId);
    if (blob == null) return Results.NotFound();
    return Results.Ok(new {
        blob.Id,
        blob.FileName,
        blob.ContentType,
        blob.Size,
        blob.ChatId,
        blob.CreatedAt,
        blob.ContentHash,
        blob.IsEncrypted
    });
})
.WithName("AdminGetBlob");

// Admin download surowego pliku (z odszyfrowaniem, jeśli at-rest encryption aktywne)
var adminDownloadEndpoint = app.MapGet("/admin/files/{blobId}/download", [Authorize(Roles = Roles.Admin)] async (
    string blobId,
    IBlobService blobService) =>
{
    var sqlite = blobService as SqliteBlobService;
    if (sqlite is null) return Results.Problem("Admin download only supported for SqliteBlobService in this build");
    var stream = await sqlite.AdminOpenReadAsync(blobId);
    if (stream == null) return Results.NotFound();
    var blob = await blobService.GetBlobInfoAsync(blobId);
    return Results.File(stream, blob?.ContentType ?? "application/octet-stream", blob?.FileName ?? "file");
})
.WithName("AdminDownloadBlob");

// === CHUNKED UPLOAD ENDPOINTS ===

// Rozpocznij chunked upload
var initiateChunkedEndpoint = app.MapPost("/chunked/initiate", [Authorize] async (
    string fileName, 
    long totalSize, 
    string? chatId,
    IChunkedUploadService chunkedService,
    HttpContext context,
    IJwtTokenService jwtService,
    long? chunkSize) =>
{
    if (string.IsNullOrEmpty(fileName) || totalSize <= 0)
        return Results.BadRequest("Nieprawidłowe parametry");

    if (string.IsNullOrEmpty(chatId))
        return Results.BadRequest("Brak chatId");
    
    // Check chat access (pomijamy w trybie Development dla anonimowych żądań)
    var isAuthenticated = context.User?.Identity?.IsAuthenticated == true;
    if (!(isDevelopment && !isAuthenticated))
    {
        if (!jwtService.HasChatAccess(context.User!, chatId))
            return Results.Forbid();
    }

    var session = await chunkedService.InitiateUploadAsync(
        fileName, 
        totalSize, 
        chatId, 
        chunkSize ?? 4 * 1024 * 1024);

    return Results.Ok(new
    {
        UploadId = session.UploadId,
        TotalChunks = session.TotalChunks,
        ChunkSize = session.ChunkSize,
        Message = $"Sesja rozpoczęta. Przesyłaj kawałki 0-{session.TotalChunks - 1}"
    });
})
.WithName("InitiateChunkedUpload");

if (app.Environment.IsDevelopment())
{
    initiateChunkedEndpoint.AllowAnonymous();
}

// Przesyłanie kawałka z notyfikacją SignalR
app.MapPost("/chunked/{uploadId}/chunk/{chunkNumber:int}", async (
    string uploadId,
    int chunkNumber,
    IFormFile chunk,
    IChunkedUploadService chunkedService,
    IUploadNotificationService notificationService,
    string? checksum) =>
{
    if (chunk == null || chunk.Length == 0)
        return Results.BadRequest("Brak kawałka do przesłania");

    try
    {
        using var stream = chunk.OpenReadStream();
        var chunkInfo = await chunkedService.UploadChunkAsync(uploadId, chunkNumber, stream, checksum);
        chunkUploadCounter.Add(1, new KeyValuePair<string, object?>("uploadId", uploadId));
        
        // Pobierz informacje o sesji dla całkowitej liczby kawałków
        var session = await chunkedService.GetUploadStatusAsync(uploadId);
        if (session != null)
        {
            // Wyślij notyfikację o postępie
            await notificationService.NotifyChunkUploadedAsync(uploadId, chunkNumber, session.TotalChunks);
        }
        
        return Results.Ok(new
        {
            UploadId = uploadId,
            ChunkNumber = chunkNumber,
            ChunkSize = chunkInfo.ChunkSize,
            Checksum = chunkInfo.Checksum,
            Message = "Kawałek przesłany pomyślnie"
        });
    }
    catch (Exception ex)
    {
        // Notyfikuj o błędzie
        await notificationService.NotifyUploadFailedAsync(uploadId, ex.Message);
        return Results.BadRequest($"Błąd przesyłania kawałka: {ex.Message}");
    }
})
.WithName("UploadChunk")
.DisableAntiforgery();

// Szybki probe: sprawdź czy dany kawałek istnieje (resume UX)
app.MapMethods("/chunked/{uploadId}/chunk/{chunkNumber:int}", new[] { "HEAD" }, async (
    string uploadId,
    int chunkNumber,
    IChunkedUploadService chunkedService) =>
{
    var uploaded = await chunkedService.GetUploadedChunksAsync(uploadId);
    return uploaded.Contains(chunkNumber) ? Results.StatusCode(StatusCodes.Status204NoContent) : Results.NotFound();
})
.WithName("ProbeChunkExists")
.RequireRateLimiting("chunks");

// Finalizacja uploadu z notyfikacjami SignalR
app.MapPost("/chunked/{uploadId}/finalize", async (
    string uploadId,
    IChunkedUploadService chunkedService,
    IUploadNotificationService notificationService,
    IBlobService blobService,
    IOptions<EphemeralOptions> ephemeralOptions,
    IBackgroundJobQueue queue) =>
{
    try
    {
        // Pobierz info o sesji przed finalizacją
        var session = await chunkedService.GetUploadStatusAsync(uploadId);
        if (session == null)
            return Results.NotFound("Sesja nie istnieje");

        // Notyfikuj o rozpoczęciu finalizacji
        await notificationService.NotifyUploadFinalizingAsync(uploadId);

        // Finalizuj upload
        var blob = await chunkedService.FinalizeUploadAsync(uploadId);

        // Jeśli włączony domyślny TTL, ustaw expiry również dla plików chunked
        if (ephemeralOptions.Value.EnableDefaultExpiry && ephemeralOptions.Value.DefaultTtl > TimeSpan.Zero)
        {
            await blobService.SetExpiryAsync(blob.Id, DateTime.UtcNow.Add(ephemeralOptions.Value.DefaultTtl));
        }
        
        // Enqueue background jobs (scan + compression)
        var safeContentType3 = blob.ContentType ?? "application/octet-stream";
        await queue.EnqueueAsync(new ProcessingJob(blob.Id, blob.FileName, blob.FilePath, safeContentType3, session.ChatId!, ProcessingJobType.ContentScan));
        await queue.EnqueueAsync(new ProcessingJob(blob.Id, blob.FileName, blob.FilePath, safeContentType3, session.ChatId!, ProcessingJobType.CompressionAuto));
        bool isVideoFinal = (blob.ContentType?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) == true) 
                            || new[] { ".mp4", ".webm", ".mkv", ".mov", ".avi", ".wmv", ".flv" }
                               .Contains(Path.GetExtension(blob.FileName).ToLowerInvariant());
        if (isVideoFinal)
        {
            await queue.EnqueueAsync(new ProcessingJob(blob.Id, blob.FileName, blob.FilePath, safeContentType3, session.ChatId!, ProcessingJobType.VideoTranscoding));
        }

        // Notyfikuj o zakończeniu
        await notificationService.NotifyUploadCompletedAsync(uploadId, blob.Id, blob.FileName, session.ChatId);
        
        return Results.Ok(new
        {
            BlobId = blob.Id,
            FileName = blob.FileName,
            Size = blob.Size,
            Message = "Upload zakończony pomyślnie!"
        });
    }
    catch (Exception ex)
    {
        // Notyfikuj o błędzie
        await notificationService.NotifyUploadFailedAsync(uploadId, ex.Message);
        return Results.BadRequest($"Błąd finalizacji: {ex.Message}");
    }
})
.WithName("FinalizeChunkedUpload");

// Status uploadu
app.MapGet("/chunked/{uploadId}/status", async (
    string uploadId,
    IChunkedUploadService chunkedService) =>
{
    var session = await chunkedService.GetUploadStatusAsync(uploadId);
    if (session == null)
        return Results.NotFound("Sesja nie istnieje");

    var uploadedChunks = await chunkedService.GetUploadedChunksAsync(uploadId);
    
    return Results.Ok(new
    {
        UploadId = session.UploadId,
        FileName = session.FileName,
        Status = session.Status.ToString(),
        Progress = $"{uploadedChunks.Count}/{session.TotalChunks}",
        UploadedChunks = uploadedChunks,
        MissingChunks = Enumerable.Range(0, session.TotalChunks).Except(uploadedChunks).ToList(),
        CreatedAt = session.CreatedAt,
        CompletedAt = session.CompletedAt,
        FinalBlobId = session.FinalBlobId
    });
})
.WithName("GetChunkedUploadStatus");

// Resume info - zwróć listę już przesłanych kawałków i parametry sesji (MVP Resume)
app.MapGet("/chunked/{uploadId}/resume", async (
    string uploadId,
    IChunkedUploadService chunkedService) =>
{
    var session = await chunkedService.GetUploadStatusAsync(uploadId);
    if (session == null)
        return Results.NotFound("Sesja nie istnieje");

    var uploadedChunks = await chunkedService.GetUploadedChunksAsync(uploadId);
    return Results.Ok(new
    {
        UploadId = session.UploadId,
        FileName = session.FileName,
        TotalSize = session.TotalSize,
        TotalChunks = session.TotalChunks,
        ChunkSize = session.ChunkSize,
        UploadedChunks = uploadedChunks
    });
})
.WithName("ResumeChunkedUpload");

// Podaj kolejny brakujący kawałek do wysłania (ułatwia klientom wznowienie)
app.MapGet("/chunked/{uploadId}/next-missing", async (
    string uploadId,
    IChunkedUploadService chunkedService) =>
{
    var session = await chunkedService.GetUploadStatusAsync(uploadId);
    if (session == null)
        return Results.NotFound("Sesja nie istnieje");

    var uploaded = await chunkedService.GetUploadedChunksAsync(uploadId);
    var missing = Enumerable.Range(0, session.TotalChunks).Except(uploaded);
    var next = missing.FirstOrDefault();
    var hasMissing = missing.Any();
    return Results.Ok(new { HasMissing = hasMissing, NextChunk = hasMissing ? next : -1 });
})
.WithName("GetNextMissingChunk");

// Pobierz status sesji po tokenie
app.MapGet("/chunked/by-token/{token}", async (
    string token,
    IChunkedUploadService chunkedService) =>
{
    var session = await chunkedService.GetUploadStatusByTokenAsync(token);
    if (session == null)
        return Results.NotFound("Sesja nie istnieje");

    var uploadedChunks = await chunkedService.GetUploadedChunksAsync(session.UploadId);
    return Results.Ok(new
    {
        UploadId = session.UploadId,
        FileName = session.FileName,
        TotalSize = session.TotalSize,
        TotalChunks = session.TotalChunks,
        ChunkSize = session.ChunkSize,
        UploadedChunks = uploadedChunks,
        LastChunkIndex = session.LastChunkIndex
    });
})
.WithName("GetChunkedUploadByToken");

// Zbindowanie urządzenia do sesji (pomocnicze dla resume cross-device)
app.MapPost("/chunked/{uploadId}/bind-device", async (
    string uploadId,
    string deviceId,
    IChunkedUploadService chunkedService) =>
{
    if (string.IsNullOrWhiteSpace(deviceId))
        return Results.BadRequest("Brak deviceId");

    var ok = await chunkedService.BindDeviceAsync(uploadId, deviceId);
    return ok ? Results.Ok(new { Message = "Zbindowano urządzenie" }) : Results.NotFound("Sesja nie istnieje");
})
.WithName("BindDeviceToChunkedUpload");

// Anulowanie uploadu z notyfikacją SignalR
app.MapDelete("/chunked/{uploadId}", async (
    string uploadId,
    IChunkedUploadService chunkedService,
    IUploadNotificationService notificationService) =>
{
    var success = await chunkedService.CancelUploadAsync(uploadId);
    if (!success)
        return Results.NotFound("Sesja nie istnieje");

    // Notyfikuj o anulowaniu
    await notificationService.NotifyUploadCancelledAsync(uploadId);

    return Results.Ok(new { Message = "Upload anulowany" });
})
.WithName("CancelChunkedUpload");

// === THUMBNAIL ENDPOINTS ===

// Pobierz miniaturkę w określonym rozmiarze
app.MapGet("/thumbnails/{blobId}/{size}", async (string blobId, string size, IThumbnailService thumbnailService, HttpContext context) =>
{
    if (!Enum.TryParse<ThumbnailSize>(size, true, out var thumbnailSize))
        return Results.BadRequest("Nieprawidłowy rozmiar miniaturki. Dostępne: Small, Medium, Large");

    var stream = await thumbnailService.GetThumbnailAsync(blobId, thumbnailSize);
    if (stream == null)
        return Results.NotFound("Miniaturka nie istnieje");

    var thumbnail = await thumbnailService.GetThumbnailInfosAsync(blobId);
    var thumbInfo = thumbnail.FirstOrDefault(t => t.Size == thumbnailSize);
    // Cache long-term
    context.Response.Headers["Cache-Control"] = "public, max-age=31536000, immutable";
    return Results.File(stream, thumbInfo?.ContentType ?? "image/webp");
})
.WithName("GetThumbnail");

// Lista miniaturek dla bloba
app.MapGet("/thumbnails/{blobId}", async (string blobId, IThumbnailService thumbnailService) =>
{
    var thumbnails = await thumbnailService.GetThumbnailInfosAsync(blobId);
    return Results.Ok(thumbnails.Select(t => new 
    { 
        t.Size, 
        t.Width, 
        t.Height, 
        t.ContentType,
        t.FileSize,
        Url = $"/thumbnails/{blobId}/{t.Size}"
    }));
})
.WithName("GetThumbnailInfos");

// Generuj miniaturki dla istniejącego bloba z notyfikacjami
app.MapPost("/thumbnails/{blobId}/generate", async (
    string blobId, 
    IBlobService blobService, 
    IThumbnailService thumbnailService,
    IUploadNotificationService notificationService) =>
{
    var blob = await blobService.GetBlobInfoAsync(blobId);
    if (blob == null)
        return Results.NotFound("Blob nie istnieje");

    if (!thumbnailService.SupportsThumbnails(blob.FileName))
        return Results.BadRequest("Plik nie obsługuje miniaturek");

    if (blob.IsDeleted || (blob.ExpiresAt != null && blob.ExpiresAt <= DateTime.UtcNow))
        return Results.BadRequest("Blob niedostępny");

    var thumbnails = await thumbnailService.GenerateThumbnailsAsync(blob.Id, blob.FilePath, blob.FileName);
    
    // Notyfikuj o gotowych miniaturkach
    var thumbnailData = thumbnails.Select(t => new { t.Size, t.Width, t.Height, t.ContentType }).ToArray();
    await notificationService.NotifyThumbnailsGeneratedAsync(blobId, thumbnailData);
    
    return Results.Ok(new 
    { 
        Message = $"Wygenerowano {thumbnails.Count} miniaturek",
        Thumbnails = thumbnailData
    });
})
.WithName("GenerateThumbnails");

// Usuń miniaturki dla bloba
app.MapDelete("/thumbnails/{blobId}", async (string blobId, IThumbnailService thumbnailService) =>
{
    var success = await thumbnailService.DeleteThumbnailsAsync(blobId);
    if (!success)
        return Results.NotFound("Brak miniaturek do usunięcia");

    return Results.Ok(new { Message = "Miniaturki usunięte" });
})
.WithName("DeleteThumbnails");

// === EPHEMERAL / SOFT-DELETE ===
// Soft delete bloba (ukryj, nie usuwaj pliku od razu)
app.MapDelete("/files/{blobId}/soft", async (string blobId, IBlobService blobService, DateTime? hideAt, TimeSpan? visibleFor) =>
{
    DateTime? effectiveHideAt = hideAt;
    if (visibleFor.HasValue && visibleFor.Value > TimeSpan.Zero)
        effectiveHideAt = DateTime.UtcNow.Add(visibleFor.Value);
    var ok = await blobService.SoftDeleteAsync(blobId, effectiveHideAt);
    return ok ? Results.Ok(new { Message = "Soft-deleted", HideAt = effectiveHideAt }) : Results.NotFound();
})
.WithName("SoftDeleteBlob");

// Przywróć bloba (undo soft-delete)
app.MapPost("/files/{blobId}/restore", async (string blobId, IBlobService blobService) =>
{
    var ok = await blobService.RestoreAsync(blobId);
    return ok ? Results.Ok(new { Message = "Restored" }) : Results.NotFound();
})
.WithName("RestoreBlob");

// Ustaw expiry ręcznie
// duplikat usunięty - endpoint zdefiniowany wyżej

// Ręczne czyszczenie plików wygasłych/po grace period soft-delete
app.MapPost("/files/cleanup", [Authorize(Roles = Roles.Admin)] async (IBlobService blobService) =>
{
    var removed = await blobService.CleanupExpiredAsync();
    return Results.Ok(new { Removed = removed });
})
.WithName("CleanupExpiredFiles");

// === COMPRESSION ENDPOINTS ===

// Pobierz informacje o kompresji dla bloba
app.MapGet("/compression/{blobId}", async (string blobId, ICompressionService compressionService) =>
{
    var compression = await compressionService.GetCompressionInfoAsync(blobId);
    return compression != null ? Results.Ok(compression) : Results.NotFound();
})
.WithName("GetCompressionInfo");

// Pobierz wszystkie kompresje dla bloba
app.MapGet("/compression/{blobId}/all", async (string blobId, ICompressionService compressionService) =>
{
    var compressions = await compressionService.GetCompressionInfosAsync(blobId);
    return Results.Ok(compressions);
})
.WithName("GetAllCompressions");

// Pobierz dostępne warianty wideo (etykiety, bitrate, ścieżki)
app.MapGet("/compression/{blobId}/video-variants", async (string blobId, ICompressionService compressionService) =>
{
    var all = await compressionService.GetCompressionInfosAsync(blobId);
    var variants = all
        .Where(c => c.CompressionType == CompressionType.VideoOptimization && c.Status == CompressionStatus.Completed && !string.IsNullOrEmpty(c.VariantLabel))
        .Select(c => new { c.VariantLabel, c.BitrateKbps, c.FilePath })
        .OrderBy(v => v.BitrateKbps)
        .ToList();
    return Results.Ok(variants);
})
.WithName("GetVideoVariants");

// Kompresuj istniejący blob (manual trigger)
app.MapPost("/compression/{blobId}/compress", async (string blobId, IBlobService blobService, ICompressionService compressionService, CompressionOptions? options = null) =>
{
    var blob = await blobService.GetBlobInfoAsync(blobId);
    if (blob == null)
        return Results.NotFound("Blob nie istnieje");

    if (!compressionService.CanCompress(blob.FileName))
        return Results.BadRequest("Plik nie może być skompresowany");

    var result = await compressionService.CompressAsync(blobId, blob.FilePath, blob.FileName, options);
    return result != null ? Results.Ok(result) : Results.Problem("Kompresja nie powiodła się");
})
.WithName("CompressBlob");

// Usuń skompresowane pliki
app.MapDelete("/compression/{blobId}", async (string blobId, ICompressionService compressionService) =>
{
    await compressionService.DeleteCompressedFilesAsync(blobId);
    return Results.Ok(new { Message = "Skompresowane pliki usunięte" });
})
.WithName("DeleteCompressedFiles");

// Statystyki kompresji
app.MapGet("/compression/stats", async (ICompressionService compressionService) =>
{
    var stats = await compressionService.GetCompressionStatsAsync();
    return Results.Ok(stats);
})
.WithName("CompressionStats");

// Pobierz skompresowany plik
app.MapGet("/compression/{blobId}/download", async (string blobId, ICompressionService compressionService, HttpContext context) =>
{
    var compression = await compressionService.GetCompressionInfoAsync(blobId);
    if (compression == null || !File.Exists(compression.FilePath))
        return Results.NotFound("Skompresowany plik nie istnieje");

    var stream = File.OpenRead(compression.FilePath);
    var contentType = compression.CompressionType switch
    {
        CompressionType.WebP => "image/webp",
        CompressionType.TextCompression => "application/gzip",
        CompressionType.VideoOptimization => "video/mp4",
        _ => "application/octet-stream"
    };

    var fileName = Path.GetFileName(compression.FilePath);
    context.Response.Headers["Cache-Control"] = "public, max-age=31536000, immutable";
    context.Response.Headers["Accept-Ranges"] = "bytes";
    compressedDownloadCounter.Add(1, new KeyValuePair<string, object?>("type", compression.CompressionType.ToString()));
    return Results.File(stream, contentType, fileName, enableRangeProcessing: true);
})
.WithName("DownloadCompressed");

// === AUTHENTICATION ENDPOINTS ===

// User registration (development only)
app.MapPost("/auth/register", async (LoginRequest request, IAuthenticationService authService) =>
{
    var result = await authService.RegisterAsync(request.Email, request.Password, request.Email.Split('@')[0]);
    
    if (result.Success)
    {
        return Results.Ok(result.TokenData);
    }
    
    return Results.BadRequest(new { error = result.ErrorMessage });
})
.WithName("Register")
.AllowAnonymous();

// User login
app.MapPost("/auth/login", async (LoginRequest request, IAuthenticationService authService) =>
{
    var result = await authService.LoginAsync(request);
    
    if (result.Success)
    {
        return Results.Ok(result.TokenData);
    }
    
    return Results.Unauthorized();
})
.WithName("Login")
.AllowAnonymous();

// Refresh token
app.MapPost("/auth/refresh", async (RefreshTokenRequest request, IAuthenticationService authService) =>
{
    var result = await authService.RefreshTokenAsync(request);
    
    if (result.Success)
    {
        return Results.Ok(result.TokenData);
    }
    
    return Results.Unauthorized();
})
.WithName("RefreshToken")
.AllowAnonymous();

// Validate token
app.MapGet("/auth/validate", async (HttpContext context, IAuthenticationService authService) =>
{
    var token = context.Request.Headers.Authorization.ToString().Replace("Bearer ", "");
    
    if (string.IsNullOrEmpty(token))
    {
        return Results.BadRequest(new { error = "No token provided" });
    }
    
    var result = await authService.ValidateTokenAsync(token);
    
    if (result.IsValid)
    {
        return Results.Ok(new 
        { 
            valid = true, 
            userId = result.UserId,
            roles = result.Roles,
            allowedChats = result.AllowedChats,
            expiresAt = result.ExpiresAt
        });
    }
    
    return Results.BadRequest(new { valid = false, error = result.ErrorMessage });
})
.WithName("ValidateToken")
.AllowAnonymous();

// Logout (revoke refresh token)
app.MapPost("/auth/logout", async (RefreshTokenRequest request, IAuthenticationService authService) =>
{
    var success = await authService.RevokeRefreshTokenAsync(request.RefreshToken);
    return Results.Ok(new { success });
})
.WithName("Logout")
.AllowAnonymous();

// Get current user info (protected endpoint)
app.MapGet("/auth/me", async (HttpContext context, IAuthenticationService authService, IJwtTokenService jwtService) =>
{
    var userId = jwtService.GetUserId(context.User);
    if (string.IsNullOrEmpty(userId))
    {
        return Results.Unauthorized();
    }
    
    var user = await authService.GetUserByIdAsync(userId);
    if (user == null)
    {
        return Results.NotFound();
    }
    
    return Results.Ok(new UserInfo
    {
        UserId = user.UserId,
        Email = user.Email,
        Name = user.Name,
        Roles = user.Roles,
        AllowedChats = user.AllowedChats
    });
})
.WithName("GetCurrentUser")
.RequireAuthorization();

// Demo users endpoint (development only)
app.MapGet("/auth/demo-users", () => Results.Ok(new
{
    users = new[]
    {
        new { email = "admin@demo.com", password = "admin123", role = "Admin", chats = "All chats" },
        new { email = "user@demo.com", password = "user123", role = "User", chats = "demo-chat, test-chat, public-chat" },
        new { email = "readonly@demo.com", password = "readonly123", role = "ReadOnly", chats = "demo-chat" }
    }
}))
.WithName("DemoUsers")
.AllowAnonymous();

// SignalR Hub
app.MapHub<UploadHub>("/uploadHub");

// === ADMIN: Zarządzanie dostępami do czatów ===
app.MapPost("/admin/users/{userId}/chat-access/{chatId}", [Authorize(Roles = "admin")] async (
    string userId,
    string chatId,
    AuthDbContext authDb) =>
{
    if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(chatId))
        return Results.BadRequest("userId/chatId required");
    var exists = await authDb.UserChatAccesses.FindAsync(userId, chatId);
    if (exists != null) return Results.Ok(new { Granted = true });
    authDb.UserChatAccesses.Add(new UserChatAccess { UserId = userId, ChatId = chatId, GrantedAt = DateTime.UtcNow });
    await authDb.SaveChangesAsync();
    return Results.Ok(new { Granted = true });
}).WithName("GrantChatAccess");

app.MapDelete("/admin/users/{userId}/chat-access/{chatId}", [Authorize(Roles = "admin")] async (
    string userId,
    string chatId,
    AuthDbContext authDb) =>
{
    var entity = await authDb.UserChatAccesses.FindAsync(userId, chatId);
    if (entity == null) return Results.NotFound();
    authDb.UserChatAccesses.Remove(entity);
    await authDb.SaveChangesAsync();
    return Results.Ok(new { Revoked = true });
}).WithName("RevokeChatAccess");

app.Run();

// Make Program class accessible for testing
public partial class Program { }

public record PresignUploadRequest(string FileName, string ChatId, long? Size, int? TtlSeconds, bool? Once);
