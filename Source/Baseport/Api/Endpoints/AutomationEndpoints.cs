using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

// Drafts, versions, tests and the two triggers that arrive over HTTP.
internal static class AutomationEndpoints
{
    internal const int HookBytes = 64 * 1024;
    internal const string EventHeader = "X-Event-Id";

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record Draft(string Name, ActionFlow Definition, DateTime UpdatedAt);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record Created(string TableId, string Name, ActionFlow Definition);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record Test(ActionFlow Definition, JsonObject? Data = null, JsonObject? Event = null,
        Dictionary<string, JsonNode?>? Responses = null, string? Until = null);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record Press(string Record);

    internal static void MapAutomationEndpoints(this WebApplication app)
    {
        var actions = app.MapGroup("/api/_admin/actions");

        actions.MapPost("/flows", async (AppDbContext db, Created body, CancellationToken ct) =>
        {
            if (Problem(body.Name, body.Definition) is { } problem) return Bad(problem);
            if (!await db.Tables.AnyAsync(t => t.Id == body.TableId && !t.IsProxy, ct)) return Bad("Select a local table for this action.");
            var action = new ActionDef
            {
                Id = Ids.NewShortId(12),
                TableId = body.TableId,
                Name = body.Name.Trim(),
                TriggerKind = body.Definition.Trigger.Type,
                DraftJson = body.Definition.Json(),
                IsEnabled = false,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            db.Actions.Add(action);
            await db.SaveChangesAsync(ct);
            return Results.Ok(await DtoAsync(db, action, ct));
        });

        actions.MapGet("/{apid}/draft", async (AppDbContext db, string apid, CancellationToken ct) =>
            await db.Actions.AsNoTracking().FirstOrDefaultAsync(a => a.Id == apid, ct) is { } action ? Results.Ok(await DtoAsync(db, action, ct)) : Results.NotFound());

        actions.MapPut("/{apid}/draft", async (AppDbContext db, string apid, Draft body, CancellationToken ct) =>
        {
            if (Problem(body.Name, body.Definition) is { } problem) return Bad(problem);
            if (await db.Actions.FirstOrDefaultAsync(a => a.Id == apid, ct) is not { } action) return Results.NotFound();
            if (action.UpdatedAt != body.UpdatedAt.ToUniversalTime()) return Results.Conflict(new { errors = new[] { "This action changed in another session. Reload it before saving." } });
            action.Name = body.Name.Trim();
            action.DraftJson = body.Definition.Json();
            action.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await ActionDefCache.ReloadFromDbAsync(db, ct);
            return Results.Ok(await DtoAsync(db, action, ct));
        });

        actions.MapPost("/{apid}/publish", async (AppDbContext db, HttpContext ctx, string apid, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (await db.Actions.FirstOrDefaultAsync(a => a.Id == apid, ct) is not { } action) return Results.NotFound();
            if (ActionFlow.Read(action.DraftJson) is not { } flow) return Bad("Save a draft first.");
            if (await ActionEngine.CheckAsync(db, action, flow, ct) is { Count: > 0 } issues)
                return Results.BadRequest(new { errors = issues.Select(i => i.Message).Distinct(), issues });

            var now = DateTime.UtcNow;
            var json = flow.Json();
            if (action.StepsJson != json)
                db.ActionVersions.Add(new()
                {
                    Id = Ids.NewShortId(12),
                    ActionId = action.Id,
                    Version = (await db.ActionVersions.Where(v => v.ActionId == apid).MaxAsync(v => (int?)v.Version, ct) ?? 0) + 1,
                    Hash = ActionRunner.Hash(json),
                    DefinitionJson = json,
                    CreatedBy = AdminAuth.UserIdFor(ctx),
                    CreatedAt = now
                });
            (action.StepsJson, action.DraftJson, action.TriggerKind, action.IsEnabled, action.NextRunAt, action.UpdatedAt) =
                (json, null, flow.Trigger.Type, true, flow.Trigger.NextAfter(now), now);
            await db.SaveChangesAsync(ct);
            if (await FormContract.ConflictAsync(db, action.TableId, ct) is { } dependency) return Results.Conflict(new { errors = new[] { dependency } });
            await tx.CommitAsync(ct);
            await ActionDefCache.ReloadFromDbAsync(db, ct);
            return Results.Ok(await DtoAsync(db, action, ct));
        });

        actions.MapGet("/{apid}/versions", async (AppDbContext db, string apid, CancellationToken ct) =>
            Results.Ok((await (from v in db.ActionVersions.AsNoTracking()
                               where v.ActionId == apid
                               orderby v.Version descending
                               select new { v.Version, v.CreatedAt, Publisher = db.UserAccounts.Where(u => u.Id == v.CreatedBy).Select(u => u.Username).FirstOrDefault(), v.DefinitionJson })
                .Take(50).ToListAsync(ct)).Select(v => new { v.Version, v.CreatedAt, v.Publisher, Definition = ActionFlow.Read(v.DefinitionJson) })));

        actions.MapPost("/{apid}/key", async (AppDbContext db, string apid, CancellationToken ct) =>
        {
            if (await db.Actions.FirstOrDefaultAsync(a => a.Id == apid, ct) is not { } action) return Results.NotFound();
            var key = "hook_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            action.SecretHash = ActionRunner.Hash(key);
            action.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { key, action.UpdatedAt });
        });

        actions.MapPost("/{apid}/test", async (AppDbContext db, string apid, Test body, CancellationToken ct) =>
        {
            if (Problem("Test", body.Definition) is { } problem) return Bad(problem);
            if (await db.Actions.AsNoTracking().FirstOrDefaultAsync(a => a.Id == apid, ct) is not { } action) return Results.NotFound();
            if ((await ActionEngine.CheckAsync(db, action, body.Definition, ct)).Where(i => i.Message != ActionEngine.KeyMissing).ToList() is { Count: > 0 } issues)
                return Results.BadRequest(new { errors = issues.Select(i => i.Message).Distinct(), issues });
            action.TriggerKind = body.Definition.Trigger.Type;
            var traces = await FlowRunner.PreviewAsync(db, action, body.Definition, new() { Data = body.Data ?? [], Event = body.Event ?? [] },
                body.Responses ?? [], body.Until, ct);
            return Results.Ok(traces.Select(Trace));
        });

        actions.MapGet("/{apid}/runs/{runId}/steps", async (AppDbContext db, string apid, string runId, CancellationToken ct) =>
        {
            if (await db.PendingActionRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId && r.ActionDefId == apid, ct) is not { } run) return Results.NotFound();
            var flow = await ActionEngine.PinnedAsync(db, run, ct);
            var traces = await db.ActionTraces.AsNoTracking().Where(t => t.RunId == runId).OrderByDescending(t => t.CreatedAt).Take(200).ToListAsync(ct);
            traces.Reverse();
            return Results.Ok(new { Steps = flow?.Steps, Next = flow?.StepAt(run.NextStep)?.Id, Rows = traces.Select(Trace) });
        });

