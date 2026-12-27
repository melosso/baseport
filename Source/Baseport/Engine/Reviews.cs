using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace Baseport;

// A person decides about a business record while a run waits. Publishing a form release has its own approval.
internal static class Reviews
{
    internal const int MaxLines = 200;
    internal const int MaxReason = 2000;
    internal const string ReviewerMissing = "Choose an active account as reviewer.";
    internal const string Changed = "The request changed. It goes through the process again.";

    internal static readonly string[] Outcomes = [ReviewStatus.Approved, ReviewStatus.Rejected, ReviewStatus.Returned];
    private static readonly string[] Open = [ReviewStatus.Pending, ReviewStatus.Returned];

    // A write can commit just after a check and carry an earlier timestamp.
    private static readonly TimeSpan CheckMargin = TimeSpan.FromMinutes(1);

    internal sealed record Content(Record Record, TableDefinition Table, IReadOnlyList<Record> Lines, TableDefinition? LinesTable, string Digest);

    internal sealed record Outcome(int Status, string Problem = "", RequestReview? Review = null);

    internal static EntityTagHeaderValue ETag(RequestReview review) => new($"\"{review.Id}-{review.Status}-{review.Digest[..16]}\"");

    internal static FieldDefinition? ParentField(TableDefinition? lines, string tableId) =>
        lines?.Fields.Find(f => FieldValidation.NormalizeType(f.DataType) == "reference" && FieldValidation.RefTableId(f.OptionsJson) == tableId);

    // Null when the record or one of its tables is gone.
    internal static async Task<Content?> ReadAsync(AppDbContext db, string tableId, string recordId, string? linesTableId, CancellationToken ct)
    {
        var ids = new[] { tableId, linesTableId };
        var tables = await db.Tables.AsNoTracking().Include(t => t.Fields).Where(t => ids.Contains(t.Id)).ToListAsync(ct);
        if (tables.Find(t => t.Id == tableId) is not { } table ||
            await db.Records.AsNoTracking().FirstOrDefaultAsync(r => r.Id == recordId && r.TableId == tableId, ct) is not { } record) return null;
        IReadOnlyList<Record> lines = [];
        var linesTable = tables.Find(t => t.Id == linesTableId);
        if (linesTableId != null)
        {
            if (ParentField(linesTable, tableId) is not { } parent) return null;
            lines = (await QueryEngine.ListAsync(db, linesTable!, [], null, false, null, 1, MaxLines + 1, [new(parent, "eq", recordId)], ct: ct)).Records;
        }
        var parts = lines.OrderBy(l => l.Id, StringComparer.Ordinal).Select(l => $"{l.Id}\n{l.JsonData}").Prepend(record.JsonData);
        return new(record, table, lines, linesTable, ActionRunner.Hash(string.Join('\n', parts)));
    }

    // Everyone who submitted or edited the request through a form, and the person the record names as requester.
    internal static async Task<bool> IsContributorAsync(AppDbContext db, RequestReview review, string accountId, CancellationToken ct) =>
        review.RequesterId == accountId ||
        await db.SubmissionReceipts.AnyAsync(r => r.RecordId == review.RecordId && r.ActorId == accountId, ct) ||
        await db.PendingActionRuns.AnyAsync(r => r.Id == review.RunId && r.ActorId == accountId, ct);

    // Returns why this account cannot decide, checked on assignment and again on every decision.
    internal static async Task<string?> ReviewerProblemAsync(AppDbContext db, RequestReview review, UserAccount? account, CancellationToken ct) =>
        account is not { IsDisabled: false, IsAnonymous: false } ? "The reviewer has no active account."
        : review.Scope != null && review.Scope != account.Scope ? "The reviewer belongs to another customer."
        : await IsContributorAsync(db, review, account.Id, ct) ? "The reviewer also submitted or changed this request."
        : null;

    internal static void Close(RequestReview review, string status, DateTime now) => (review.Status, review.DecidedAt) = (status, now);

