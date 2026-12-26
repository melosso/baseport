using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Baseport;

public static class MultipartRecord
{

    public static bool Oversize(HttpContext ctx) =>
        ctx.Items.TryGetValue(OversizeKey, out var flag) && flag is true;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);

    private const string OversizeKey = "baseport.oversize";

    private const string PendingKey = "baseport.pending-files";

    // JsonNode decodes escapes on first read. Throws InvalidOperationException here for half a surrogate pair, before the write path.
    internal static JsonNode? Decoded(JsonNode? node)
    {
        Read(node);
        return node;

        static void Read(JsonNode? value)
        {
            if (value is JsonObject obj) foreach (var (_, member) in obj) Read(member);
            else if (value is JsonArray array) foreach (var item in array) Read(item);
            else if (value?.GetValueKind() == JsonValueKind.String) value.GetValue<string>();
        }
    }

    public static async Task SaveFilesAsync(HttpContext ctx, JsonObject saved)
    {
        if (ctx.Items[PendingKey] is not List<(IFormFile File, string Name)> pending) return;
        ctx.Items.Remove(PendingKey);
        var kept = saved.Select(kv => kv.Value is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).ToHashSet();
        foreach (var (file, name) in pending)
            if (kept.Contains($"{ctx.Request.Scheme}://{ctx.Request.Host}/uploads/{name}"))
                await FileStore.WriteAsync(file, name, ctx.RequestAborted);
    }

    public static async Task<(JsonObject Obj, IReadOnlyList<string> Errors)> FromRequestAsync(HttpContext ctx, List<FieldDefinition> fields)
    {
        if (!ctx.Request.HasFormContentType)
        {
            try
            {
                // JsonNode otherwise delays UTF-8 decoding until a field is read.
                using var reader = new StreamReader(ctx.Request.Body, StrictUtf8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                var json = await reader.ReadToEndAsync(ctx.RequestAborted);
                var node = Decoded(JsonNode.Parse(json, documentOptions: new() { AllowDuplicateProperties = false }));
                if (node is not JsonObject record)
                    return (new JsonObject(), ["Send a JSON object."]);
                return (record, []);
            }
            catch (Exception ex) when (ex is JsonException or DecoderFallbackException or InvalidOperationException)
            {
                return (new JsonObject(), new List<string> { "Request body is not valid JSON." });
            }
        }

        IFormCollection form;
        try { form = await ctx.Request.ReadFormAsync(ctx.RequestAborted); }
        catch (Exception ex) when (ex is InvalidDataException || ex is IOException and not BadHttpRequestException && !ctx.RequestAborted.IsCancellationRequested)
        {
            return (new JsonObject(), ["Malformed form data."]);
        }
        var obj = new JsonObject();
        var errors = new List<string>();
        var pending = new List<(IFormFile File, string Name)>();
        ctx.Items[PendingKey] = pending;

        foreach (var f in fields)
        {
            var type = FieldValidation.NormalizeType(f.DataType);
            if (type == "file")
            {
                var file = form.Files[f.Name];
                if (file is null) continue;
                if (file.Length > FileStore.MaxBytes) ctx.Items[OversizeKey] = true;
                if (FileStore.Problem(file) is { } error) { errors.Add($"{f.Name}: {error}"); continue; }
                var stored = FileStore.Reserve(file);
                pending.Add((file, stored));
                obj[f.Name] = $"{ctx.Request.Scheme}://{ctx.Request.Host}/uploads/{stored}";
                continue;
            }

            if (!form.TryGetValue(f.Name, out var values) || values.Count == 0) continue;

            if (type == "multiselect")
                obj[f.Name] = new JsonArray(values.Where(v => !string.IsNullOrEmpty(v)).Select(v => (JsonNode)v!).ToArray());
            else
                obj[f.Name] = RecordEngine.CoerceText(type, values[0] ?? "");
        }
        return (obj, errors);
    }
}
