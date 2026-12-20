using Microsoft.EntityFrameworkCore;
using System.Collections.Frozen;

namespace Baseport;

public static class FileStore
{
    private static readonly FrozenSet<string> AllowedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg", ".pdf", ".txt", ".csv", ".json", ".zip" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public const long MaxBytes = 25 * 1024 * 1024;

    public const int NameLength = 22;

    // The only uploads folder that is served statically.
    public static string Directory { get; private set; } = "";

    internal static string PrivateDirectory { get; private set; } = "";

    // A backup holds this while it copies objects its database snapshot refers to.
    internal static readonly SemaphoreSlim ReclaimGate = new(1, 1);

    internal static long CapBytes = 10240L * 1024 * 1024;

    internal static long MinFreeBytes = 1024L * 1024 * 1024;

    private static long _usedBytes;

    private static long _privateBytes;

    public static long UsedBytes => Interlocked.Read(ref _usedBytes) + Interlocked.Read(ref _privateBytes);

    internal static async Task CountPrivateAsync(AppDbContext db, CancellationToken ct = default)
    {
        var bytes = await db.FormAttachments.SumAsync(a => a.Size, ct);
        Interlocked.Exchange(ref _privateBytes, bytes);
    }

    internal static void AddedPrivate(long bytes) => Interlocked.Add(ref _privateBytes, bytes);

