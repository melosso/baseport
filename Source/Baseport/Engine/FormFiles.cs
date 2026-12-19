using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

// Where a form's file field stores its uploads, and what it accepts there.
internal sealed record FilePolicy(string? BucketId, long MaxBytes, IReadOnlyList<string> Extensions);

internal static class FormFiles
{
    internal const string Database = "database";

    // Archives and SVG can carry content nobody checked. A bucket has to name them.
    private static readonly IReadOnlyList<string> Default =
        [".png", ".jpg", ".jpeg", ".gif", ".webp", ".pdf", ".txt", ".csv", ".json"];

    private static readonly IReadOnlyList<(string Extension, IReadOnlyList<string> Types)> Explicit =
        [(".svg", ["image/svg+xml"]), (".zip", ["application/zip", "application/x-zip-compressed"])];

    internal static string? StorageOf(FormContract? contract, string fieldId) =>
        contract?.Bindings.FirstOrDefault(b => b.FieldId == fieldId && b.Storage != null)?.Storage;

    // Null when the reviewed bucket is gone or public: the upload fails instead of going elsewhere.
    internal static async Task<FilePolicy?> PolicyAsync(AppDbContext db, string storage, CancellationToken ct)
    {
        if (storage == Database) return new(null, FileStore.MaxBytes, Default);
        var bucket = await db.Buckets.AsNoTracking().SingleOrDefaultAsync(b => b.Id == storage && b.IsPrivate, ct);
        return bucket is null ? null : Policy(bucket);
    }

    internal static FilePolicy Policy(Bucket bucket)
    {
        var named = BucketMethods.ContentTypes(bucket);
        return new(bucket.Id, Math.Min(bucket.MaxMegabytes * 1024L * 1024, FileStore.MaxBytes),
            [.. Default.Where(e => BucketMethods.AcceptsType(bucket, StorageEndpoints.ContentTypeFor("f" + e))),
             .. Explicit.Where(e => e.Types.Any(named.Contains)).Select(e => e.Extension)]);
    }

    internal static string? Problem(FilePolicy policy, string name, byte[] content)
    {
        if (content.LongLength > policy.MaxBytes) return $"The file exceeds the {policy.MaxBytes / 1024 / 1024} MB limit.";
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (!policy.Extensions.Contains(extension)) return $"Files of type '{extension}' are not accepted here.";
        return Matches(extension, content) ? null : "The file content does not match its type.";
    }

    private static bool Matches(string extension, ReadOnlySpan<byte> content) => extension switch
    {
        ".png" => content.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
        ".jpg" or ".jpeg" => content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]),
        ".gif" => content.StartsWith("GIF87a"u8) || content.StartsWith("GIF89a"u8),
        ".webp" => content.Length > 12 && content.StartsWith("RIFF"u8) && content[8..].StartsWith("WEBP"u8),
        ".pdf" => content.StartsWith("%PDF-"u8),
        ".zip" => content.StartsWith("PK\x03\x04"u8),
        ".json" => IsJson(content),
        _ => IsText(content)
    };

    // Windows tools still export CSV in a single-byte code page, so only binary content is refused.
    private static bool IsText(ReadOnlySpan<byte> content) =>
        content.IndexOfAnyInRange((byte)0, (byte)8) < 0 || content.StartsWith(Encoding.Unicode.Preamble);

    private static bool IsJson(ReadOnlySpan<byte> content)
    {
        var reader = new Utf8JsonReader(content.StartsWith(Encoding.UTF8.Preamble) ? content[3..] : content);
        try
        {
            while (reader.Read()) { }
            return true;
        }
        catch (JsonException) { return false; }
    }

    internal static string? SafeName(string supplied)
    {
        var name = supplied[(supplied.LastIndexOfAny(['/', '\\']) + 1)..].Trim();
        if (name.Length == 0 || name.Any(char.IsControl) || !name.IsNormalized(NormalizationForm.FormC) && !TryNormalize(ref name)) return null;
        var extension = Path.GetExtension(name);
        return name.Length <= 200 ? name : extension.Length > 20 ? null : name[..(200 - extension.Length)] + extension;
    }

    private static bool TryNormalize(ref string name)
    {
        try { name = name.Normalize(NormalizationForm.FormC); return true; }
        catch (ArgumentException) { return false; }
    }

    internal static async Task StoreAsync(FormAttachment file, byte[] content, FilePolicy? policy, List<FormAttachment> installed, CancellationToken ct)
    {
        file.Size = content.LongLength;
        file.Sha256 = Convert.ToHexStringLower(SHA256.HashData(content));
        if (policy?.BucketId is not { } bucket)
        {
            file.Content = content;
            return;
        }
        file.BucketId = bucket;
        file.ObjectKey = Ids.NewShortId(FileStore.NameLength);
        installed.Add(file);
        await FileStore.WritePrivateAsync(bucket, file.ObjectKey, content, ct);
    }

    // Only for a transaction that certainly did not commit.
    internal static void Discard(IEnumerable<FormAttachment> installed)
    {
        foreach (var file in installed)
            File.Delete(FileStore.PrivatePath(file.BucketId!, file.ObjectKey!));
    }

    internal static async Task<bool> IsBucketUsedAsync(AppDbContext db, string bucketId, CancellationToken ct) =>
        await db.FormAttachments.AnyAsync(a => a.BucketId == bucketId, ct) ||
        await db.FormConfigs.AnyAsync(f => f.LayoutJson.Contains(bucketId) || f.DraftJson != null && f.DraftJson.Contains(bucketId) ||
            f.ContractJson != null && f.ContractJson.Contains(bucketId), ct);
}
