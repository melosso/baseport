using Microsoft.EntityFrameworkCore;
using System.Text.Json.Nodes;

namespace Baseport;

public static class ActionEndpoints
{
    public static void MapActionEndpoints(this WebApplication app)
    {
        app.MapGet("/api/_admin/actions", async (AppDbContext db, string? table) =>
        {
            var query = db.Actions.AsQueryable();
            if (!string.IsNullOrWhiteSpace(table)) query = query.Where(a => a.TableId == table);
            var actions = await query.OrderByDescending(a => a.Id).ToListAsync();
            return Results.Ok(actions.Select(ApiDtos.ActionDto));
        });

        app.MapPost("/api/_admin/actions", async (AppDbContext db, JsonObject body, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var tablePid = Str(body, "tableId");
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == tablePid);
            if (table == null) return Results.BadRequest(new { errors = new[] { "Select a table for this action." } });

            var action = new ActionDef
            {
                Id = Ids.NewShortId(12),
                TableId = table.Id,
                Name = Str(body, "name"),
                TriggerKind = Str(body, "triggerKind", ActionTriggers.OnCreate),
                StepsJson = Str(body, "stepsJson", "[]"),
                IsEnabled = Bool(body, "isEnabled") ?? true,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            var errors = FieldValidation.ValidateActionDef(action, table.Fields);
            if (errors.Count > 0) return Results.BadRequest(new { errors });

            db.Actions.Add(action);
            await db.SaveChangesAsync(ct);
            if (await FormContract.ConflictAsync(db, action.TableId, ct) is { } dependency)
                return Results.Conflict(new { errors = new[] { dependency } });
            await tx.CommitAsync(ct);
            await ActionDefCache.ReloadFromDbAsync(db);
            return Results.Ok(ApiDtos.ActionDto(action));
        });

        app.MapGet("/api/_admin/actions/{apid}", async (AppDbContext db, string apid) =>
        {
            var action = await db.Actions.FirstOrDefaultAsync(a => a.Id == apid);
            if (action == null) return Results.NotFound();
            return Results.Ok(ApiDtos.ActionDto(action));
        });

        app.MapPatch("/api/_admin/actions/{apid}", async (AppDbContext db, string apid, JsonObject patch, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var action = await db.Actions.FirstOrDefaultAsync(a => a.Id == apid);
            if (action == null) return Results.NotFound();
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == action.TableId);
            if (table == null) return Results.NotFound();

            if (patch["tableId"] is JsonValue tv && tv.TryGetValue<string>(out var newTable)
                && !string.IsNullOrWhiteSpace(newTable) && newTable != table.Id)
                return Results.BadRequest(new { errors = new[] { "An action cannot be moved to another table." } });

            var flow = ActionFlow.Read(action.StepsJson);
            if ((flow != null || action.DraftJson != null) && (patch.ContainsKey("stepsJson") || patch.ContainsKey("triggerKind")))
                return Results.BadRequest(new { errors = new[] { "Change the draft of this action and publish it." } });
            if (patch.ContainsKey("name")) action.Name = Str(patch, "name");
            if (patch.ContainsKey("triggerKind")) action.TriggerKind = Str(patch, "triggerKind", action.TriggerKind);
            if (patch.ContainsKey("stepsJson")) action.StepsJson = Str(patch, "stepsJson", "[]");
            if (Bool(patch, "isEnabled") is { } enabled) action.IsEnabled = enabled;
            action.UpdatedAt = DateTime.UtcNow;

            var errors = flow == null ? FieldValidation.ValidateActionDef(action, table.Fields)
                : action.IsEnabled ? [.. (await ActionEngine.CheckAsync(db, action, flow, ct)).Select(i => i.Message)]
                : string.IsNullOrWhiteSpace(action.Name) || action.Name.Length > 128 ? ["Enter a name of at most 128 characters."] : [];
            if (action.DraftJson != null && action.StepsJson == "[]" && action.IsEnabled) errors = ["Publish this action to turn it on."];
            if (errors.Count > 0) return Results.BadRequest(new { errors });
            // Occurrences missed while the action was off do not run.
            action.NextRunAt = action.IsEnabled ? flow?.Trigger.NextAfter(DateTime.UtcNow) : null;

            await db.SaveChangesAsync(ct);
            if (await FormContract.ConflictAsync(db, action.TableId, ct) is { } dependency)
                return Results.Conflict(new { errors = new[] { dependency } });
            await tx.CommitAsync(ct);
            await ActionDefCache.ReloadFromDbAsync(db);
            return Results.Ok(ApiDtos.ActionDto(action));
        });