    public static void Initialize(string connectionString)
    {
        var source = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connectionString).DataSource;
        var dbFile = Path.GetFullPath(source == ":memory:" ? "baseport.db" : source);
        var root = Path.Combine(Path.GetDirectoryName(dbFile)!, "uploads");
        UploadLayout.Upgrade(root);
        Directory = UploadLayout.Public(root);
        PrivateDirectory = UploadLayout.Private(root);
        Recount();
        Interlocked.Exchange(ref _privateBytes, 0);
    }

    public static void Configure(AppSettings settings) => CapBytes = settings.UploadsMaxMegabytes * 1024L * 1024;

    public static void Recount() =>
        Interlocked.Exchange(ref _usedBytes, Files().Where(f => !IsPartial(f)).Sum(f => new FileInfo(f).Length));

    private static readonly System.Text.RegularExpressions.Regex BucketPattern =
        new("^[a-z0-9][a-z0-9-]{0,31}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    public static bool IsBucket(string? bucket) => bucket is not null && BucketPattern.IsMatch(bucket);

    public static async Task<(string? StoredName, string? Error)> SaveAsync(IFormFile file, CancellationToken ct = default) =>
        await SaveAsync(file, "", ct);

    public static async Task<(string? StoredName, string? Error)> SaveAsync(IFormFile file, string bucket, CancellationToken ct = default)
    {
        if (Problem(file, bucket) is { } error) return (null, error);
        var name = Reserve(file, bucket);
        await WriteAsync(file, name, ct);
        return (name, null);
    }

    public enum Refusal { Empty, TooLarge, Type, Bucket, Full }

    public sealed record Rejection(Refusal Reason, string Message);

    public static string? Problem(IFormFile file, string bucket = "") => Check(file, bucket)?.Message;

    public static Rejection? Check(IFormFile file, string bucket = "", long maxBytes = MaxBytes) =>
        CheckFile(file, bucket, maxBytes) ?? CapacityProblem(file.Length);

    internal static Rejection? CheckFile(IFormFile file, string bucket = "", long maxBytes = MaxBytes)
    {
        if (file.Length == 0) return new(Refusal.Empty, "The uploaded file is empty.");
        var limit = Math.Min(maxBytes, MaxBytes);
        if (file.Length > limit) return new(Refusal.TooLarge, $"The uploaded file exceeds the {limit / 1024 / 1024} MB limit.");
        if (bucket.Length > 0 && !IsBucket(bucket))
            return new(Refusal.Bucket, "A bucket name is 1 to 32 characters of lower-case letters, digits and hyphens.");

        var ext = Path.GetExtension(file.FileName);
        if (string.IsNullOrEmpty(ext) || !AllowedExtensions.Contains(ext)) return new(Refusal.Type, $"Files of type '{ext}' are not allowed.");

        return null;
    }

    internal static Rejection? CapacityProblem(long bytes)
    {
        if (UsedBytes + bytes > CapBytes) return new(Refusal.Full, "This instance's upload storage is full.");
        return BackupStore.FreeBytes(Directory) is { } free && free - bytes < MinFreeBytes
            ? new(Refusal.Full, "The server is low on disk space, so uploads are paused.")
            : null;
    }

    public static string Reserve(IFormFile file, string bucket = "")
    {
        var name = $"{Ids.NewShortId(NameLength)}{Path.GetExtension(file.FileName).ToLowerInvariant()}";
        return bucket.Length == 0 ? name : $"{bucket}/{name}";
    }

    public static async Task WriteAsync(IFormFile file, string storedName, CancellationToken ct = default)
    {
        var path = Resolve(storedName) ?? throw new ArgumentException("Not a stored file name.", nameof(storedName));
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var partial = path + PartialSuffix;
        try
        {
            await using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await file.CopyToAsync(stream, ct);
            File.Move(partial, path, overwrite: false);
        }
        catch
        {
            File.Delete(partial);
            throw;
        }
        Interlocked.Add(ref _usedBytes, file.Length);
    }

    public static void Delete(string storedName)
    {
        if (Resolve(storedName) is not { } path || !File.Exists(path)) return;
        var length = new FileInfo(path).Length;
        File.Delete(path);
        Interlocked.Add(ref _usedBytes, -length);
    }

    public const string PartialSuffix = ".partial";

    public static readonly TimeSpan Grace = TimeSpan.FromHours(1);

    public static string? Resolve(string storedName)
    {
        if (string.IsNullOrWhiteSpace(storedName) || storedName.EndsWith(PartialSuffix, StringComparison.OrdinalIgnoreCase)) return null;

        var parts = storedName.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1) return Path.Combine(Directory, Path.GetFileName(parts[0]));
        if (parts.Length != 2 || !IsBucket(parts[0])) return null;
        return Path.Combine(Directory, parts[0], Path.GetFileName(parts[1]));
    }

    internal static string PrivatePath(string bucketId, string objectKey) =>
        IsKey(bucketId, 12) && IsKey(objectKey, NameLength)
            ? Path.Combine(PrivateDirectory, bucketId, objectKey)
            : throw new ArgumentException("Not a private object.", nameof(objectKey));

    private static bool IsKey(string value, int length) =>
        value.Length == length && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    internal static async Task WritePrivateAsync(string bucketId, string objectKey, byte[] content, CancellationToken ct)
    {
        var path = PrivatePath(bucketId, objectKey);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var partial = path + PartialSuffix;
        try
        {
            await using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await stream.WriteAsync(content, ct);
                stream.Flush(flushToDisk: true);
            }
            File.Move(partial, path, overwrite: false);
        }
        catch
        {
            File.Delete(partial);
            throw;
        }
    }

    // Objects are installed before their transaction commits. Anything without a row belongs to a
    // failed write, a replaced file or a deleted record. Grace covers writes still in progress.
    internal static async Task<int> ReclaimPrivateAsync(AppDbContext db, TimeSpan grace, CancellationToken ct = default)
    {
        if (!System.IO.Directory.Exists(PrivateDirectory) || !await ReclaimGate.WaitAsync(0, ct)) return 0;
        try
        {
            var cutoff = DateTime.UtcNow - grace;
            var stale = System.IO.Directory.EnumerateFiles(PrivateDirectory, "*", SearchOption.AllDirectories)
                .Where(f => File.GetLastWriteTimeUtc(f) <= cutoff).ToList();
            if (stale.Count == 0) return 0;
            var live = (await db.FormAttachments.Where(a => a.ObjectKey != null)
                .Select(a => a.BucketId + "/" + a.ObjectKey).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
            var removed = 0;
            foreach (var path in stale)
            {
                if (live.Contains(Path.GetRelativePath(PrivateDirectory, path).Replace(Path.DirectorySeparatorChar, '/'))) continue;
                File.Delete(path);
                removed++;
            }
            return removed;
        }
        finally
        {
            ReclaimGate.Release();
        }
    }

    public static IEnumerable<string> AllStoredNames() =>
        Files().Where(f => !IsPartial(f)).Select(f => Path.GetRelativePath(Directory, f).Replace(Path.DirectorySeparatorChar, '/'));

    public static IReadOnlyList<string> SweepCandidates(DateTime nowUtc) =>
        System.IO.Directory.Exists(Directory)
            ? System.IO.Directory.EnumerateFiles(Directory)
                .Where(f => !IsPartial(f) && File.GetLastWriteTimeUtc(f) <= nowUtc - Grace)
                .Select(f => Path.GetFileName(f))
                .ToList()
            : [];

    public static int DeleteStalePartials(DateTime nowUtc)
    {
        var deleted = 0;
        foreach (var path in Files().Where(f => IsPartial(f) && File.GetLastWriteTimeUtc(f) <= nowUtc - Grace))
        {
            File.Delete(path);
            deleted++;
        }
        return deleted;
    }

    private static bool IsPartial(string path) => path.EndsWith(PartialSuffix, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> Files() =>
        System.IO.Directory.Exists(Directory)
            ? System.IO.Directory.EnumerateFiles(Directory, "*", SearchOption.AllDirectories)
            : [];
}