    // Ends this run and routes the changed request again, with the version that is published now.
    internal static async Task RestartAsync(AppDbContext db, PendingActionRun run, bool exists, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        foreach (var review in await db.Reviews.Where(r => r.RunId == run.Id && Open.Contains(r.Status)).ToListAsync(ct)) Close(review, ReviewStatus.Superseded, now);
        (run.Status, run.LastError, run.UpdatedAt) = (ActionRunStatus.Closed, exists ? Changed : "The record no longer exists.", now);
        if (!exists || await db.PendingActionRuns.AnyAsync(r => r.ActionDefId == run.ActionDefId && r.RecordId == run.RecordId && r.CreatedAt > run.CreatedAt, ct) ||
            await db.Actions.AsNoTracking().FirstOrDefaultAsync(a => a.Id == run.ActionDefId, ct) is not { IsEnabled: true } def) return;
        ActionEngine.Enqueue(db, run.TableId, run.RecordId, run.TriggerKind, def.Id, ActionRunner.Hash(def.StepsJson), run.ActorId,
            new() { Event = FlowState.Read(run.StateJson).Event });
        var next = db.PendingActionRuns.Local.Single(r => r.Id != run.Id && r.ActionDefId == def.Id && db.Entry(r).State == EntityState.Added);
        (next.ReceiptId, next.FormId, next.PublishedRevision) = (run.ReceiptId, run.FormId, run.PublishedRevision);
    }