        app.MapDelete("/api/_admin/actions/{apid}", async (AppDbContext db, string apid, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var action = await db.Actions.FirstOrDefaultAsync(a => a.Id == apid);
            if (action == null) return Results.NotFound();
            db.Actions.Remove(action);
            await db.SaveChangesAsync(ct);
            if (await FormContract.ConflictAsync(db, action.TableId, ct) is { } dependency)
                return Results.Conflict(new { errors = new[] { dependency } });
            await tx.CommitAsync(ct);
            await ActionDefCache.ReloadFromDbAsync(db);
            return Results.Ok(new { deleted = action.Id });
        });

        app.MapGet("/api/_admin/actions/{apid}/runs", async (AppDbContext db, string apid) =>
        {
            var flows = (await db.ActionVersions.AsNoTracking().Where(v => v.ActionId == apid).ToListAsync())
                .GroupBy(v => v.Hash).ToDictionary(g => g.Key, g => (Flow: ActionFlow.Read(g.First().DefinitionJson)!, g.Last().Version));
            var runs = await db.PendingActionRuns.AsNoTracking().Where(r => r.ActionDefId == apid)
                .OrderByDescending(r => r.Status == ActionRunStatus.Failed || r.Status == ActionRunStatus.Uncertain)
                .ThenByDescending(r => r.CreatedAt).Take(50).ToListAsync();
            var steps = ActionEngine.StepCount(await db.Actions.Where(a => a.Id == apid).Select(a => a.StepsJson).FirstOrDefaultAsync() ?? "[]");
            return Results.Ok(runs.Select(r => ApiDtos.ActionRunDto(r, steps, flows.TryGetValue(r.StepsHash ?? "", out var pinned) ? pinned : null)));
        });

        foreach (var decision in new[] { ActionEngine.Retry, ActionEngine.Delivered, ActionEngine.Close })
            app.MapPost("/api/_admin/actions/{apid}/runs/{runId}/" + decision, async (AppDbContext db, HttpContext ctx, string apid, string runId, CancellationToken ct) =>
            {
                var run = await db.PendingActionRuns.FirstOrDefaultAsync(r => r.Id == runId && r.ActionDefId == apid, ct);
                if (run == null) return Results.NotFound();
                var (before, step, operatorId) = (run.Status, run.NextStep + 1, AdminAuth.UserIdFor(ctx));
                if (await ActionEngine.DecideAsync(db, run, decision, operatorId, ct) is { } refusal)
                    return Results.Conflict(new { errors = new[] { refusal } });
                db.AuditLogs.Add(new AuditLog
                {
                    Id = Ids.NewShortId(12),
                    CreatedAt = DateTime.UtcNow,
                    UserId = operatorId ?? "",
                    Method = ctx.Request.Method,
                    Path = ctx.Request.Path.Value ?? "",
                    Status = StatusCodes.Status200OK,
                    ClientIp = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    Message = $"Action run {run.Id}, step {step}, was {before}: {decision}."
                });
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateConcurrencyException) { return Results.Conflict(new { errors = new[] { "This run changed. Reload the runs." } }); }
                return Results.Ok(new { run.Id, run.Status });
            });
    }

    private static string Str(JsonObject o, string key, string fallback = "") =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : fallback;

    private static bool? Bool(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
}
