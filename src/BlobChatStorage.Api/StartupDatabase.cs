using BlobChatStorage.Api.Auth;
using BlobChatStorage.Core.Data;
using BlobChatStorage.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace BlobChatStorage.Api;

internal sealed class StartupDatabase
{
    internal static async Task PrepareAsync(IServiceProvider services, string storagePath, BootstrapAdmin? bootstrap)
    {
        var identity = services.GetRequiredService<AuthDbContext>();
        if (identity.Database.IsSqlite())
        {
            // The local profile stores each context in its own SQLite file.
            using var lease = await StorageWrites<StartupDatabase>.EnterStoreAsync(
                Path.Combine(storagePath, ".locks", "startup"), "startup", CancellationToken.None);
            await PrepareSqliteAsync(services.GetRequiredService<BlobDbContext>());
            await PrepareSqliteAsync(identity);
            await using var local = await identity.Database.BeginTransactionAsync();
            await BootstrapAdmin.EnsureAsync(services, bootstrap);
            await local.CommitAsync();
            return;
        }

        // PostgreSQL uses one pre-provisioned database. Two EnsureCreated
        // calls would skip the second model as soon as the first has tables.
        await using var transaction = await identity.Database.BeginTransactionAsync();
        await identity.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock(hashtext('BlobChatStorage'), hashtext('startup'))");
        var options = new DbContextOptionsBuilder<BlobDbContext>()
            .UseNpgsql(identity.Database.GetDbConnection()).Options;
        await using var blobs = new BlobDbContext(options);
        await using var joined = await blobs.Database.UseTransactionAsync(transaction.GetDbTransaction());

        var schema = identity.GetService<IRelationalDatabaseCreator>();
        if (!await schema.HasTablesAsync())
        {
            await schema.CreateTablesAsync();
            await blobs.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
        }
        else
        {
            await CheckShapeAsync(identity);
            await CheckShapeAsync(blobs);
        }

        await BootstrapAdmin.EnsureAsync(services, bootstrap);
        await transaction.CommitAsync();
    }

    internal static async Task PrepareSqliteAsync(DbContext db)
    {
        if (await db.Database.EnsureCreatedAsync()) return;
        await db.Database.OpenConnectionAsync();
        try { await CheckShapeAsync(db); }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    // Ask the provider to resolve every mapped table and column, without
    // reading user rows. Identifiers come only from the compiled EF model.
    private static async Task CheckShapeAsync(DbContext db)
    {
        var sql = db.GetService<ISqlGenerationHelper>();
        var statements = db.Model.GetRelationalModel().Tables.Select(table =>
        {
            var fields = table.Columns.Select(column => "t." + sql.DelimitIdentifier(column.Name));
            var name = sql.DelimitIdentifier(table.Name, table.Schema);
            return $"SELECT {string.Join(", ", fields)} FROM {name} AS t WHERE 1=0";
        });
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = string.Join(";\n", statements);
        try
        {
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.NextResultAsync()) { }
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn)
        {
            throw new StartupConfigurationException(
                "PostgreSQL requires an empty database or both current storage and Identity schemas. " +
                "Review the existing schema before restarting. No tables were changed.");
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 1)
        {
            throw new StartupConfigurationException(
                "The SQLite schema could not be verified. Back up the entire storage directory " +
                "and check the database version before restarting.");
        }
    }
}
