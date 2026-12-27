using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace Baseport;

public static class PublicApiEndpoints
{
    public static void MapPublicApiEndpoints(this WebApplication app)
    {

        app.MapGet("/api/openapi.json", async (AppDbContext db, HttpContext ctx) =>
        {
            var settings = await db.SettingsAsync() ?? new AppSettings();
            if (!settings.OpenApiEnabled) return Results.NotFound();

            if (ApiHttp.AcceptGate(ctx) is { } unacceptable) return unacceptable;
            var version = OpenApiCache.CurrentVersion;
            var document = OpenApiCache.Get(version);
            if (document is null)
            {
                var tables = await db.Tables.Include(t => t.Fields).ToListAsync(ctx.RequestAborted);
                var providers = await OidcEndpoints.OfferedAsync(db, console: false);
                var buckets = await db.Buckets.AsNoTracking().ToListAsync(ctx.RequestAborted);
                var json = OpenApiSpec.BuildDocument(new DocumentInputs(tables, settings, CliHelp.Version, providers, buckets)).ToJsonString();
                document = OpenApiCache.Set(version, json);
            }

            ctx.Response.Headers.ETag = document.ETag;
            ctx.Response.Headers.CacheControl = "no-cache";
            ctx.Response.Headers.Append(HeaderNames.Vary, "Accept");
            if (ApiConditional.Check(ctx, new(document.ETag)) is { } condition) return condition;
            return Results.Content(document.Json, "application/json");
        }).RequireRateLimiting(RateLimit.Docs);

        app.MapMethods("/api/v1/{apiName}/records", ["OPTIONS"], OptionsAsync);
        app.MapMethods("/api/v1/{apiName}/records/{rid}", ["OPTIONS"], OptionsAsync);

        app.MapGet("/api/v1/{apiName}/records", async (AppDbContext db, HttpContext ctx, string apiName, string? q, string? sort, string? order, int? page, int? pageSize, string? cursor, string[]? filter) =>
        {
            using var slot = await RateLimit.RecordSlotAsync(ctx);
            if (!slot.IsAcquired) return RateLimit.Busy(ctx);
            if (await ApiAuth.ResolveAsync(db, ctx) is not { } caller) return ApiError(ctx, ApiProblem.Unauthorized, "Missing or invalid bearer token.");
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.ApiName == apiName && t.ApiEnabled);
            if (table == null) return ApiError(ctx, ApiProblem.NotFound, "Table not found.");
            if (MethodGate(table, caller, ctx) is { } denied) return denied;
            if (ApiHttp.AcceptGate(ctx) is { } unacceptable) return unacceptable;

            var fields = table.Fields.OrderBy(f => f.Position).ThenBy(f => f.Id).ToList();
            var sortField = fields.FirstOrDefault(f => f.Name == sort);
            var descending = !string.Equals(order, "asc", StringComparison.OrdinalIgnoreCase);

            var (parsedFilters, filterError) = ParseFilterParams(fields, filter);
            if (filterError is { } badFilter) return ApiError(ctx, ApiProblem.BadRequest, badFilter);
            if (parsedFilters.Select(f => f.Field).Append(sortField).FirstOrDefault(f => f is not null && !string.IsNullOrWhiteSpace(f.ReadRule)) is { } guarded)
                return ApiError(ctx, ApiProblem.BadRequest, $"'{guarded.Name}' has a read rule, so it cannot be filtered or sorted on.");

            var relations = await ApiLinks.RelationsAsync(db, fields, ctx.RequestAborted);
            var (expand, expandError) = ApiLinks.ParseExpand(ctx.Request.Query[ApiLinks.ExpandParameter], relations);
            if (expandError is { } listProblem) return ApiError(ctx, ApiProblem.BadRequest, listProblem);

            QueryEngine.Cursor? from = null;
            if (!string.IsNullOrWhiteSpace(cursor))
            {
                if (sortField is not null)
                    return ApiError(ctx, ApiProblem.BadRequest, "cursor cannot be combined with sort: a keyset walk is only defined for the default newest-first order. Use page for a sorted listing.");
                from = QueryEngine.Cursor.Decode(cursor);
                if (from is null) return ApiError(ctx, ApiProblem.BadRequest, "cursor is not a cursor this endpoint issued.");
            }

            if (ApiConditional.Check(ctx, null) is { } condition) return condition;
            var result = await QueryEngine.ListAsync(db, table, Array.Empty<FieldDefinition>(), sortField, descending, q, page ?? 1, pageSize ?? 50,
                filters: parsedFilters, accessFields: fields, access: AccessCaller.Of(caller), cursor: from, ct: ctx.RequestAborted);
            var visible = await RecordAccess.RedactAsync(db, table, fields, AccessCaller.Of(caller), result.Records, ctx.RequestAborted);
            var extras = await ApiLinks.ForRecordsAsync(db, apiName, visible, relations, expand, caller, ctx.RequestAborted);
            return Results.Ok(new
            {
                rows = visible.Select(r => ApiDtos.RecordDto(r, fields, extras[r.Id].Links, extras[r.Id].Expanded)),
                result.Page,
                result.PageSize,
                result.Total,
                result.TotalPages,
                result.HasMore,
                result.CountExact,
                result.NextCursor,
                links = ApiLinks.PageLinks(ctx.Request, result)
            });
        });