    // Finds requests that changed under an open review, whatever changed them.
    internal static async Task SweepAsync(IServiceScopeFactory scopes, CancellationToken ct)
    {
        List<string> ids;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            ids = await db.Reviews.Where(r => Open.Contains(r.Status) && (!db.Records.Any(x => x.Id == r.RecordId && x.UpdatedAt <= r.CheckedAt) ||
                r.LinesTableId != null && db.Records.Any(x => x.TableId == r.LinesTableId && x.UpdatedAt > r.CheckedAt))).Select(r => r.Id).Take(200).ToListAsync(ct);
        }
        foreach (var id in ids)
        {
            using var scope = scopes.CreateScope();
            try { await CheckAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), id, ct); }
            catch (DbUpdateConcurrencyException) { } // Somebody decided at the same moment. The next pass looks again.
        }
    }

    internal static async Task CheckAsync(AppDbContext db, string id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var review = await db.Reviews.SingleAsync(r => r.Id == id, ct);
        if (!Open.Contains(review.Status)) return;
        var now = DateTime.UtcNow;
        var content = await ReadAsync(db, review.TableId, review.RecordId, review.LinesTableId, ct);
        if (content?.Digest == review.Digest) review.CheckedAt = now - CheckMargin;
        else await RestartAsync(db, await db.PendingActionRuns.SingleAsync(r => r.Id == review.RunId, ct), content != null, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    internal static async Task<Outcome> DecideAsync(AppDbContext db, string id, string userId, string outcome, string reason, string ifMatch, string key, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await db.Reviews.SingleOrDefaultAsync(r => r.Id == id && r.AssigneeId == userId && r.Status != ReviewStatus.Reassigned, ct) is not { } review) return new(404);
        var digest = ActionRunner.Hash(outcome + "\n" + reason);
        if (review.DecisionKey == key) return review.DecisionDigest == digest ? new(200, Review: review) : new(409, "This key was already used for another decision.");
        if (review.Status == ReviewStatus.Superseded) return new(409, Changed);
        if (review.Status != ReviewStatus.Pending) return new(409, "This request was already decided.");
        if (!ApiConditional.Contains(ifMatch, ETag(review), strong: true)) return new(412);

        var now = DateTime.UtcNow;
        if (review.ExpiresAt <= now) return new(409, "The time to decide has passed.");
        var account = await db.UserAccounts.SingleOrDefaultAsync(u => u.Id == userId, ct);
        if (await ReviewerProblemAsync(db, review, account, ct) is { } refusal) return new(403, refusal);
        var run = await db.PendingActionRuns.SingleAsync(r => r.Id == review.RunId, ct);
        if (run.Status != ActionRunStatus.Pending || !await db.Actions.AnyAsync(a => a.Id == run.ActionDefId && a.IsEnabled, ct))
            return new(409, "This process is stopped. Contact your administrator.");
        var content = await ReadAsync(db, review.TableId, review.RecordId, review.LinesTableId, ct);
        var changed = content?.Digest != review.Digest;
        if (changed) await RestartAsync(db, run, content != null, ct);
        else
        {
            Close(review, outcome, now);
            (review.Reason, review.DecidedBy, review.DecisionKey, review.DecisionDigest, review.CheckedAt) = (reason, userId, key, digest, now - CheckMargin);
            // A returned request waits for a correction. Its time starts again.
            if (outcome == ReviewStatus.Returned) review.ExpiresAt = now.AddMinutes(review.ExpireMinutes);
            (run.NextAttemptAt, run.UpdatedAt) = (outcome == ReviewStatus.Returned ? review.ExpiresAt : now, now);
        }
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return new(409, "This request was already decided."); }
        await tx.CommitAsync(ct);
        return changed ? new(409, Changed) : new(200, Review: review);
    }

    // The old row stays as history and its link stops working.
    internal static async Task<Outcome> ReassignAsync(AppDbContext db, string id, string accountId, string? operatorId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await db.Reviews.SingleOrDefaultAsync(r => r.Id == id, ct) is not { } review) return new(404);
        if (review.Status != ReviewStatus.Pending) return new(409, "Only a pending review can be assigned to somebody else.");
        if (review.AssigneeId == accountId) return new(200, Review: review);
        if (await ReviewerProblemAsync(db, review, await db.UserAccounts.SingleOrDefaultAsync(u => u.Id == accountId, ct), ct) is { } refusal) return new(409, refusal);
        var now = DateTime.UtcNow;
        Close(review, ReviewStatus.Reassigned, now);
        review.DecidedBy = operatorId;
        try
        {
            await db.SaveChangesAsync(ct);
            var next = new RequestReview
            {
                RunId = review.RunId,
                ActionId = review.ActionId,
                StepId = review.StepId,
                TableId = review.TableId,
                RecordId = review.RecordId,
                LinesTableId = review.LinesTableId,
                AssigneeId = accountId,
                RequesterId = review.RequesterId,
                Scope = review.Scope,
                Title = review.Title,
                Digest = review.Digest,
                ExpireMinutes = review.ExpireMinutes,
                DueAt = review.DueAt,
                RemindAt = review.RemindAt,
                ExpiresAt = review.ExpiresAt,
                CreatedAt = now,
                CheckedAt = review.CheckedAt
            };
            db.Reviews.Add(next);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new(200, Review: next);
        }
        catch (DbUpdateConcurrencyException) { return new(409, "This request was already decided."); }
    }

    internal static async Task<RequestReview> RequestAsync(AppDbContext db, PendingActionRun run, FlowStep step, string? scope, CancellationToken ct)
    {
        var content = await ReadAsync(db, run.TableId, run.RecordId, step.Lines, ct) ?? throw new FlowStopException("The record or its lines no longer exist.");
        if (content.Lines.Count > MaxLines) throw new FlowStopException($"A request with more than {MaxLines} lines cannot be reviewed.");
        var data = JsonNode.Parse(content.Record.JsonData) as JsonObject ?? [];
        var now = DateTime.UtcNow;
        // The review list displays the title without a read check.
        var title = content.Table.Fields.Find(f => f.Name == step.Show![0]) is { IsGuarded: false } first ? Html.DisplayValue(data[first.Name]) : "";
        var review = new RequestReview
        {
            RunId = run.Id,
            ActionId = run.ActionDefId,
            StepId = step.Id,
            TableId = run.TableId,
            RecordId = run.RecordId,
            LinesTableId = step.Lines,
            AssigneeId = step.Assignee!,
            RequesterId = step.Requester != null ? data[step.Requester]?.ToString()
                : await db.SubmissionReceipts.Where(r => r.RecordId == run.RecordId && r.ActorId != null).OrderBy(r => r.CreatedAt).Select(r => r.ActorId).FirstOrDefaultAsync(ct),
            Scope = content.Table.ScopeField.Length > 0 ? scope ?? "" : null,
            Title = Html.Shorten(title.Length == 0 ? content.Table.Name : title, 120),
            Digest = content.Digest,
            ExpireMinutes = step.Expire!.Value,
            DueAt = now.AddMinutes(step.Due ?? step.Expire.Value),
            RemindAt = step.Remind is { } remind ? now.AddMinutes(remind) : null,
            ExpiresAt = now.AddMinutes(step.Expire.Value),
            CreatedAt = now,
            CheckedAt = now - CheckMargin
        };
        if (await ReviewerProblemAsync(db, review, await db.UserAccounts.AsNoTracking().SingleOrDefaultAsync(u => u.Id == review.AssigneeId, ct), ct) is { } problem)
            throw new FlowStopException(problem);

        // Only the newest run of a request may ask for a decision.
        foreach (var older in await db.Reviews.Where(r => r.ActionId == run.ActionDefId && r.StepId == step.Id && r.RecordId == run.RecordId && Open.Contains(r.Status)).ToListAsync(ct))
        {
            Close(older, ReviewStatus.Superseded, now);
            if (await db.PendingActionRuns.SingleOrDefaultAsync(r => r.Id == older.RunId && r.Status == ActionRunStatus.Pending, ct) is { } waiting)
                (waiting.Status, waiting.LastError, waiting.UpdatedAt) = (ActionRunStatus.Closed, Changed, now);
        }
        db.Reviews.Add(review);
        return review;
    }
}
