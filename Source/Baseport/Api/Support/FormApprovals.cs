using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

// Approval covers a form definition, never a submitted order or request.
internal static class FormApprovals
{
    internal const int MaxReason = 500;

    internal sealed record Note(string? Reason);

    internal sealed record View(bool Required, string? Id, string? Status, string? RequestedBy, DateTime? RequestedAt,
        string? DecidedBy, DateTime? DecidedAt, string? Reason, bool CanDecide, bool CanWithdraw);

    internal static string Digest(FormConfig form) => ActionRunner.Hash(JsonSerializer.Serialize(
        new { form.Id, form.Title, form.Description, form.Actions, form.IsReadOnly, form.LayoutJson, form.ConfigJson, form.ContractJson }) +
        (form.Distribution == FormDistribution.Standalone ? "" : form.Distribution));

    internal static async Task<bool> RequiredAsync(AppDbContext db) => (await db.SettingsAsync())?.FormApprovalRequired == true;

    internal static async Task<bool> NeedsAdminAsync(AppDbContext db, UserAccount account) =>
        account.Role == AccountRoles.Admin && !account.IsDisabled && await RequiredAsync(db) &&
        await db.UserAccounts.CountAsync(u => u.Role == AccountRoles.Admin && !u.IsDisabled && u.Id != account.Id) < 2;

    private static Task<FormApproval?> LatestAsync(AppDbContext db, FormConfig form, CancellationToken ct) =>
        db.FormApprovals.Where(a => a.FormId == form.Id && a.EditRevision == form.EditRevision)
            .OrderByDescending(a => a.RequestedAt).FirstOrDefaultAsync(ct);

