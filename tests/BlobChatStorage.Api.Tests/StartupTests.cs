using BlobChatStorage.Core.Data;
using Microsoft.Data.Sqlite;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using BlobChatStorage.Api.Auth;
using BlobChatStorage.Core.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BlobChatStorage.Api.Tests;

public sealed class StartupTests
{
    [Fact]
    public void JWT_requires_an_explicit_key_and_links_can_be_left_disabled()
    {
        using var settings = new ConfigurationManager();
        Assert.Throws<StartupConfigurationException>(() => StartupSettings.RequireJwt(settings));
        Assert.Null(StartupSettings.ReadSignedUrlKey(settings));
        settings[StartupSettings.JwtKey] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
        Assert.Throws<StartupConfigurationException>(() => StartupSettings.RequireJwt(settings));
        settings[StartupSettings.JwtKey] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        Assert.Equal(settings[StartupSettings.JwtKey], StartupSettings.RequireJwt(settings));
    }

    [Fact]
    public void Invalid_link_settings_are_reported_on_startup()
    {
        using var settings = new ConfigurationManager();
        settings[StartupSettings.LinkKey] = "!";
        Assert.Throws<StartupConfigurationException>(() => StartupSettings.ReadSignedUrlKey(settings));
        settings[StartupSettings.LinkKey] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(31));
        Assert.Throws<StartupConfigurationException>(() => StartupSettings.ReadSignedUrlKey(settings));
        var key = RandomNumberGenerator.GetBytes(32);
        settings[StartupSettings.LinkKey] = Convert.ToBase64String(key);
        Assert.Equal(key, StartupSettings.ReadSignedUrlKey(settings));
    }

    [Fact]
    public void Explicit_storage_encryption_requires_its_own_setting()
    {
        const string enabled = "Storage:AtRestEncryptionEnabled";
        const string key = "Storage:AtRestEncryptionKeyBase64";
        using var settings = new ConfigurationManager();
        Assert.Null(StartupSettings.ReadEncryption(settings));
        settings[enabled] = "unknown";
        Assert.Throws<StartupConfigurationException>(() => StartupSettings.ReadEncryption(settings));
        settings[enabled] = "true";
        Assert.Throws<StartupConfigurationException>(() => StartupSettings.ReadEncryption(settings));
        foreach (var size in new[] { 31, 33 })
        {
            settings[key] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(size));
            Assert.Throws<StartupConfigurationException>(() => StartupSettings.ReadEncryption(settings));
        }
        settings[key] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        Assert.True(StartupSettings.ReadEncryption(settings)!.IsEnabled);
    }

    [Fact]
    public void An_incomplete_bootstrap_request_is_a_configuration_error()
    {
        using var settings = new ConfigurationManager();
        Assert.Null(BootstrapAdmin.Read(settings));
        settings["BootstrapAdmin:Email"] = "local@example.test";
        Assert.Throws<StartupConfigurationException>(() => BootstrapAdmin.Read(settings));
        settings["BootstrapAdmin:Email"] = null;
        settings["BootstrapAdmin:Password"] = BlobApiFactory.TestPassword;
        Assert.Throws<StartupConfigurationException>(() => BootstrapAdmin.Read(settings));
    }

    [Fact]
    public async Task An_empty_installation_has_no_seeded_users()
    {
        await using var factory = new BlobApiFactory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/auth/demo-users");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        Assert.False(await db.Users.AnyAsync());
    }

    [Fact]
    public async Task Explicit_bootstrap_survives_restart_without_resetting_the_account()
    {
        const string email = "owner@example.test";
        var root = Directory.CreateTempSubdirectory("blob-chat-tests-");
        await using var second = new BlobApiFactory(root, keepStore: false) { BootstrapEmail = email };
        string originalId;
        string? originalStamp;
        await using (var first = new BlobApiFactory(root, keepStore: true) { BootstrapEmail = email })
        {
            using var client = first.CreateClient();
            using var login = await client.PostAsJsonAsync("/auth/login", new { email, password = BlobApiFactory.TestPassword });
            login.EnsureSuccessStatusCode();
            await using var scope = first.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var account = await users.Users.SingleAsync();
            Assert.True(await users.IsInRoleAsync(account, Roles.Admin));
            originalId = account.Id;
            originalStamp = account.SecurityStamp;
        }

        await using var reopened = second.Services.CreateAsyncScope();
        var db = reopened.ServiceProvider.GetRequiredService<AuthDbContext>();
        var persisted = await db.Users.SingleAsync();
        Assert.Equal(originalId, persisted.Id);
        Assert.Equal(originalStamp, persisted.SecurityStamp);
    }

    [Fact]
    public async Task Explicit_bootstrap_never_promotes_an_existing_user()
    {
        await using var factory = new BlobApiFactory();
        using var client = factory.CreateClient();
        using var login = await factory.LoginAsync(client, administrator: false);
        login.EnsureSuccessStatusCode();
        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var account = await users.Users.SingleAsync();
        using var settings = new ConfigurationManager();
        settings["BootstrapAdmin:Email"] = account.Email;
        settings["BootstrapAdmin:Password"] = BlobApiFactory.TestPassword;
        var request = BootstrapAdmin.Read(settings);
        await Assert.ThrowsAsync<StartupConfigurationException>(() => BootstrapAdmin.EnsureAsync(scope.ServiceProvider, request));

        await using var after = factory.Services.CreateAsyncScope();
        var persisted = after.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var unchanged = await persisted.Users.SingleAsync();
        Assert.Equal(account.SecurityStamp, unchanged.SecurityStamp);
        Assert.False(await persisted.IsInRoleAsync(unchanged, Roles.Admin));
    }

    [Fact]
    public async Task Existing_partial_store_is_not_recreated_or_silently_accepted()
    {
        await using var cleanup = new BlobApiFactory();
        var path = Path.Combine(cleanup.StoragePath, "blobs.db");
        var options = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false };
        await using (var seed = new SqliteConnection(options.ToString()))
        {
            await seed.OpenAsync();
            await using var command = seed.CreateCommand();
            command.CommandText = "CREATE TABLE Blobs (Id TEXT PRIMARY KEY); INSERT INTO Blobs VALUES ('sample')";
            await command.ExecuteNonQueryAsync();
        }

        // Exercise the same schema check independently of WebApplicationFactory's host process.
        var dbOptions = new DbContextOptionsBuilder<BlobDbContext>()
            .UseSqlite(options.ToString()).Options;
        await using var db = new BlobDbContext(dbOptions);
        var failure = await Assert.ThrowsAsync<StartupConfigurationException>(() => StartupDatabase.PrepareSqliteAsync(db));
        Assert.Contains("SQLite", failure.Message);
        await using var verify = new SqliteConnection(options.ToString());
        await verify.OpenAsync();
        await using var check = verify.CreateCommand();
        check.CommandText = "SELECT Id FROM Blobs";
        Assert.Equal("sample", await check.ExecuteScalarAsync());
        check.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table'";
        Assert.Equal(1L, await check.ExecuteScalarAsync());
    }

    [Fact]
    public async Task Startup_checks_later_tables_even_when_the_blob_table_exists()
    {
        await using var folder = new BlobApiFactory();
        var path = Path.Combine(folder.StoragePath, "blobs.db");
        var options = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false };
        var dbOptions = new DbContextOptionsBuilder<BlobDbContext>()
            .UseSqlite(options.ToString()).Options;
        await using var db = new BlobDbContext(dbOptions);
        await StartupDatabase.PrepareSqliteAsync(db);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE UploadSessions RENAME TO PreviousSessions");

        var failure = await Assert.ThrowsAsync<StartupConfigurationException>(
            () => StartupDatabase.PrepareSqliteAsync(db));
        Assert.Contains("SQLite", failure.Message);
        Assert.Empty(await db.Blobs.ToListAsync());
        await using var verify = new SqliteConnection(options.ToString());
        await verify.OpenAsync();
        await using var check = verify.CreateCommand();
        check.CommandText = "SELECT name FROM sqlite_master WHERE name IN ('PreviousSessions', 'UploadSessions')";
        await using var reader = await check.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal("PreviousSessions", reader.GetString(0));
        Assert.False(await reader.ReadAsync());
    }
}