        app.MapPost("/api/hooks/{apid}", HookAsync).RequireRateLimiting(RateLimit.Hook);

        app.MapPost("/api/portal/apps/{appId}/screens/{screenId}/actions/{blockId}", PressAsync)
            .AddEndpointFilter(PortalAccess.CheckAsync).RequireRateLimiting(RateLimit.Portal);
    }

    private static object Trace(ActionTrace t) => new
    {
        t.StepId,
        t.Item,
        t.Attempt,
        t.Result,
        Input = t.InputJson.Length == 0 ? null : JsonNode.Parse(t.InputJson),
        Output = t.OutputJson.Length == 0 ? null : JsonNode.Parse(t.OutputJson),
        t.Error,
        t.DurationMs,
        t.CreatedAt
    };

    private static string? Problem(string? name, ActionFlow? flow)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 128) return "Enter a name of at most 128 characters.";
        if (flow is not { Version: 2, Trigger: not null, Steps: not null } || flow.Json().Length > 256 * 1024 || ActionFlow.Read(flow.Json()) == null) return "Send a version 2 definition of at most 256 KB.";
        return flow.All().Any(s => s == null) ? "A step is empty." : null;
    }

    private static IResult Bad(string error) => Results.BadRequest(new { errors = new[] { error } });

    private static async Task<object> DtoAsync(AppDbContext db, ActionDef action, CancellationToken ct)
    {
        var definition = ActionFlow.Read(action.DraftJson) ?? ActionFlow.Read(action.StepsJson) ?? ActionFlow.FromSteps(action.TriggerKind, action.StepsJson);
        return new
        {
            action.Id,
            action.TableId,
            action.Name,
            action.IsEnabled,
            action.UpdatedAt,
            action.NextRunAt,
            HasKey = action.SecretHash != null,
            HasDraft = action.DraftJson != null,
            IsPublished = action.StepsJson != "[]",
            Version = await db.ActionVersions.Where(v => v.ActionId == action.Id).MaxAsync(v => (int?)v.Version, ct),
            Definition = definition,
            Issues = await ActionEngine.CheckAsync(db, action, definition, ct)
        };
    }

    // The key is checked before anything is read, and an unknown address answers like a wrong key.
    private static async Task<IResult> HookAsync(AppDbContext db, HttpContext ctx, string apid, CancellationToken ct)
    {
        var header = ctx.Request.Headers.Authorization.ToString();
        var key = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : "";
        var action = await db.Actions.AsNoTracking().FirstOrDefaultAsync(a => a.Id == apid && a.IsEnabled && a.TriggerKind == ActionTriggers.Webhook, ct);
        if (key.Length == 0 || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(ActionRunner.Hash(key)), Encoding.ASCII.GetBytes(action?.SecretHash ?? "")) ||
            ActionFlow.Read(action!.StepsJson) is not { } flow)
            return ApiProblems.Write(ctx, ApiProblem.Unauthorized, "Send the webhook key as a bearer token.");

        var id = ctx.Request.Headers[EventHeader].ToString();
        if (id.Length is 0 or > 200 || id.Any(char.IsControl)) return ApiProblems.Write(ctx, ApiProblem.BadRequest, $"Send a unique event ID of at most 200 characters in {EventHeader}.");

        using var buffer = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(buffer, ct);
        var bytes = buffer.ToArray();
        JsonObject? payload;
        try { payload = MultipartRecord.Decoded(JsonNode.Parse(bytes)) as JsonObject; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { payload = null; }
        if (payload == null) return ApiProblems.Write(ctx, ApiProblem.BadRequest, "Send a JSON object.");

        var values = new JsonObject { ["id"] = id };
        foreach (var field in flow.Trigger.Fields ?? [])
        {
            if (!Matches(payload[field.Name], field.Type)) return ApiProblems.Write(ctx, ApiProblem.BadRequest, $"'{field.Name}' must be a {field.Type} value.");
            values[field.Name] = payload[field.Name]!.DeepClone();
        }

        var (run, refused) = await StartAsync(db, action, "", "event:" + id, Convert.ToHexString(SHA256.HashData(bytes)), null, new() { Event = values }, ct);
        return refused ? ApiProblems.Write(ctx, ApiProblem.Conflict, "This event ID was already used with different content.") : Results.Accepted(value: new { run });
    }

    private static bool Matches(JsonNode? value, string type) => value is JsonValue && value.GetValueKind() switch
    {
        JsonValueKind.Number => type == "number",
        JsonValueKind.True or JsonValueKind.False => type == "boolean",
        JsonValueKind.String => type == "text" || type == "date" && DateOnly.TryParseExact(value.GetValue<string>(), "yyyy-MM-dd", out _),
        _ => false
    };

    private static async Task<IResult> PressAsync(AppDbContext db, HttpContext ctx, string appId, string screenId, string blockId, Press body, CancellationToken ct)
    {
        if (!Guid.TryParse(ctx.Request.Headers["Idempotency-Key"], out var attempt))
            return ApiProblems.Write(ctx, ApiProblem.BadRequest, "Send a random UUID as Idempotency-Key.");
        var user = (string)ctx.Items[AdminAuth.ResolvedKey]!;
        if (await PortalAccess.OpenAsync(db, appId, screenId, user, ct) is not { } opened ||
            opened.Screen.Blocks.FirstOrDefault(b => b.Id == blockId && b.Type == PortalBlock.Button) is not { Action: { } actionId, OpenFrom: { } list } ||
            await db.Actions.AsNoTracking().FirstOrDefaultAsync(a => a.Id == actionId && a.IsEnabled && a.TriggerKind == ActionTriggers.Button, ct) is not { } action ||
            !FormAccess.IsId(body.Record) || !await PortalSubject.IsListedAsync(db, ctx, list, body.Record) ||
            !await db.Records.AnyAsync(r => r.Id == body.Record && r.TableId == action.TableId, ct)) return Results.NotFound();

        var name = await db.UserAccounts.Where(u => u.Id == user).Select(u => u.Username).SingleAsync(ct);
        var (run, refused) = await StartAsync(db, action, body.Record, $"button:{user}:{attempt:N}", ActionRunner.Hash(body.Record), user,
            new() { Event = new() { ["recordId"] = body.Record, ["user"] = name } }, ct);
        return refused ? ApiProblems.Write(ctx, ApiProblem.Conflict, "This key was already used for another row.") : Results.Accepted(value: new { run });
    }

    // A repeated request returns the run it started the first time.
    private static async Task<(string? Run, bool Refused)> StartAsync(AppDbContext db, ActionDef action, string record, string key, string digest, string? actor, FlowState state, CancellationToken ct)
    {
        async Task<(string?, bool)?> KnownAsync() =>
            await db.PendingActionRuns.AsNoTracking().Where(r => r.ActionDefId == action.Id && r.TriggerKey == key).Select(r => new { r.Id, r.TriggerDigest })
                .FirstOrDefaultAsync(ct) is { } known ? (known.Id, known.TriggerDigest != digest) : null;

        if (await KnownAsync() is { } repeated) return repeated;
        ActionEngine.Enqueue(db, action.TableId, record, action.TriggerKind, action.Id, ActionRunner.Hash(action.StepsJson), actor, state, key, digest);
        var run = db.PendingActionRuns.Local.Single();
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (await KnownAsync() is { } raced) return raced;
            throw;
        }
        return (run.Id, false);
    }
}
