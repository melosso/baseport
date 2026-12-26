using Microsoft.Data.Sqlite;

namespace Baseport;

public static class BackupCli
{
    public const int NoDatabase = 2;

    // Reads no settings: the installer runs this with a new binary on a database it has not migrated yet.
    public static async Task<int> RunAsync(string connectionString, TextWriter output)
    {
        var source = Path.GetFullPath(new SqliteConnectionStringBuilder(connectionString).DataSource);
        if (!File.Exists(source))
        {
            output.WriteLine($"No database at {source}, nothing to back up.");
            return NoDatabase;
        }

        await using var db = AppDbContext.Open(connectionString);
        var dir = BackupStore.Dir(db);
        try
        {
            var name = await BackupStore.CreateAsync(dir, db, retention: int.MaxValue);
            output.WriteLine($"Backup created: {Path.Combine(dir, name)}");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or SqliteException or BackupIntegrityException)
        {
            output.WriteLine($"Backup failed: {ex.Message}");
            return 1;
        }
    }
}
