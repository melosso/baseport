using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Baseport;

// Each record and file tool calls the REST route itself, so one set of checks decides both.
public static class McpTools
{
    public const int MaxFileBytes = 1024 * 1024;

    private const string Records = "/api/v1/{apiName}/records";
    private const string OneRecord = "/api/v1/{apiName}/records/{rid}";
    private const string Bucket = "/api/v1/files/{bucket}";
    private const string OneFile = "/api/v1/files/{bucket}/{name}";

    private const string TableHelp = "API name of the table, from list_tables.";
    private const string EtagHelp = "The etag from get_record. The write is refused if the record changed since.";
    private const string BucketHelp = "Bucket name, from list_buckets.";

    [McpServerTool(Name = "list_tables", ReadOnly = true, OpenWorld = false)]
    [Description("List the published tables and the methods this token may use on each.")]
    public static async Task<CallToolResult> ListTablesAsync(IHttpContextAccessor http, AppDbContext db, CancellationToken ct)
    {
        var (caller, problem) = await CatalogCallerAsync(http.HttpContext!, db);
        if (problem is not null) return problem;

        var tables = await db.Tables.AsNoTracking().Where(t => t.ApiEnabled && !t.IsProxy).OrderBy(t => t.ApiName).ToListAsync(ct);
        return Json(new JsonArray([.. tables.Where(t => Methods(t, caller!).Count > 0).Select(t => Summary(t, caller!))]));
    }

    [McpServerTool(Name = "describe_table", ReadOnly = true, OpenWorld = false)]
    [Description("Get the JSON Schema of a table's records, its documentation, and the table each reference field links to. A restricted field is left out of records this token may not read it in.")]
    public static async Task<CallToolResult> DescribeTableAsync(IHttpContextAccessor http, AppDbContext db,
        [Description(TableHelp)] string table, CancellationToken ct)
    {
        var (caller, problem) = await CatalogCallerAsync(http.HttpContext!, db);
        if (problem is not null) return problem;

        var found = await db.Tables.AsNoTracking().Include(t => t.Fields)
            .FirstOrDefaultAsync(t => t.ApiName == table && t.ApiEnabled && !t.IsProxy, ct);
        if (found is null || Methods(found, caller!).Count == 0) return Error("Table not found. Call list_tables for the names.");

        found.Fields = [.. found.Fields.OrderBy(f => f.Position).ThenBy(f => f.Id)];
        var result = Summary(found, caller!);
        result["schema"] = OpenApiSpec.TableSchema(found);
        result["restricted"] = Strings(found.Fields.Where(f => !string.IsNullOrWhiteSpace(f.ReadRule)).Select(f => f.Name));
        result["references"] = new JsonObject((await ApiLinks.RelationsAsync(db, found.Fields, ct))
            .Select(r => KeyValuePair.Create(r.Field.Name, (JsonNode?)r.Target.ApiName)));
        return Json(result);
    }

