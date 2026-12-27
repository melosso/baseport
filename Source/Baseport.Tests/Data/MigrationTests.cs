using Xunit;
using Baseport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Baseport.Tests;

public class MigrationTests
{
    private static AppDbContext Open(SqliteConnection conn)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        AppDbContext.Configure(options, conn).ConfigureWarnings(w => w.Throw(
            SqliteEventId.TableRebuildPendingWarning,
            RelationalEventId.NonTransactionalMigrationOperationWarning));
        return new AppDbContext(options.Options);
    }

    [Fact]
    public async Task FreshDatabaseHasCompleteSchema()
    {
        using var conn = new SqliteConnection("Filename=:memory:");
        conn.Open();
        await using var db = Open(conn);

        await SchemaBootstrap.ApplyAsync(db);

        Assert.NotEmpty(await db.Database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken));
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(TestContext.Current.CancellationToken));

        Assert.NotNull(await db.AppSettings.Select(s => s.AllowedOrigins).FirstOrDefaultAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SeededAdminUsernameIsRandom()
    {

        using var first = new SqliteConnection("Filename=:memory:");
        using var second = new SqliteConnection("Filename=:memory:");
        first.Open();
        second.Open();
        await using var a = Open(first);
        await using var b = Open(second);

        await SchemaBootstrap.ApplyAsync(a);
        await SchemaBootstrap.ApplyAsync(b);

        var one = (await a.UserAccounts.SingleAsync(TestContext.Current.CancellationToken)).Username;
        var two = (await b.UserAccounts.SingleAsync(TestContext.Current.CancellationToken)).Username;

        Assert.NotEqual("admin", one);
        Assert.NotEqual(one, two);

        Assert.StartsWith("admin-", one);

        Assert.Empty(AccountValidation.Validate(one, ""));
    }

    [Fact]
    public async Task SecondBootstrapChangesNothing()
    {
        using var conn = new SqliteConnection("Filename=:memory:");
        conn.Open();
        await using var db = Open(conn);

        await SchemaBootstrap.ApplyAsync(db);
        var admins = await db.UserAccounts.CountAsync(TestContext.Current.CancellationToken);
        var secret = (await db.AppSettings.FirstAsync(TestContext.Current.CancellationToken)).PreviewSecret;

        await SchemaBootstrap.ApplyAsync(db);

        Assert.Equal(admins, await db.UserAccounts.CountAsync(TestContext.Current.CancellationToken));

        Assert.Equal(secret, (await db.AppSettings.FirstAsync(TestContext.Current.CancellationToken)).PreviewSecret);
    }

    [Fact]
    public async Task UpgradeKeepsStoredAttachmentsAndRecordsTheirSize()
    {
        var ct = TestContext.Current.CancellationToken;
        using var conn = new SqliteConnection("Filename=:memory:");
        conn.Open();
        await using var db = Open(conn);
        await db.Database.MigrateAsync("20261216084708_FormEdits", ct);
        await db.Database.ExecuteSqlRawAsync("""
            PRAGMA foreign_keys = OFF;
            INSERT INTO _records (Id, TableId, JsonData, CreatedAt, UpdatedAt) VALUES ('record000001', 'table', '{}', '2026-01-01', '2026-01-01');
            INSERT INTO _form_attachments (Id, RecordId, FieldId, FormId, Name, Content) VALUES ('file00000001', 'record000001', 'field', 'form', 'a.txt', x'010203');
            """.Replace("{}", "{{}}"), ct);

        await SchemaBootstrap.ApplyAsync(db);

        var file = await db.FormAttachments.SingleAsync(ct);
        Assert.Equal([1, 2, 3], file.Content);
        Assert.Equal(3, file.Size);
        Assert.Null(file.BucketId);
    }

    [Fact]
    public async Task UpgradeUnpublishesProxyTablesOnly()
    {
        var ct = TestContext.Current.CancellationToken;
        using var conn = new SqliteConnection("Filename=:memory:");
        conn.Open();
        await using var db = Open(conn);
        await db.Database.MigrateAsync("20261226143421_ReceiptTime", ct);
        db.Tables.AddRange(
            new TableDefinition { Id = "remote", Name = "Remote", ApiName = "remote", ApiEnabled = true, IsProxy = true },
            new TableDefinition { Id = "local", Name = "Local", ApiName = "local", ApiEnabled = true });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        await SchemaBootstrap.ApplyAsync(db);

        Assert.Equal(["local"], await db.Tables.Where(t => t.ApiEnabled).Select(t => t.Id).ToListAsync(ct));
        Assert.Equal(2, await db.Tables.CountAsync(ct));
    }

    [Fact]
    public async Task NewerDatabaseIsRefused()
    {
        using var conn = new SqliteConnection("Filename=:memory:");
        conn.Open();
        await using var db = Open(conn);
        await SchemaBootstrap.ApplyAsync(db);
        await db.Database.ExecuteSqlRawAsync("INSERT INTO __EFMigrationsHistory VALUES ('29991231000000_FromTheFuture', '99.0.0')",
            TestContext.Current.CancellationToken);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => SchemaBootstrap.ApplyAsync(db));

        Assert.NotNull(StartupFailure.Describe(refused));
    }

    [Fact]
    public async Task PreMigrationDatabaseIsRefused()
    {
        using var conn = new SqliteConnection("Filename=:memory:");
        conn.Open();
        await using var db = Open(conn);

        await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => SchemaBootstrap.ApplyAsync(db));
        Assert.Contains("Delete the database file", ex.Message);
    }
}