    internal static async Task<View> ViewAsync(AppDbContext db, HttpContext ctx, FormConfig form, FormReview review, CancellationToken ct)
    {
        var required = await RequiredAsync(db);
        if (await LatestAsync(db, form, ct) is not { } found) return new(required, null, null, null, null, null, null, null, false, false);
        var ids = new[] { found.RequestedBy, found.DecidedBy };
        var names = await db.UserAccounts.Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Username, ct);
        string? Name(string? id) => id == null ? null : names.GetValueOrDefault(id) ?? id;
        var open = found.Status is FormApprovalStatus.Requested or FormApprovalStatus.Approved;
        var status = open && Changed(found, form, review) ? FormApprovalStatus.Invalidated : found.Status;
        var caller = AdminAuth.UserIdFor(ctx);
        return new(required, found.Id, status, Name(found.RequestedBy), found.RequestedAt, Name(found.DecidedBy), found.DecidedAt, found.Reason,
            status == FormApprovalStatus.Requested && Independent(found, caller),
            status is FormApprovalStatus.Requested or FormApprovalStatus.Approved && found.RequestedBy == caller);
    }

    private static bool Changed(FormApproval approval, FormConfig form, FormReview review) =>
        review.Diagnostics.Count != 0 || approval.Digest != Digest(review.Document.Candidate(form));

    private static bool Independent(FormApproval approval, string? reviewer) =>
        reviewer != null && reviewer != approval.RequestedBy && reviewer != approval.AuthorId;

    internal static async Task<IResult?> RequestAsync(AppDbContext db, HttpContext ctx, FormConfig form, FormReview review, CancellationToken ct)
    {
        if (!await RequiredAsync(db)) return ApiProblems.Write(ctx, ApiProblem.Conflict, "Release approval is off. Publish the form directly.");
        var requester = AdminAuth.UserIdFor(ctx) ?? "";
        if (!await db.UserAccounts.AnyAsync(u => u.Role == AccountRoles.Admin && !u.IsDisabled && u.Id != requester && u.Id != form.DraftAuthorId, ct))
            return ApiProblems.Write(ctx, ApiProblem.Conflict, "No other enabled admin can review this draft. Add an admin or turn off release approval.");
        var digest = Digest(review.Document.Candidate(form));
        if (await LatestAsync(db, form, ct) is { Status: FormApprovalStatus.Requested or FormApprovalStatus.Approved } open)
        {
            if (open.Digest == digest) return ApiProblems.Write(ctx, ApiProblem.Conflict, "This draft already has an open review.");
            open.Status = FormApprovalStatus.Invalidated;
        }
        db.FormApprovals.Add(new FormApproval
        {
            FormId = form.Id,
            EditRevision = form.EditRevision,
            Digest = digest,
            AuthorId = form.DraftAuthorId,
            RequestedBy = requester,
            RequestedAt = DateTime.UtcNow
        });
        AuditLogMiddleware.Note(ctx, $"Requested release approval for form {form.Id}");
        return await SaveAsync(db, ctx, ct);
    }

    internal static async Task<IResult?> DecideAsync(AppDbContext db, HttpContext ctx, FormConfig form, FormReview review,
        string id, string status, string? reason, CancellationToken ct)
    {
        reason = ClientErrorEndpoints.Clean(reason ?? "", MaxReason).Trim();
        var caller = AdminAuth.UserIdFor(ctx);
        if (await LatestAsync(db, form, ct) is not { } approval || approval.Id != id) return Results.NotFound();
        if (status == FormApprovalStatus.Withdrawn)
        {
            if (approval.RequestedBy != caller) return ApiProblems.Write(ctx, ApiProblem.Forbidden, "Only the requester can withdraw this review.");
            if (approval.Status is not (FormApprovalStatus.Requested or FormApprovalStatus.Approved)) return Closed(ctx);
        }
        else
        {
            if (approval.Status != FormApprovalStatus.Requested) return Closed(ctx);
            if (!Independent(approval, caller)) return ApiProblems.Write(ctx, ApiProblem.Forbidden, "Another admin must review this draft.");
            if (status == FormApprovalStatus.Rejected && reason.Length == 0)
                return ApiProblems.Write(ctx, ApiProblem.Unprocessable, "Enter a reason for the rejection.");
            if (Changed(approval, form, review))
            {
                approval.Status = FormApprovalStatus.Invalidated;
                return await SaveAsync(db, ctx, ct) ?? ApiProblems.Write(ctx, ApiProblem.PreconditionFailed, "The form or its dependencies changed after this request. Request a new review.");
            }
        }
        approval.Status = status;
        approval.DecidedBy = caller;
        approval.DecidedAt = DateTime.UtcNow;
        approval.Reason = reason;
        AuditLogMiddleware.Note(ctx, $"Release approval {approval.Id} for form {form.Id}: {status}");
        return await SaveAsync(db, ctx, ct);
    }

    // Every path that changes a live definition ends here, inside its own transaction.
    internal static async Task<IResult?> CheckReleaseAsync(AppDbContext db, HttpContext ctx, FormConfig form, bool publishes, CancellationToken ct)
    {
        var revision = form.EditRevision;
        if (publishes && await RequiredAsync(db))
        {
            var digest = Digest(form);
            var approval = await db.FormApprovals.SingleOrDefaultAsync(a => a.FormId == form.Id && a.EditRevision == revision &&
                a.Digest == digest && a.Status == FormApprovalStatus.Approved, ct);
            if (approval == null || !Independent(approval, approval.DecidedBy) ||
                !await db.UserAccounts.AnyAsync(u => u.Id == approval.DecidedBy && u.Role == AccountRoles.Admin && !u.IsDisabled, ct))
                return ApiProblems.Write(ctx, ApiProblem.Conflict, "Another admin must approve this exact draft before it is published.",
                    extensions: new Dictionary<string, object?> { ["approvalRequired"] = true });
            approval.Status = FormApprovalStatus.Published;
        }
        foreach (var open in await db.FormApprovals.Where(a => a.FormId == form.Id &&
            (a.Status == FormApprovalStatus.Requested || a.Status == FormApprovalStatus.Approved)).ToListAsync(ct))
            if (open.Status != FormApprovalStatus.Published) open.Status = FormApprovalStatus.Invalidated;
        return null;
    }

    private static IResult Closed(HttpContext ctx) => ApiProblems.Write(ctx, ApiProblem.Conflict, "This review is already closed. Reload the form.");

    private static async Task<IResult?> SaveAsync(AppDbContext db, HttpContext ctx, CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Closed(ctx); }
        return null;
    }
}
