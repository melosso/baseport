namespace Baseport;

// Version 2 splits uploads/ into public/, the only folder served statically, and private/.
internal static class UploadLayout
{
    internal const int Version = 2;

    // Both names start with a dot, so neither can be a bucket or a stored file.
    private const string Marker = ".layout-2";
    private const string Staged = ".legacy";

    internal static string Public(string root) => Path.Combine(root, "public");
    internal static string Private(string root) => Path.Combine(root, "private");

    internal static bool IsCurrent(string root) =>
        Directory.Exists(Path.Combine(root, Marker)) && !Directory.Exists(Path.Combine(root, Staged));

    // Archives record the version they hold. Guessing it from folder names could publish private files.
    internal static string? EntryProblem(int version, string entry)
    {
        if (version is < 1 or > Version) return "The archive uses an upload layout this version does not know.";
        if (!entry.StartsWith("uploads/", StringComparison.Ordinal)) return null;
        var valid = version == 1
            ? !entry.StartsWith("uploads/.", StringComparison.Ordinal)
            : entry.StartsWith("uploads/public/", StringComparison.Ordinal) || entry.StartsWith("uploads/private/", StringComparison.Ordinal);
        return valid ? null : $"The archive entry {entry} does not fit its upload layout.";
    }

    internal static void Adopt(string root, int version)
    {
        if (!Directory.Exists(root)) return;
        if (version == Version) Directory.CreateDirectory(Path.Combine(root, Marker));
        Upgrade(root);
    }

    // Every step is a rename inside the root and can be repeated after a crash. The marker is written
    // before the final rename: without it a legacy bucket named "public" looks like the new layout.
    internal static void Upgrade(string root)
    {
        var staged = Path.Combine(root, Staged);
        var marker = Path.Combine(root, Marker);
        Directory.CreateDirectory(root);
        if (!Directory.Exists(marker))
        {
            Directory.CreateDirectory(staged);
            foreach (var path in Directory.EnumerateFileSystemEntries(root).Where(p => p != staged).ToList())
            {
                var target = Path.Combine(staged, Path.GetFileName(path));
                if (Directory.Exists(path)) Directory.Move(path, target);
                else File.Move(path, target, overwrite: false);
            }
            Directory.CreateDirectory(marker);
        }
        if (Directory.Exists(staged)) Directory.Move(staged, Public(root));
        Directory.CreateDirectory(Public(root));
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(Private(root));
        else Directory.CreateDirectory(Private(root), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
