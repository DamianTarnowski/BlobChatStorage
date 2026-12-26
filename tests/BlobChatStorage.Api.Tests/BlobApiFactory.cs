using System.Security.Cryptography;
using System.Net.Http.Json;
using BlobChatStorage.Api.Auth;
using BlobChatStorage.Core.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace BlobChatStorage.Api.Tests;

/// <summary>One disposable SQLite store per test host. No deployed accounts or services.</summary>
public sealed class BlobApiFactory : WebApplicationFactory<Program>
{
    private static readonly string Jwt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private static readonly string Links = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    internal static string TestPassword =>
        Environment.GetEnvironmentVariable("BLOBCHAT_TEST_PASSWORD") is { Length: >= 6 } value &&
        !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException("Set BLOBCHAT_TEST_PASSWORD for the isolated Identity tests.");


    private readonly DirectoryInfo _root;
    private readonly bool _keepStore;
    private readonly bool _pauseWorker;

    public BlobApiFactory() : this(Directory.CreateTempSubdirectory("blob-chat-tests-"), false) { }

    internal BlobApiFactory(DirectoryInfo root, bool keepStore, bool pauseWorker = false)
    {
        _root = root;
        _keepStore = keepStore;
        _pauseWorker = pauseWorker;
    }

    public string StoragePath => _root.FullName;
    internal string? BootstrapEmail { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        if (_pauseWorker)
        {
            builder.ConfigureServices(services =>
            {
                var worker = services.Single(item =>
                    item.ImplementationType == typeof(BlobChatStorage.Api.Services.BackgroundProcessingWorker));
                services.Remove(worker);
            });
        }
        builder.UseSetting("JWT:SecretKey", Jwt);
        builder.UseSetting("SignedUrls:SecretKeyBase64", Links);
        builder.UseSetting("BootstrapAdmin:Email", BootstrapEmail ?? string.Empty);
        builder.UseSetting("BootstrapAdmin:Password", BootstrapEmail is null ? string.Empty : TestPassword);
        builder.UseSetting("Storage:AtRestEncryptionEnabled", "false");
        builder.UseSetting("Storage:AtRestEncryptionKeyBase64", string.Empty);
        builder.UseSetting("ConnectionStrings:Postgres", string.Empty);
        builder.UseSetting("Storage:RootPath", StoragePath);
        builder.UseSetting("POSTGRES_CONNECTION", string.Empty);
        builder.UseSetting("Redis:ConnectionString", string.Empty);
    }

    public async Task<HttpResponseMessage> LoginAsync(HttpClient client, bool administrator)
    {
        if (!File.Exists(Path.Combine(StoragePath, "blobs.db-auth")))
            throw new InvalidOperationException("The test host must use its own identity database.");

        await using var scope = Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var email = administrator ? "owner@example.test" : "reader@example.test";
        var password = TestPassword;
        if (await users.FindByEmailAsync(email) is null)
        {
            var account = new IdentityUser { Email = email, UserName = email, EmailConfirmed = true };
            Check(await users.CreateAsync(account, password));
            if (administrator)
            {
                Check(await users.AddToRoleAsync(account, Roles.Admin));
            }
            else
            {
                auth.UserChatAccesses.Add(new UserChatAccess
                {
                    UserId = account.Id, ChatId = "demo-chat", GrantedAt = DateTime.UtcNow
                });
                await auth.SaveChangesAsync();
            }
        }
        return await client.PostAsJsonAsync("/auth/login", new { email, password });
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(string.Join(", ", result.Errors.Select(e => e.Code)));
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        foreach (var fileName in new[] { "blobs.db", "blobs.db-auth" })
        {
            var sqlite = new SqliteConnectionStringBuilder { DataSource = Path.Combine(StoragePath, fileName) };
            await using var connection = new SqliteConnection(sqlite.ConnectionString);
            SqliteConnection.ClearPool(connection);
        }
        if (!_keepStore && Directory.Exists(StoragePath) && _root.LinkTarget is null &&
            _root.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) &&
            _root.Name.StartsWith("blob-chat-tests-", StringComparison.Ordinal))
            _root.Delete(recursive: true);
    }
}
