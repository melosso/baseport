using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

[Collection(nameof(UserAuthTests))]
public sealed class FormApprovalTests : FormTestHost
{
    private const string ApprovalsRoute = FormRoute + "/approvals";
    private const string ApproveRoute = ApprovalsRoute + "/{approvalId}/approve";
    private const string RejectRoute = ApprovalsRoute + "/{approvalId}/reject";
    private const string WithdrawRoute = ApprovalsRoute + "/{approvalId}/withdraw";

    private string _author = "";
    private string _reviewer = "";

    private async Task<Response> CreateReviewableDraftAsync(bool required = true)
    {
        await using (var db = TestDb.Open(Connection))
        {
            UserTokens.Initialize(null);
            var settings = new AppSettings { FormApprovalRequired = required };
            db.AppSettings.Add(settings);
            UserTokens.Configure(settings);
            _author = await AddAdminAsync(db, "author");
            _reviewer = await AddAdminAsync(db, "reviewer");
        }
        var draft = await SendAsync("POST", DraftsRoute, body: new JsonObject { ["tableId"] = ContactsId, ["title"] = "Contact us" }, cookie: _author);
        var document = draft.Document;
        document["config"]!["audience"] = "public";
        return await SaveAsync(draft.Id, document, draft.Tag);
    }

    private async Task<string> AddAdminAsync(AppDbContext db, string name)
    {
        var user = new UserAccount { Id = Ids.NewShortId(12), Username = name, Role = AccountRoles.Admin };
        db.UserAccounts.Add(user);
        return (await UserTokens.IssueAsync(db, user, DateTime.UtcNow)).AuthToken;
    }

    private async Task<Response> SaveAsync(string id, JsonNode document, string tag)
    {
        var saved = await SendAsync("PUT", FormRoute + "/draft", id, document, tag, cookie: _author);
        AssertStatus(200, saved);
        return saved;
    }

    private Task<Response> RequestAsync(Response draft) => SendAsync("POST", ApprovalsRoute, draft.Id, tag: draft.Tag, cookie: _author);

    private Task<Response> DecideAsync(string route, Response draft, string cookie, string? reason = null) =>
        SendAsync("POST", route, draft.Id, new JsonObject { ["reason"] = reason }, draft.Tag, cookie: cookie, approval: ApprovalOf(draft, "id"));

    private Task<Response> PublishAsAuthorAsync(Response draft) => SendAsync("POST", FormRoute + "/publish", draft.Id, tag: draft.Tag, cookie: _author);

    private static string? ApprovalOf(Response editor, string key) => (string?)editor.Body!["approval"]![key];

    [Fact]
    public async Task PublishRequiresApproval()
    {
        var draft = await CreateReviewableDraftAsync();
        var refused = await PublishAsAuthorAsync(draft);
        AssertStatus(409, refused);
        Assert.True((bool)refused.Body!["approvalRequired"]!);

        var requested = await RequestAsync(draft);
        AssertStatus(200, requested);
        Assert.Equal("requested", ApprovalOf(requested, "status"));
        AssertStatus(409, await PublishAsAuthorAsync(requested));

        var approved = await DecideAsync(ApproveRoute, requested, _reviewer);
        AssertStatus(200, approved);
        Assert.Equal("reviewer", ApprovalOf(approved, "decidedBy"));
        AssertStatus(200, await PublishAsAuthorAsync(approved));

        await using var db = TestDb.Open(Connection);
        Assert.Equal(FormApprovalStatus.Published, (await db.FormApprovals.SingleAsync(Ct)).Status);
    }

    [Fact]
    public async Task AuthorCannotApproveOwnDraft()
    {
        var requested = await RequestAsync(await CreateReviewableDraftAsync());

        AssertStatus(403, await DecideAsync(ApproveRoute, requested, _author));
        AssertStatus(409, await PublishAsAuthorAsync(requested));
    }