        app.MapGet("/api/v1/{apiName}/subscribe", async (IServiceScopeFactory scopes, HttpContext ctx, string apiName) =>
        {

            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            if (await ApiAuth.ResolveAsync(db, ctx) is not { } caller) return ApiError(ctx, ApiProblem.Unauthorized, "Missing or invalid bearer token.");
            var table = await db.Tables.FirstOrDefaultAsync(t => t.ApiName == apiName && t.ApiEnabled);
            if (table == null) return ApiError(ctx, ApiProblem.NotFound, "Table not found.");
            if (MethodGate(table, caller, ctx, stream: true) is { } denied) return denied;
            if (ApiHttp.AcceptGate(ctx, "text/event-stream") is { } unacceptable) return unacceptable;
            if (table.IsProxy) return ApiError(ctx, ApiProblem.BadRequest, "Proxy tables store nothing locally and emit no changes.");

            var (channel, refusal) = OpenSubscription(ctx, table.Id, null);
            if (channel is null) return refusal!;
            return TypedResults.ServerSentEvents(Stream(channel, ctx.Response, scopes, table.Id, AccessCaller.Of(caller), Stopping(ctx), ctx.RequestAborted), OpenApiSpec.StreamEvent);
        }).DisableRequestTimeout();

        app.MapGet("/api/v1/{apiName}/subscribe/{rid}", async (IServiceScopeFactory scopes, HttpContext ctx, string apiName, string rid) =>
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            if (await ApiAuth.ResolveAsync(db, ctx) is not { } caller) return ApiError(ctx, ApiProblem.Unauthorized, "Missing or invalid bearer token.");
            var table = await db.Tables.FirstOrDefaultAsync(t => t.ApiName == apiName && t.ApiEnabled);
            if (table == null) return ApiError(ctx, ApiProblem.NotFound, "Table not found.");
            if (MethodGate(table, caller, ctx, stream: true) is { } denied) return denied;
            if (ApiHttp.AcceptGate(ctx, "text/event-stream") is { } unacceptable) return unacceptable;
            if (table.IsProxy) return ApiError(ctx, ApiProblem.BadRequest, "Proxy tables store nothing locally and emit no changes.");

            if (!await db.Records.AnyAsync(r => r.TableId == table.Id && r.Id == rid)) return ApiError(ctx, ApiProblem.NotFound, "Record not found.");
            var fields = await db.Fields.Where(f => f.TableId == table.Id).ToListAsync();
            if (!await RecordAccess.AllowsAsync(db, table, fields, Permission.Read, AccessCaller.Of(caller), rid))
                return ApiError(ctx, ApiProblem.Forbidden, "This record is not yours to read.");

            var (channel, refusal) = OpenSubscription(ctx, table.Id, rid);
            if (channel is null) return refusal!;
            return TypedResults.ServerSentEvents(Stream(channel, ctx.Response, scopes, table.Id, AccessCaller.Of(caller), Stopping(ctx), ctx.RequestAborted), OpenApiSpec.StreamEvent);
        }).DisableRequestTimeout();

        app.MapGet("/api/v1/{apiName}/records/{rid}", async (AppDbContext db, HttpContext ctx, string apiName, string rid) =>
        {
            using var slot = await RateLimit.RecordSlotAsync(ctx);
            if (!slot.IsAcquired) return RateLimit.Busy(ctx);
            if (await ApiAuth.ResolveAsync(db, ctx) is not { } caller) return ApiError(ctx, ApiProblem.Unauthorized, "Missing or invalid bearer token.");
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.ApiName == apiName && t.ApiEnabled);
            if (table == null) return ApiError(ctx, ApiProblem.NotFound, "Table not found.");
            if (MethodGate(table, caller, ctx) is { } denied) return denied;
            if (ApiHttp.AcceptGate(ctx) is { } unacceptable) return unacceptable;
            var record = await db.Records.FirstOrDefaultAsync(r => r.TableId == table.Id && r.Id == rid);
            if (record == null) return ApiError(ctx, ApiProblem.NotFound, "Record not found.");
            var readFields = table.Fields.OrderBy(f => f.Position).ThenBy(f => f.Id).ToList();
            if (!await RecordAccess.AllowsAsync(db, table, readFields, Permission.Read, AccessCaller.Of(caller), rid))
                return ApiError(ctx, ApiProblem.Forbidden, "This record is not yours to read.");

            var readRelations = await ApiLinks.RelationsAsync(db, readFields, ctx.RequestAborted);
            var (readExpand, readProblem) = ApiLinks.ParseExpand(ctx.Request.Query[ApiLinks.ExpandParameter], readRelations);
            if (readProblem is { } problem) return ApiError(ctx, ApiProblem.BadRequest, problem);

            var dto = await RepresentationAsync(db, ctx, table, record, readFields, caller, readRelations, readExpand);
            var tag = Tag(record, readFields, dto);
            ctx.Response.Headers.ETag = tag.ToString();
            ctx.Response.Headers.CacheControl = "private, no-cache";
            ctx.Response.Headers.Append(HeaderNames.Vary, "Accept, Authorization");
            return ApiConditional.Check(ctx, tag) ?? Results.Ok(dto);
        });

        app.MapPost("/api/v1/{apiName}/records", async (AppDbContext db, HttpContext ctx, string apiName) =>
        {
            if (await ApiAuth.ResolveAsync(db, ctx) is not { } caller) return ApiError(ctx, ApiProblem.Unauthorized, "Missing or invalid bearer token.");
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.ApiName == apiName && t.ApiEnabled);
            if (table == null) return ApiError(ctx, ApiProblem.NotFound, "Table not found.");
            if (MethodGate(table, caller, ctx) is { } denied) return denied;
            if (ApiHttp.AcceptGate(ctx) is { } unacceptable) return unacceptable;
            if (MediaTypeGate(ctx) is { } unsupported) return unsupported;
            var fields = table.Fields.OrderBy(f => f.Position).ThenBy(f => f.Id).ToList();
            var (obj, formErrors) = await MultipartRecord.FromRequestAsync(ctx, fields);
            if (formErrors.Count > 0) return ApiProblems.Write(ctx, BodyProblem(ctx), formErrors);
            using var slot = await RateLimit.RecordSlotAsync(ctx);
            if (!slot.IsAcquired) return RateLimit.Busy(ctx);
            if (await RecordAccess.WriteRefusalAsync(db, table, fields, AccessCaller.Of(caller), obj) is { } createRefusal)
                return ApiError(ctx, ApiProblem.Forbidden, createRefusal);
            // Takes the write lock, so the unique check still holds when the record is saved.
            await using var tx = await db.Database.BeginTransactionAsync();
            var outcome = await RecordEngine.PrepareAsync(db, table, fields, obj, scope: AccessCaller.Of(caller).Scope, referenceCaller: AccessCaller.Of(caller));
            if (outcome.HasErrors) return ApiProblems.FromOutcome(ctx, outcome);
            if (table.IsProxy)
                return ApiError(ctx, ApiProblem.BadRequest, "Proxy tables forward to a remote API and cannot be written via the REST API.");
            if (!await RecordAccess.AllowsAsync(db, table, fields, Permission.Create, AccessCaller.Of(caller), request: obj))
                return ApiError(ctx, ApiProblem.Forbidden, "This record is not yours to create.");
            if (ApiConditional.Check(ctx, null) is { } condition) return condition;
            await MultipartRecord.SaveFilesAsync(ctx, obj);
            var record = new Record
            {
                TableId = table.Id,
                Id = Ids.NewShortId(12),
                JsonData = obj.ToJsonString(),
                CreatedAt = DateTime.UtcNow
            };
            db.Records.Add(record);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            var dto = await RepresentationAsync(db, ctx, table, record, fields, caller);
            ctx.Response.Headers.ETag = Tag(record, fields, dto).ToString();
            return Results.Created(ApiLinks.Self(apiName, record.Id), dto);
        }).WithRequestTimeout(Timeouts.Long);

        // To-do: adding a final check that a rejected PATCH leaves the record unchanged, and tightening the OpenAPI tests so clients can rely on the documented headers.

        app.MapMethods("/api/v1/{apiName}/records/{rid}", new[] { "PATCH", "PUT" },
            async (AppDbContext db, HttpContext ctx, string apiName, string rid) =>
        {
            if (await ApiAuth.ResolveAsync(db, ctx) is not { } caller) return ApiError(ctx, ApiProblem.Unauthorized, "Missing or invalid bearer token.");
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.ApiName == apiName && t.ApiEnabled);
            if (table == null) return ApiError(ctx, ApiProblem.NotFound, "Table not found.");
            if (MethodGate(table, caller, ctx) is { } denied) return denied;
            if (ApiHttp.AcceptGate(ctx) is { } unacceptable) return unacceptable;
            if (table.IsProxy) return ApiError(ctx, ApiProblem.BadRequest, "Proxy tables store nothing locally and cannot be updated.");

            if (MediaTypeGate(ctx) is { } unsupported) return unsupported;

            var record = await db.Records.FirstOrDefaultAsync(r => r.TableId == table.Id && r.Id == rid);
            if (record == null) return ApiError(ctx, ApiProblem.NotFound, "Record not found.");
            var fields = table.Fields.OrderBy(f => f.Position).ThenBy(f => f.Id).ToList();
            var (obj, formErrors) = await MultipartRecord.FromRequestAsync(ctx, fields);
            if (formErrors.Count > 0) return ApiProblems.Write(ctx, BodyProblem(ctx), formErrors);
            using var slot = await RateLimit.RecordSlotAsync(ctx);
            if (!slot.IsAcquired) return RateLimit.Busy(ctx);
            var replace = HttpMethods.IsPut(ctx.Request.Method);

            if (!await RecordAccess.AllowsAsync(db, table, fields, Permission.Update, AccessCaller.Of(caller), rid, request: obj))
                return ApiError(ctx, ApiProblem.Forbidden, "This record is not yours to change.");
            if (await RecordAccess.WriteRefusalAsync(db, table, fields, AccessCaller.Of(caller), obj, rid, replace) is { } updateRefusal)
                return ApiError(ctx, ApiProblem.Forbidden, updateRefusal);

            if (await WriteConditionAsync(db, ctx, table, record, fields, caller) is { } condition) return condition;
            await using var tx = await db.Database.BeginTransactionAsync();
            var (merged, outcome) = await RecordEngine.ApplyUpdateAsync(db, table, fields, record, obj, replace, AccessCaller.Of(caller).Scope, AccessCaller.Of(caller));
            if (outcome.HasErrors) return ApiProblems.FromOutcome(ctx, outcome);
            await MultipartRecord.SaveFilesAsync(ctx, merged);

            record.JsonData = merged.ToJsonString();
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateConcurrencyException)
            {
                if (ctx.Request.Headers.IfMatch.Count > 0 && ctx.Request.Headers.IfMatch.ToString().Trim() != "*")
                    return ApiConditional.Failed(ctx);
                return ApiError(ctx, ApiProblem.Conflict, "Another write reached this record first. Re-read it and apply your change to the current one.");
            }
            await tx.CommitAsync();
            var dto = await RepresentationAsync(db, ctx, table, record, fields, caller);
            // PUT transforms the input into a record envelope (RFC 9110 §9.3.4).
            if (!replace) ctx.Response.Headers.ETag = Tag(record, fields, dto).ToString();
            return Results.Ok(dto);
        }).WithRequestTimeout(Timeouts.Long);

        app.MapDelete("/api/v1/{apiName}/records/{rid}", async (AppDbContext db, HttpContext ctx, string apiName, string rid) =>
        {
            using var slot = await RateLimit.RecordSlotAsync(ctx);
            if (!slot.IsAcquired) return RateLimit.Busy(ctx);
            if (await ApiAuth.ResolveAsync(db, ctx) is not { } caller) return ApiError(ctx, ApiProblem.Unauthorized, "Missing or invalid bearer token.");
            var table = await db.Tables.FirstOrDefaultAsync(t => t.ApiName == apiName && t.ApiEnabled);
            if (table == null) return ApiError(ctx, ApiProblem.NotFound, "Table not found.");
            if (MethodGate(table, caller, ctx) is { } denied) return denied;
            if (ApiHttp.AcceptGate(ctx) is { } unacceptable) return unacceptable;
            var record = await db.Records.FirstOrDefaultAsync(r => r.TableId == table.Id && r.Id == rid);
            if (record == null) return ApiError(ctx, ApiProblem.NotFound, "Record not found.");
            var fields = await db.Fields.Where(f => f.TableId == table.Id).OrderBy(f => f.Position).ThenBy(f => f.Id).ToListAsync();
            if (!await RecordAccess.AllowsAsync(db, table, fields, Permission.Delete, AccessCaller.Of(caller), rid))
                return ApiError(ctx, ApiProblem.Forbidden, "This record is not yours to delete.");
            if (await WriteConditionAsync(db, ctx, table, record, fields, caller) is { } condition) return condition;
            db.Records.Remove(record);
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateConcurrencyException)
            {
                if (ctx.Request.Headers.IfMatch.Count > 0 && ctx.Request.Headers.IfMatch.ToString().Trim() != "*")
                    return ApiConditional.Failed(ctx);
                return ApiError(ctx, ApiProblem.Conflict, "Another write reached this record first. Re-read it before deleting.");
            }
            return Results.Ok(new { deleted = rid });
        });

    }

    internal static (Channel<RecordEvent>? Channel, IResult? Refusal) OpenSubscription(HttpContext ctx, string tableId, string? recordId)
    {
        if (RecordEvents.TrySubscribe(tableId, recordId) is not { } channel)
        {
            ctx.Response.Headers.RetryAfter = "30";
            return (null, ApiError(ctx, ApiProblem.ServiceUnavailable, "Too many open subscriptions. Try again shortly."));
        }
        ctx.Response.OnCompleted(() =>
        {
            RecordEvents.Unsubscribe(channel);
            return Task.CompletedTask;
        });
        return (channel, null);
    }

    private static CancellationToken Stopping(HttpContext ctx) =>
        ctx.RequestServices.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;

    internal static async IAsyncEnumerable<RecordChangeDto> Stream(
        Channel<RecordEvent> channel, HttpResponse response, IServiceScopeFactory scopes, string tableId, AccessCaller caller,
        CancellationToken stopping, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token, TimeSpan? keepAlive = null)
    {
        // Sends the headers now, so the client knows the subscription is active before the first event.
        await response.Body.FlushAsync(token);
        while (await WaitAsync(channel, keepAlive ?? KeepAlive, stopping, token) is var ready && ready != Wait.Ended)
        {
            if (ready == Wait.Quiet)
            {
                await response.Body.WriteAsync(": keep-alive\n\n"u8.ToArray(), token);
                await response.Body.FlushAsync(token);
                continue;
            }
            while (channel.Reader.TryRead(out var e))
            {
                if (await VisibleEventAsync(scopes, tableId, caller, e, token) is not { } data) continue;
                yield return new RecordChangeDto(e.Action, e.RecordId, data.Record);
            }
        }
    }

    // Proxies commonly close a connection after 60 quiet seconds.
    private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(25);

    private enum Wait { Event, Quiet, Ended }

    private static async Task<Wait> WaitAsync(Channel<RecordEvent> channel, TimeSpan keepAlive, CancellationToken stopping, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stopping, token);
        linked.CancelAfter(keepAlive);
        try
        {
            return await channel.Reader.WaitToReadAsync(linked.Token) ? Wait.Event : Wait.Ended;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return stopping.IsCancellationRequested ? Wait.Ended : Wait.Quiet;
        }
    }

    private sealed record VisibleEvent(JsonNode? Record);

    private static async Task<VisibleEvent?> VisibleEventAsync(
        IServiceScopeFactory scopes, string tableId, AccessCaller caller, RecordEvent e, CancellationToken token)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var table = await db.Tables.FirstOrDefaultAsync(t => t.Id == tableId && t.ApiEnabled, token);
        if (table is null) return null;

        var fields = await db.Fields.Where(f => f.TableId == tableId).ToListAsync(token);
        var row = e.Json is null ? null : JsonNode.Parse(e.Json) as JsonObject;
        if (!await RecordAccess.AllowsAsync(db, table, fields, Permission.Read, caller, row: row)) return null;
        if (row is null) return new VisibleEvent(null);
        return new VisibleEvent(ApiDtos.WithoutSecrets(await RecordAccess.RedactRowAsync(db, table, fields, caller, row), fields));
    }

    internal static JsonNode? EventRecord(string? json, IEnumerable<FieldDefinition> fields) =>
        json is null ? null : JsonNode.Parse(json) is JsonObject data ? ApiDtos.WithoutSecrets(data, fields) : null;

    private static IResult ApiError(HttpContext ctx, ApiProblem problem, string detail) =>
        ApiProblems.Write(ctx, problem, detail);

    private static ApiProblem BodyProblem(HttpContext ctx) =>
        MultipartRecord.Oversize(ctx) ? ApiProblem.TooLarge : ApiProblem.BadRequest;

    private static (List<QueryEngine.Filter> Filters, string? Error) ParseFilterParams(List<FieldDefinition> fields, string[]? raw)
    {
        var result = new List<QueryEngine.Filter>();
        foreach (var entry in raw ?? Array.Empty<string>())
        {
            var split = entry.IndexOf(':');
            if (split < 1) return (result, $"filter '{entry}' must be field:value.");
            var field = fields.FirstOrDefault(f => f.Name == entry[..split]);
            if (field is null) return (result, $"'{entry[..split]}' is not a filterable field.");
            result.Add(new QueryEngine.Filter(field, "eq", entry[(split + 1)..]));
        }
        return (result, null);
    }

    private static async Task<JsonObject> RepresentationAsync(AppDbContext db, HttpContext ctx, TableDefinition table,
        Record record, List<FieldDefinition> fields, UserAccount caller,
        IReadOnlyList<ApiLinks.Relation>? relations = null, IReadOnlyList<ApiLinks.Relation>? expand = null)
    {
        var shown = (await RecordAccess.RedactAsync(db, table, fields, AccessCaller.Of(caller), [record], ctx.RequestAborted))[0];
        relations ??= await ApiLinks.RelationsAsync(db, fields, ctx.RequestAborted);
        var extras = await ApiLinks.ForRecordAsync(db, table.ApiName, shown, relations, expand ?? [], caller, ctx.RequestAborted);
        return ApiDtos.RecordDto(shown, fields, extras.Links, extras.Expanded);
    }

    private static bool DependsOnProjection(List<FieldDefinition> fields) =>
        fields.Any(f => !string.IsNullOrEmpty(f.ReadRule) || FieldValidation.NormalizeType(f.DataType) == "reference");

    private static EntityTagHeaderValue Tag(Record record, List<FieldDefinition> fields, JsonObject dto) =>
        DependsOnProjection(fields) ? new(ApiConditional.ContentTag(dto.ToJsonString())) : ApiConditional.ETag(record);

    private static async Task<IResult?> WriteConditionAsync(AppDbContext db, HttpContext ctx, TableDefinition table,
        Record record, List<FieldDefinition> fields, UserAccount caller)
    {
        if (ctx.Request.Headers.IfMatch.Count == 0 && ctx.Request.Headers.IfNoneMatch.Count == 0) return null;
        if (!DependsOnProjection(fields)) return ApiConditional.Check(ctx, ApiConditional.ETag(record));
        var dto = await RepresentationAsync(db, ctx, table, record, fields, caller);
        return ApiConditional.Check(ctx, Tag(record, fields, dto));
    }

    private static async Task<IResult> OptionsAsync(AppDbContext db, HttpContext ctx, string apiName)
    {
        using var slot = await RateLimit.RecordSlotAsync(ctx);
        if (!slot.IsAcquired) return RateLimit.Busy(ctx);
        if (await ApiAuth.ResolveAsync(db, ctx) is not { } caller) return ApiError(ctx, ApiProblem.Unauthorized, "Missing or invalid bearer token.");
        var table = await db.Tables.FirstOrDefaultAsync(t => t.ApiName == apiName && t.ApiEnabled);
        if (table == null) return ApiError(ctx, ApiProblem.NotFound, "Table not found.");
        SetAllowedMethods(table, caller, ctx);
        return Results.NoContent();
    }

    private const string RecordMedia = "application/json, multipart/form-data, application/x-www-form-urlencoded";

    private static void SetAllowedMethods(TableDefinition table, UserAccount caller, HttpContext ctx, bool stream = false)
    {
        var item = ctx.Request.RouteValues.ContainsKey("rid");
        string[] methods = stream
            ? ["GET"] : item ? ["GET", "PATCH", "PUT", "DELETE"] : ["GET", "POST"];
        var allowed = methods.Where(m => ApiMethods.Allows(table, caller, m)).ToList();
        if (allowed.Contains("PATCH")) ctx.Response.Headers["Accept-Patch"] = RecordMedia;
        if (!stream) allowed.Add("OPTIONS");
        ctx.Response.Headers.Allow = string.Join(", ", allowed);
    }

    private static IResult? MethodGate(TableDefinition table, UserAccount caller, HttpContext ctx, bool stream = false)
    {
        if (ApiMethods.Allows(table, caller, ctx.Request.Method)) return null;
        SetAllowedMethods(table, caller, ctx, stream);
        var reason = ApiMethods.Allows(table, ctx.Request.Method)
            ? "This API key is not enabled for this method."
            : $"{ctx.Request.Method} is not enabled for this endpoint.";
        return ApiError(ctx, ApiProblem.MethodNotAllowed, reason);
    }

    private static IResult? MediaTypeGate(HttpContext ctx)
    {
        if (ctx.Request.HasFormContentType || ApiHttp.IsJson(ctx.Request)) return null;
        ctx.Response.Headers.Accept = RecordMedia;
        if (HttpMethods.IsPatch(ctx.Request.Method)) ctx.Response.Headers["Accept-Patch"] = RecordMedia;
        return ApiError(ctx, ApiProblem.UnsupportedMediaType, "Send a JSON object or form data.");
    }
}