    [McpServerTool(Name = "list_records", ReadOnly = true, OpenWorld = false)]
    [Description("List, search and filter records, newest first. Pass nextCursor from the result as cursor for the next page.")]
    public static Task<CallToolResult> ListRecordsAsync(IHttpContextAccessor http,
        [Description(TableHelp)] string table,
        [Description("Text to search for in all fields.")] string? search = null,
        [Description("Exact matches, each written as field:value. A record must match all of them.")] string[]? filter = null,
        [Description("Field to sort by. Cannot be combined with cursor: use page.")] string? sort = null,
        [Description("asc or desc. Applies to sort.")] string? order = null,
        [Description("Records per page, 1 to 200.")] int pageSize = 50,
        [Description("nextCursor from the previous page.")] string? cursor = null,
        [Description("Page number, for a sorted list.")] int page = 1,
        [Description("Reference fields to embed under expanded, separated by commas.")] string? expand = null,
        CancellationToken ct = default)
    {
        List<KeyValuePair<string, string?>> query =
        [
            new("q", search), new("sort", sort), new("order", order), new("cursor", cursor), new("expand", expand),
            new("page", page.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("pageSize", pageSize.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            .. (filter ?? []).Select(f => KeyValuePair.Create("filter", (string?)f))
        ];
        return SendAsync(http, "GET", Records, ct, table, query: query);
    }

    [McpServerTool(Name = "get_record", ReadOnly = true, OpenWorld = false)]
    [Description("Read one record and its etag.")]
    public static Task<CallToolResult> GetRecordAsync(IHttpContextAccessor http,
        [Description(TableHelp)] string table,
        [Description("Record id.")] string id,
        [Description("Reference fields to embed under expanded, separated by commas. Omit it to get an etag for a write.")] string? expand = null,
        CancellationToken ct = default) =>
        SendAsync(http, "GET", OneRecord, ct, table, id, query: [new("expand", expand)]);

    [McpServerTool(Name = "create_record", Destructive = false, OpenWorld = false)]
    [Description("Create one record. Calling it twice creates two records.")]
    public static Task<CallToolResult> CreateRecordAsync(IHttpContextAccessor http,
        [Description(TableHelp)] string table,
        [Description("Field names and values, as describe_table defines them.")] JsonObject values,
        CancellationToken ct = default) =>
        SendAsync(http, "POST", Records, ct, table, body: values);

    [McpServerTool(Name = "update_record", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Change the given fields of one record. Other fields keep their value.")]
    public static Task<CallToolResult> UpdateRecordAsync(IHttpContextAccessor http,
        [Description(TableHelp)] string table,
        [Description("Record id.")] string id,
        [Description("Only the fields to change.")] JsonObject values,
        [Description(EtagHelp)] string? etag = null,
        CancellationToken ct = default) =>
        SendAsync(http, "PATCH", OneRecord, ct, table, id, values, etag);

    [McpServerTool(Name = "replace_record", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Replace one record. Fields left out are cleared, so prefer update_record.")]
    public static Task<CallToolResult> ReplaceRecordAsync(IHttpContextAccessor http,
        [Description(TableHelp)] string table,
        [Description("Record id.")] string id,
        [Description("The complete record.")] JsonObject values,
        [Description(EtagHelp)] string? etag = null,
        CancellationToken ct = default) =>
        SendAsync(http, "PUT", OneRecord, ct, table, id, values, etag);

    [McpServerTool(Name = "delete_record", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Delete one record. This cannot be undone.")]
    public static Task<CallToolResult> DeleteRecordAsync(IHttpContextAccessor http,
        [Description(TableHelp)] string table,
        [Description("Record id.")] string id,
        [Description(EtagHelp)] string? etag = null,
        CancellationToken ct = default) =>
        SendAsync(http, "DELETE", OneRecord, ct, table, id, etag: etag);

    [McpServerTool(Name = "run_transaction", Destructive = true, OpenWorld = false)]
    [Description("Create, update and delete up to 128 records in one call, across tables.")]
    public static Task<CallToolResult> RunTransactionAsync(IHttpContextAccessor http,
        [Description("Operations in order. op is create, update or delete. apiName is the table. update and delete need recordId. create and update need value.")] IReadOnlyList<TransactionOp> operations,
        [Description("True undoes everything after an error. False keeps the operations before it.")] bool atomic = true,
        CancellationToken ct = default) =>
        SendAsync(http, "POST", "/api/transaction/v1/execute", ct, tables: string.Join(", ", operations.Select(o => o.ApiName).Distinct()),
            body: JsonSerializer.SerializeToNode(new TransactionRequest(operations, atomic)));

    [McpServerTool(Name = "list_buckets", ReadOnly = true, OpenWorld = false)]
    [Description("List the file buckets, their limits and the methods this token may use on each.")]
    public static async Task<CallToolResult> ListBucketsAsync(IHttpContextAccessor http, AppDbContext db, CancellationToken ct)
    {
        var (caller, problem) = await CatalogCallerAsync(http.HttpContext!, db);
        if (problem is not null) return problem;

        var jwt = ApiAuth.ViaJwt(http.HttpContext!);
        var buckets = await db.Buckets.AsNoTracking().Where(b => b.ApiEnabled && !b.IsPrivate && (!jwt || b.AllowJwt)).OrderBy(b => b.Name).ToListAsync(ct);
        return Json(new JsonArray([.. buckets
            .Select(b => (Bucket: b, Methods: BucketMethods.All.Where(m => BucketMethods.Allows(b, caller!, m)).ToList()))
            .Where(x => x.Methods.Count > 0)
            .Select(x => new JsonObject
            {
                ["name"] = x.Bucket.Name,
                ["description"] = x.Bucket.Description,
                ["methods"] = Strings(x.Methods),
                ["maxMegabytes"] = x.Bucket.MaxMegabytes,
                ["contentTypes"] = Strings(BucketMethods.ContentTypes(x.Bucket))
            })]));
    }

    [McpServerTool(Name = "upload_file", Destructive = false, OpenWorld = false)]
    [Description("Store a file of up to 2.9 MB. The returned url works for anyone who has it.")]
    public static async Task<CallToolResult> UploadFileAsync(IHttpContextAccessor http,
        [Description(BucketHelp)] string bucket,
        [Description("File name with its extension. Only the extension is kept.")] string fileName,
        [Description("File content in base64.")] string contentBase64,
        CancellationToken ct = default)
    {
        byte[] bytes;
        try { bytes = Convert.FromBase64String(contentBase64); }
        catch (FormatException) { return Error("contentBase64 is not valid base64."); }

        using var form = new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", fileName } };
        return await SendAsync(http, "POST", Bucket, ct, bucket, content: form);
    }

    [McpServerTool(Name = "get_file", ReadOnly = true, OpenWorld = false)]
    [Description("Read a stored file of up to 1 MB.")]
    public static Task<CallToolResult> GetFileAsync(IHttpContextAccessor http,
        [Description(BucketHelp)] string bucket,
        [Description("Stored file name, as upload_file returned it.")] string name,
        CancellationToken ct = default) =>
        SendAsync(http, "GET", OneFile, ct, bucket, name);

    [McpServerTool(Name = "delete_file", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Delete a stored file. Records that link to it are not changed.")]
    public static Task<CallToolResult> DeleteFileAsync(IHttpContextAccessor http,
        [Description(BucketHelp)] string bucket,
        [Description("Stored file name, as upload_file returned it.")] string name,
        CancellationToken ct = default) =>
        SendAsync(http, "DELETE", OneFile, ct, bucket, name);

    // The reader is a model, not a browser: escaped text costs tokens and hides words.
    private static readonly JsonSerializerOptions Readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private sealed record HasBody(bool CanHaveBody) : IHttpRequestBodyDetectionFeature;

    private static async Task<CallToolResult> SendAsync(IHttpContextAccessor http, string method, string pattern, CancellationToken ct,
        string? owner = null, string? item = null, JsonNode? body = null, string? etag = null,
        IEnumerable<KeyValuePair<string, string?>>? query = null, HttpContent? content = null, string? tables = null)
    {
        var outer = http.HttpContext!;
        var route = outer.RequestServices.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == pattern && e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Contains(method));

        await using var scope = outer.RequestServices.CreateAsyncScope();
        var ctx = new DefaultHttpContext { RequestServices = scope.ServiceProvider, RequestAborted = ct };
        var request = ctx.Request;
        var path = pattern;
        foreach (var (parameter, value) in route.RoutePattern.Parameters.Zip([owner, item]))
        {
            request.RouteValues[parameter.Name] = value;
            path = path.Replace("{" + parameter.Name + "}", value, StringComparison.Ordinal);
        }
        request.Method = method;
        request.Scheme = outer.Request.Scheme;
        request.Host = outer.Request.Host;
        request.Path = path;
        request.QueryString = QueryString.Create((query ?? []).Where(p => !string.IsNullOrEmpty(p.Value)));
        request.Headers.Authorization = outer.Request.Headers.Authorization;
        if (!string.IsNullOrEmpty(etag)) request.Headers.IfMatch = $"\"{etag.Trim('"')}\"";
        if (pattern == OneFile && method == "GET") request.Headers.Range = $"bytes=0-{MaxFileBytes - 1}";
        ctx.Connection.RemoteIpAddress = outer.Connection.RemoteIpAddress;

        content ??= body is null ? null : new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        if (content is not null)
        {
            ctx.Features.Set<IHttpRequestBodyDetectionFeature>(new HasBody(true));
            request.ContentType = content.Headers.ContentType!.ToString();
            request.ContentLength = content.Headers.ContentLength;
            request.Body = await content.ReadAsStreamAsync(ct);
        }

        using var output = new MemoryStream();
        ctx.Response.Body = output;
        try
        {
            await route.RequestDelegate!(ctx);
            await ctx.Response.CompleteAsync();
        }
        catch (BadHttpRequestException bad)
        {
            ctx.Response.StatusCode = bad.StatusCode;
            return Error(bad.Message);
        }
        finally
        {
            if (method != "GET") AuditLogMiddleware.Note(outer, $"{method} {path} ({ctx.Response.StatusCode})", ctx.Response.StatusCode, tables ?? owner);
        }

        if (ctx.Response.StatusCode >= 400) return Error(Encoding.UTF8.GetString(output.ToArray()));
        if (pattern == OneFile && method == "GET") return FileContent(ctx, output.ToArray());

        var reply = JsonNode.Parse(output.ToArray())!;
        return Json(ctx.Response.Headers.ETag.ToString() is { Length: > 0 } tag ? new JsonObject { ["etag"] = tag.Trim('"'), ["record"] = reply } : reply);
    }

    private static CallToolResult FileContent(HttpContext ctx, byte[] bytes)
    {
        if (ctx.Response.GetTypedHeaders().ContentRange?.Length > MaxFileBytes)
            return Error($"The file is larger than {MaxFileBytes / 1024} KB. Download it from {ctx.Request.Scheme}://{ctx.Request.Host}{ctx.Request.Path} with the same bearer token.");

        var type = ctx.Response.ContentType!.Split(';')[0];
        ContentBlock block = type switch
        {
            "image/png" or "image/jpeg" or "image/gif" or "image/webp" => ImageContentBlock.FromBytes(bytes, type),
            "application/json" or "application/xml" => new TextContentBlock { Text = Encoding.UTF8.GetString(bytes) },
            _ when type.StartsWith("text/", StringComparison.Ordinal) => new TextContentBlock { Text = Encoding.UTF8.GetString(bytes) },
            _ => new EmbeddedResourceBlock { Resource = BlobResourceContents.FromBytes(bytes, ctx.Request.Path, type) }
        };
        return new CallToolResult { Content = [block] };
    }

    // The endpoint already refused anonymous callers. An end user learns the tables only from a published document.
    private static async Task<(UserAccount? Caller, CallToolResult? Problem)> CatalogCallerAsync(HttpContext ctx, AppDbContext db)
    {
        if (await ApiAuth.ResolveAsync(db, ctx) is not { } caller) return (null, Error("Missing or invalid bearer token."));
        if (ApiAuth.ViaJwt(ctx) && await db.SettingsAsync() is not { OpenApiEnabled: true })
            return (null, Error("This server does not publish its tables to signed-in users."));
        return (caller, null);
    }

    private static List<string> Methods(TableDefinition table, UserAccount caller) =>
        [.. ApiMethods.All.Where(m => ApiMethods.Allows(table, caller, m))];

    private static JsonObject Summary(TableDefinition table, UserAccount caller) => new()
    {
        ["table"] = table.ApiName,
        ["title"] = OpenApiSpec.DisplayName(table),
        ["documentation"] = OpenApiSpec.Documentation(table),
        ["methods"] = Strings(Methods(table, caller))
    };

    private static JsonArray Strings(IEnumerable<string> values) => new([.. values.Select(v => JsonValue.Create(v))]);

    private static CallToolResult Json(JsonNode node) => new() { Content = [new TextContentBlock { Text = node.ToJsonString(Readable) }] };

    internal static CallToolResult Error(string message) => new() { IsError = true, Content = [new TextContentBlock { Text = message }] };
}
