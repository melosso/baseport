using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.Features;

namespace Baseport;

internal sealed record SubmissionRequest(string Revision, JsonObject Parent, JsonObject Children,
    IReadOnlyList<SubmissionRequest.Upload> Files, string KeyHash, string Digest)
{
    internal sealed record Upload(string Field, string Name, byte[] Content);

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static bool RandomId(string? value) =>
        Guid.TryParseExact(value, "D", out var id) && id.Version == 4 && id.Variant is >= 8 and <= 11;

    internal static async Task<(SubmissionRequest? Request, IResult? Error)> ReadAsync(
        HttpContext ctx, FormEndpoints.PublishedForm published, CancellationToken ct, string? recordId = null)
    {
        var (caller, formId) = (published.Caller, published.Scope);
        (SubmissionRequest?, IResult) Bad(string message) => (null, ApiProblems.Write(ctx, ApiProblem.BadRequest, message));
        var key = ctx.Request.Headers["Idempotency-Key"].ToString();
        var session = ctx.Request.Headers["X-Form-Session"].ToString();
        if (!RandomId(key) || caller.Id is null && !RandomId(session))
            return Bad("Send a random UUID v4 as Idempotency-Key and, for public forms, X-Form-Session.");
        var keyHash = Hash(JsonSerializer.SerializeToUtf8Bytes(new
        {
            formId,
            operation = recordId == null ? "submit" : "update:" + recordId,
            caller.Id,
            caller.Scope,
            session = caller.Id is null ? Guid.Parse(session) : (Guid?)null,
            key = Guid.Parse(key)
        }));

        const string shape = "Provide publishedRevision, parent values and child rows grouped by component ID.";
        var limit = BodyLimits.TransactionBytes + (ctx.Request.HasFormContentType ? FileStore.MaxBytes + BodyLimits.FormDefinitionBytes : 0);
        if (ctx.Request.ContentLength > limit) return TooLarge(ctx);
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
            feature.MaxRequestBodySize = limit;
        var files = new List<Upload>();
        JsonObject? root;
        var options = new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false };
        try
        {
            if (ctx.Request.HasFormContentType)
            {
                var form = await ctx.Request.ReadFormAsync(ct);
                if (form.Count != 1 || form["document"].Count != 1) return Bad("Send one document part.");
                var json = form["document"].ToString();
                if (Encoding.UTF8.GetByteCount(json) > BodyLimits.TransactionBytes) return TooLarge(ctx);
                root = MultipartRecord.Decoded(JsonNode.Parse(json, documentOptions: options)) as JsonObject;
                if (form.Files.Sum(f => f.Length) > FileStore.MaxBytes) return TooLarge(ctx);
                foreach (var file in form.Files.OrderBy(f => f.Name, StringComparer.Ordinal))
                {
                    if (files.Any(f => f.Field == file.Name)) return Bad("Send only one file per input.");
                    if (FileStore.CheckFile(file) is { } problem) return Bad(problem.Message);
                    if (FormFiles.SafeName(file.FileName) is not { } name) return Bad("Rename the file and try again.");
                    var bytes = new byte[file.Length];
                    await using var stream = file.OpenReadStream();
                    await stream.ReadExactlyAsync(bytes, ct);
                    files.Add(new(file.Name, name, bytes));
                }
            }
            else
            {
                if (!ctx.Request.HasJsonContentType()) return (null, ApiProblems.Write(ctx, ApiProblem.UnsupportedMediaType, shape));
                root = MultipartRecord.Decoded(await JsonNode.ParseAsync(ctx.Request.Body, documentOptions: options, cancellationToken: ct)) as JsonObject;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return Bad(shape); }
        catch (IOException ex) when (ex is not BadHttpRequestException && !ct.IsCancellationRequested)
        {
            return Bad("The upload was interrupted. Retry with the complete submission.");
        }
        catch (InvalidDataException) { return Bad("Check the multipart document and attachments."); }

        if (root is not { Count: 3 } || root["publishedRevision"] is not JsonValue v || !v.TryGetValue<string>(out var revision)
            || root["parent"] is not JsonObject parent || root["children"] is not JsonObject children) return Bad(shape);
        var count = 1;
        foreach (var (_, group) in children)
        {
            if (group is not JsonArray rows || rows.Any(row => row is not JsonObject)) return Bad(shape);
            count += rows.Count;
            if (count > RecordTransactions.MaxOperations) return Bad($"Submit at most {RecordTransactions.MaxOperations - 1} child rows.");
        }

        foreach (var file in files)
            switch (await FileScanner.ScanAsync(file.Content, ct))
            {
                case FileScanner.Verdict.Infected:
                    return (null, ApiProblems.Write(ctx, ApiProblem.Unprocessable, "The file was refused by the malware scanner.",
                        ["The file was refused by the malware scanner."], [file.Field]));
                case FileScanner.Verdict.Unavailable:
                    return (null, ApiProblems.Write(ctx, ApiProblem.ServiceUnavailable, "Files cannot be checked right now. Try again later."));
            }

        JsonNode? document = recordId == null ? Canonical(root) : new JsonArray(ctx.Request.Headers.IfMatch.ToString(), Canonical(root));
        if (published.Placement is { } placement) document = new JsonArray(placement.ReleaseId, document);
        if (published.Placement?.Selected is { } selected) document = new JsonArray(selected, document);
        // The retry key stays out of storage so a digest cannot be used to guess a password input offline.
        var digest = Convert.ToHexString(HMACSHA256.HashData(Guid.Parse(key).ToByteArray(), JsonSerializer.SerializeToUtf8Bytes(new
        {
            document = ctx.Request.Headers[OrderPricing.Header].ToString() is { Length: > 0 } quote ? new JsonArray(quote, document) : document,
            files = files.Select(f => new { f.Field, f.Name, hash = Hash(f.Content) })
        })));
        return (new(revision, parent, children, files, keyHash, digest), null);
    }

    private static (SubmissionRequest?, IResult) TooLarge(HttpContext ctx) =>
        (null, ApiProblems.Write(ctx, ApiProblem.TooLarge, "The submission exceeds the size limit."));

    private static JsonNode? Canonical(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject(obj.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => KeyValuePair.Create(p.Key, Canonical(p.Value)))),
        JsonArray array => new JsonArray(array.Select(Canonical).ToArray()),
        _ => node?.DeepClone()
    };
}
