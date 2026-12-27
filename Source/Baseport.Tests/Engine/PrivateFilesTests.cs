using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

public sealed class PrivateFilesTests : IDisposable
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode Everyone = OwnerOnly | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    private readonly string _dir = Directory.CreateTempSubdirectory("baseport-private-").FullName;

    private string Database => Path.Combine(_dir, "baseport.db");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task NewDatabaseIsOwnerOnly()
    {
        if (OperatingSystem.IsWindows()) return;

        PrivateFiles.Restrict(Database);
        await using var db = AppDbContext.Open($"Data Source={Database};Pooling=False");
        await SchemaBootstrap.ApplyAsync(db);
        await db.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await db.Database.ExecuteSqlRawAsync("UPDATE _settings SET BackupRetention = 6", TestContext.Current.CancellationToken);

        foreach (var file in new[] { Database, Database + "-wal", Database + "-shm" })
            Assert.Equal(OwnerOnly, File.GetUnixFileMode(file));
    }

    [Fact]
    public void ExistingLogDirectoryBecomesOwnerOnly()
    {
        if (OperatingSystem.IsWindows()) return;
        var log = Directory.CreateDirectory(Path.Combine(_dir, "log"), Everyone | UnixFileMode.UserExecute | UnixFileMode.OtherExecute).FullName;

        PrivateFiles.RestrictDirectory(log);

        Assert.Equal(OwnerOnly | UnixFileMode.UserExecute, File.GetUnixFileMode(log));
    }

    [Fact]
    public void ExistingFilesBecomeOwnerOnly()
    {
        if (OperatingSystem.IsWindows()) return;
        var archive = Path.Combine(_dir, "backups", "baseport-old.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
        foreach (var file in new[] { Database, archive })
        {
            File.WriteAllText(file, "data");
            File.SetUnixFileMode(file, Everyone);
        }

        PrivateFiles.Restrict(Database);

        Assert.Equal(OwnerOnly, File.GetUnixFileMode(Database));
        Assert.Equal(OwnerOnly, File.GetUnixFileMode(archive));
        Assert.Equal("data", File.ReadAllText(Database));
    }

    [Fact]
    public async Task BackupAndRestoredSecretsAreOwnerOnly()
    {
        if (OperatingSystem.IsWindows()) return;
        var ct = TestContext.Current.CancellationToken;
        await using (var db = AppDbContext.Open($"Data Source={Database};Pooling=False"))
            await db.Database.EnsureCreatedAsync(ct);
        foreach (var name in new[] { "keys/key.xml", "baseport.key" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_dir, name))!);
            await File.WriteAllTextAsync(Path.Combine(_dir, name), "secret", ct);
        }
        var output = new StringWriter();
        Assert.Equal(0, await BackupCli.RunAsync($"Data Source={Database};Pooling=False", output));
        var archive = output.ToString().Trim()["Backup created: ".Length..];

        Assert.Equal(0, await RestoreCli.RunAsync(DataPaths.For(Database), archive, yes: true, TextReader.Null, TextWriter.Null));

        foreach (var file in new[] { archive, Database, Path.Combine(_dir, "keys/key.xml"), Path.Combine(_dir, "baseport.key") })
            Assert.Equal(OwnerOnly, File.GetUnixFileMode(file));
        var aside = Assert.Single(Directory.EnumerateDirectories(_dir, "restore-previous-*"));
        Assert.Equal(OwnerOnly | UnixFileMode.UserExecute, File.GetUnixFileMode(aside));
    }
}