    [Fact]
    public async Task AuthorCannotApproveDraftRequestedByAnotherAdmin()
    {
        var draft = await CreateReviewableDraftAsync();
        await using (var db = TestDb.Open(Connection)) await AddAdminAsync(db, "third");
        var requested = await SendAsync("POST", ApprovalsRoute, draft.Id, tag: draft.Tag, cookie: _reviewer);

        AssertStatus(403, await DecideAsync(ApproveRoute, requested, _author));
        AssertStatus(403, await DecideAsync(ApproveRoute, requested, _reviewer));
    }

    [Fact]
    public async Task EditInvalidatesApproval()
    {
        var requested = await RequestAsync(await CreateReviewableDraftAsync());
        var approved = await DecideAsync(ApproveRoute, requested, _reviewer);
        var document = approved.Document;
        document["title"] = "Changed";

        var edited = await SaveAsync(approved.Id, document, approved.Tag);

        Assert.Null(ApprovalOf(edited, "status"));
        AssertStatus(409, await PublishAsAuthorAsync(edited));
        AssertStatus(412, await PublishAsAuthorAsync(approved));
        await using var db = TestDb.Open(Connection);
        Assert.Equal(FormApprovalStatus.Invalidated, (await db.FormApprovals.SingleAsync(Ct)).Status);
    }

    [Fact]
    public async Task ChangedWorkflowInvalidatesApproval()
    {
        var requested = await RequestAsync(await CreateReviewableDraftAsync());
        await using (var db = TestDb.Open(Connection))
        {
            db.Actions.Add(new ActionDef { Id = Ids.NewShortId(12), TableId = ContactsId, Name = "Notify", StepsJson = "[]" });
            await db.SaveChangesAsync(Ct);
        }

        AssertStatus(412, await DecideAsync(ApproveRoute, requested, _reviewer));
        AssertStatus(422, await PublishAsAuthorAsync(requested));
    }

    [Fact]
    public async Task DemotedReviewerCannotReleaseForm()
    {
        var requested = await RequestAsync(await CreateReviewableDraftAsync());
        var approved = await DecideAsync(ApproveRoute, requested, _reviewer);
        await using (var db = TestDb.Open(Connection))
        {
            (await db.UserAccounts.SingleAsync(u => u.Username == "reviewer", Ct)).Role = AccountRoles.User;
            await db.SaveChangesAsync(Ct);
        }

        AssertStatus(409, await PublishAsAuthorAsync(approved));
    }

    [Fact]
    public async Task RejectionRequiresReason()
    {
        var requested = await RequestAsync(await CreateReviewableDraftAsync());
        AssertStatus(422, await DecideAsync(RejectRoute, requested, _reviewer));

        var rejected = await DecideAsync(RejectRoute, requested, _reviewer, "Wrong audience");

        Assert.Equal("Wrong audience", ApprovalOf(rejected, "reason"));
        AssertStatus(409, await PublishAsAuthorAsync(rejected));
        AssertStatus(409, await DecideAsync(ApproveRoute, rejected, _reviewer));
        AssertStatus(200, await RequestAsync(rejected));
    }

    [Fact]
    public async Task OnlyRequesterWithdrawsRequest()
    {
        var requested = await RequestAsync(await CreateReviewableDraftAsync());
        AssertStatus(403, await DecideAsync(WithdrawRoute, requested, _reviewer));

        var withdrawn = await DecideAsync(WithdrawRoute, requested, _author);

        Assert.Equal("withdrawn", ApprovalOf(withdrawn, "status"));
        AssertStatus(409, await DecideAsync(ApproveRoute, withdrawn, _reviewer));
    }

    [Fact]
    public async Task LegacyRoutesCannotBypassApproval()
    {
        await CreateReviewableDraftAsync();
        var body = new JsonObject { ["tableId"] = ContactsId, ["title"] = "Legacy", ["configJson"] = """{"audience":"public"}""", ["layoutJson"] = """[["Subject"]]""" };
        AssertStatus(409, await SendAsync("POST", FormsRoute, body: body.DeepClone(), cookie: _author));

        body["isPublished"] = false;
        var hidden = await SendAsync("POST", FormsRoute, body: body, cookie: _author);
        AssertStatus(200, hidden);
        AssertStatus(409, await SendAsync("PATCH", FormRoute, hidden.Id, new JsonObject { ["isPublished"] = true }, hidden.Tag, cookie: _author));

        await using var db = TestDb.Open(Connection);
        Assert.False(await db.FormConfigs.AnyAsync(f => f.IsPublished, Ct));
    }

