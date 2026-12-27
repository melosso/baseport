namespace Baseport;

// Files with password hashes or keys: only the account that runs Baseport reads them. Windows uses the directory's ACL.
public static class PrivateFiles
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public static FileStream Create(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OwnerOnly;
        return new FileStream(path, options);
    }

    public static void CreateDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, OwnerOnly | UnixFileMode.UserExecute);
    }

    public static void Restrict(string database)
    {
        // SQLite gives -wal and -shm the mode of the database file.
        if (!File.Exists(database)) Create(database).Dispose();
        if (OperatingSystem.IsWindows()) return;

        var backups = Path.Combine(Path.GetDirectoryName(database)!, "backups");
        var archives = Directory.Exists(backups) ? Directory.EnumerateFiles(backups, "baseport-*") : [];
        foreach (var file in new[] { database, database + "-wal", database + "-shm" }.Where(File.Exists).Concat(archives))
        {
            SetMode(file, OwnerOnly);
        }
    }

    public static void RestrictDirectory(string path)
    {
        if (!OperatingSystem.IsWindows()) SetMode(path, OwnerOnly | UnixFileMode.UserExecute);
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static void SetMode(string path, UnixFileMode mode)
    {
        try
        {
            if (File.GetUnixFileMode(path) != mode) File.SetUnixFileMode(path, mode);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Serilog.Log.Warning("Other users on this server may be able to read {File}: {Reason}", path, ex.Message);
        }
    }
}
