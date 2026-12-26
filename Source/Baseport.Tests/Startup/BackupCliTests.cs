using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

public sealed class BackupCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("baseport-backup-cli-").FullName;

    private string Connection => $"Data Source={Path.Combine(_dir, "custom.db")};Pooling=False";

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task BackupReportsMissingDatabase()
    {
        var code = await BackupCli.RunAsync(Connection, new StringWriter());

        Assert.Equal(BackupCli.NoDatabase, code);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dir));
    }

    [Fact]
    public async Task BackupOfUnmigratedDatabaseRestores()
    {
        var ct = TestContext.Current.CancellationToken;
        await using (var db = AppDbContext.Open(Connection))
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE marker (value TEXT)", ct);
            await db.Database.ExecuteSqlRawAsync("INSERT INTO marker VALUES ('before')", ct);
        }
        var output = new StringWriter();

        Assert.Equal(0, await BackupCli.RunAsync(Connection, output));

        var archive = output.ToString().Trim()["Backup created: ".Length..];
        await using (var db = AppDbContext.Open(Connection))
            await db.Database.ExecuteSqlRawAsync("UPDATE marker SET value = 'after'", ct);
        var restored = await RestoreCli.RunAsync(DataPaths.For(Path.Combine(_dir, "custom.db")), archive, yes: true, TextReader.Null, new StringWriter());
        Assert.Equal(0, restored);
        await using var after = AppDbContext.Open(Connection);
        Assert.Equal("before", await after.Database.SqlQueryRaw<string>("SELECT value AS Value FROM marker").SingleAsync(ct));
    }

    [Fact]
    public async Task BackupKeepsOlderArchives()
    {
        await using (var db = AppDbContext.Open(Connection))
            await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

        for (var i = 0; i < 7; i++) Assert.Equal(0, await BackupCli.RunAsync(Connection, TextWriter.Null));

        Assert.Equal(7, BackupStore.List(Path.Combine(_dir, "backups")).Count);
    }
}