    [Fact]
    public async Task WithdrawalNeedsNoApproval()
    {
        var approved = await DecideAsync(ApproveRoute, await RequestAsync(await CreateReviewableDraftAsync()), _reviewer);
        var published = await PublishAsAuthorAsync(approved);

        var withdrawn = await UnpublishAsync(published.Id, published.Tag);

        AssertStatus(200, withdrawn);
        AssertStatus(409, await SendAsync("POST", FormRoute + "/publish", published.Id, tag: withdrawn.Tag, cookie: _author));
    }

    [Fact]
    public async Task PublishNeedsNoApprovalWhenPolicyIsOff()
    {
        var draft = await CreateReviewableDraftAsync(required: false);

        AssertStatus(409, await RequestAsync(draft));
        AssertStatus(200, await PublishAsAuthorAsync(draft));
    }

    [Fact]
    public async Task PolicyRequiresTwoAdmins()
    {
        await CreateReviewableDraftAsync(required: false);
        await using (var db = TestDb.Open(Connection))
        {
            (await db.UserAccounts.SingleAsync(u => u.Username == "reviewer", Ct)).IsDisabled = true;
            await db.SaveChangesAsync(Ct);
        }

        AssertStatus(400, await SendAsync("PUT", "/api/_admin/settings", body: new JsonObject { ["formApprovalRequired"] = true }));
    }

    [Fact]
    public async Task RequestRequiresAnotherEnabledAdmin()
    {
        var draft = await CreateReviewableDraftAsync();
        await using var db = TestDb.Open(Connection);
        (await db.UserAccounts.SingleAsync(u => u.Username == "reviewer", Ct)).IsDisabled = true;
        await db.SaveChangesAsync(Ct);

        AssertStatus(409, await RequestAsync(draft));

        Assert.False(await db.FormApprovals.AnyAsync(Ct));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public async Task PolicyKeepsTwoAdmins(bool required, bool third, bool needed)
    {
        await CreateReviewableDraftAsync(required);
        await using var db = TestDb.Open(Connection);
        if (third) await AddAdminAsync(db, "third");

        Assert.Equal(needed, await FormApprovals.NeedsAdminAsync(db, await db.UserAccounts.SingleAsync(u => u.Username == "reviewer", Ct)));
    }

    [Fact]
    public async Task SubmissionRunsCarryReceiptAndOperatorDecision()
    {
        var action = new ActionDef { Id = Ids.NewShortId(12), TableId = ContactsId, Name = "Notify", StepsJson = """[{"type":"runExpression","expr":"1"}]""" };
        await using (var db = TestDb.Open(Connection))
        {
            db.Actions.Add(action);
            await db.SaveChangesAsync(Ct);
        }
        var form = await CreatePublishedFormAsync(audience: "public");
        var revision = (string)(await GetSchemaAsync(form)).Body!["form"]!["publishedRevision"]!;
        AssertStatus(200, await SubmitAsync(form, new JsonObject { ["Subject"] = "Hello" }, revision: revision));
        await using var check = TestDb.Open(Connection);
        var run = await check.PendingActionRuns.SingleAsync(Ct);
        Assert.Equal((await check.SubmissionReceipts.SingleAsync(Ct)).Id, run.ReceiptId);
        Assert.Equal((form, revision), (run.FormId, run.PublishedRevision));
        run.Status = ActionRunStatus.Failed;
        await check.SaveChangesAsync(Ct);

        const string retry = "/api/_admin/actions/{apid}/runs/{runId}/retry";
        AssertStatus(200, await SendAsync("POST", retry, action.Id, run: run.Id));
        AssertStatus(409, await SendAsync("POST", retry, action.Id, run: run.Id));

        Assert.Contains("retry", (await check.AuditLogs.AsNoTracking().SingleAsync(l => l.Path.Contains("/runs/"), Ct)).Message);
        Assert.Equal(1, await check.Records.CountAsync(Ct));
    }
}
