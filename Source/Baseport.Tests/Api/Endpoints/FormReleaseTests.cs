using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Baseport.Tests;

[Collection(nameof(UserAuthTests))]
public sealed class FormReleaseTests : FormTestHost
{
    private async Task<(string Id, Response First, Response Second, string ReleaseId)> PublishTwoVersionsAsync()
    {
        var created = await CreateDraftAsync();
        var first = await PublishAsync(created.Id, created.Tag);
        var history = await SendAsync("GET", ReleasesRoute, created.Id);
        var release = Assert.Single(history.Body!["rows"]!.AsArray())!;
        Assert.Equal(1, (int?)release["version"]);
        Assert.Equal(first.Revision, (string?)release["publishedRevision"]);
        Assert.Equal(0, (int?)release["submissionCount"]);

        var document = first.Document;
        document["title"] = "Second";
        var saved = await SaveDraftAsync(created.Id, document, first.Tag);
        var second = await PublishAsync(created.Id, saved.Tag);
        return (created.Id, first, second, (string)release["id"]!);
    }

    [Fact]
    public async Task SubmitReturns409ForOutdatedRevision()
    {
        var (id, first, second, _) = await PublishTwoVersionsAsync();
        var answers = new JsonObject { ["Subject"] = "Example" };

        AssertStatus(409, await SubmitAsync(id, answers, revision: first.Revision));
        AssertStatus(200, await SubmitAsync(id, answers, revision: second.Revision));
        await using var db = TestDb.Open(Connection);
        Assert.Single(db.Records);
    }

    [Fact]
    public async Task ReleaseHistoryReturnsPagesAndSubmissionCounts()
    {
        var created = await CreateDraftAsync();
        var first = await PublishAsync(created.Id, created.Tag);
        var answers = new JsonObject { ["Subject"] = "Example" };
        AssertStatus(200, await SendAsync("POST", SubmissionsRoute, created.Id, SubmissionBody(first.Revision, answers)));
        var document = first.Document;
        document["title"] = "Second";
        var saved = await SaveDraftAsync(created.Id, document, first.Tag);
        AssertStatus(200, await PublishAsync(created.Id, saved.Tag));

        var page = await SendAsync("GET", ReleasesRoute, created.Id, query: "?page=2&pageSize=1");
        Assert.Equal(2, (int?)page.Body!["total"]);
        var release = (string)Assert.Single(page.Body["rows"]!.AsArray())!["id"]!;

        var snapshot = await SendAsync("GET", ReleaseRoute, created.Id, release: release);
        Assert.Equal("Contact us", (string?)snapshot.Document["title"]);
        Assert.Equal(first.Revision, snapshot.Revision);
        Assert.Equal(1, (int?)snapshot.Body!["submissionCount"]);
        AssertStatus(404, await SendAsync("GET", ReleaseRoute, Ids.NewShortId(12), release: release));
    }

    [Fact]
    public async Task RestoreRequiresCurrentTagAndConfirmationToReplaceDraft()
    {
        var (id, first, second, release) = await PublishTwoVersionsAsync();
        AssertStatus(400, await SendAsync("POST", RestoreRoute, id, release: release));
        AssertStatus(412, await SendAsync("POST", RestoreRoute, id, tag: first.Tag, release: release));

        var draft = await SaveDraftAsync(id, second.Document, second.Tag);
        AssertStatus(409, await SendAsync("POST", RestoreRoute, id, tag: draft.Tag, release: release));

        var restored = await SendAsync("POST", RestoreRoute, id, tag: draft.Tag, release: release, query: "?replaceDraft=true");
        AssertStatus(200, restored);
        Assert.Equal("Contact us", (string?)restored.Document["title"]);
        Assert.Equal("Second", (await GetSchemaAsync(id)).FormTitle);
        await using var db = TestDb.Open(Connection);
        Assert.Equal(2, await db.AuditLogs.CountAsync(Ct));
    }

    [Fact]
    public async Task PublishAddsVersionForRestoredRelease()
    {
        var (id, first, second, release) = await PublishTwoVersionsAsync();
        var restored = await SendAsync("POST", RestoreRoute, id, tag: second.Tag, release: release);

        var third = await PublishAsync(id, restored.Tag);

        AssertStatus(200, third);
        Assert.NotEqual(first.Revision, third.Revision);
        Assert.Equal("Contact us", (await GetSchemaAsync(id)).FormTitle);
        Assert.Equal(3, (int?)(await SendAsync("GET", ReleasesRoute, id)).Body!["total"]);
    }

    [Fact]
    public async Task FailedAuditWriteRollsBackPublish()
    {
        var (id, _, second, release) = await PublishTwoVersionsAsync();
        var restored = await SendAsync("POST", RestoreRoute, id, tag: second.Tag, release: release);
        await using var db = TestDb.Open(Connection);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER reject_publish BEFORE INSERT ON _audit_log
            BEGIN SELECT RAISE(ABORT, 'audit unavailable'); END;
            """, Ct);

        await Assert.ThrowsAsync<DbUpdateException>(() => PublishAsync(id, restored.Tag));

        Assert.Equal(2, (int?)(await SendAsync("GET", ReleasesRoute, id)).Body!["total"]);
        Assert.Equal("Second", (await GetSchemaAsync(id)).FormTitle);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_publish", Ct);
        AssertStatus(200, await PublishAsync(id, restored.Tag));
    }

    [Fact]
    public async Task FailedPublishCommitKeepsDraftAndLiveRelease()
    {
        var created = await CreateDraftAsync();
        var id = created.Id;
        var first = await PublishAsync(id, created.Tag);
        var live = (await GetSchemaAsync(id)).Body;
        var draft = first.Document;
        draft["title"] = "Next edition";
        var saved = await SaveDraftAsync(id, draft, first.Tag);

        // A deferred constraint fails after the release, form and audit writes all succeeded.
        await using var db = TestDb.Open(Connection);
        await db.Database.ExecuteSqlRawAsync("""
            PRAGMA foreign_keys=ON;
            CREATE TABLE commit_check (FormId TEXT REFERENCES _forms(Id) DEFERRABLE INITIALLY DEFERRED);
            CREATE TRIGGER reject_commit AFTER INSERT ON _form_releases
            BEGIN INSERT INTO commit_check VALUES ('missing'); END;
            """, Ct);
        var rejected = await Assert.ThrowsAsync<SqliteException>(() => PublishAsync(id, saved.Tag));
        Assert.Equal(787, rejected.SqliteExtendedErrorCode);

        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_commit", Ct);

        Assert.Single(db.FormReleases);
        Assert.Single(db.AuditLogs);
        Assert.True(JsonNode.DeepEquals(live, (await GetSchemaAsync(id)).Body));

        var retained = await GetDraftAsync(id);
        Assert.Equal(saved.Tag, retained.Tag);
        Assert.Equal("Next edition", (string?)retained.Document["title"]);
        AssertStatus(200, await PublishAsync(id, saved.Tag));

        var versions = await db.FormReleases.OrderBy(r => r.Version).Select(r => r.Version).ToArrayAsync(Ct);
        Assert.Equal([1, 2], versions);
        Assert.Equal(2, await db.AuditLogs.CountAsync(Ct));
    }

    [Fact]
    public async Task LegacyFormKeepsPublicUrlAfterPublish()
    {
        var created = await SendAsync("POST", FormsRoute, body: new JsonObject
        {
            ["tableId"] = ContactsId,
            ["title"] = "Original",
            ["layoutJson"] = """{"rows":[{"t":"row","cols":[{"items":["Subject"]}]}]}"""
        });
        var id = created.Id;
        var opened = await GetDraftAsync(id);
        Assert.False((bool)opened.Body!["hasDraft"]!);

        var draft = opened.Document;
        draft["title"] = "Draft";
        var saved = await SaveDraftAsync(id, draft, opened.Tag);
        AssertStatus(200, saved);
        Assert.Equal("Original", (await GetSchemaAsync(id)).FormTitle);
        AssertStatus(200, await PublishAsync(id, saved.Tag));
        Assert.Equal("Draft", (await GetSchemaAsync(id)).FormTitle);
    }

    [Fact]
    public async Task MigrationKeepsPublishedFormsDraftsAndReceipts()
    {
        await using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync(Ct);
        await using var db = TestDb.Open(connection);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261001125830_SqlSources", Ct);
        db.Tables.Add(new TableDefinition { Name = "Existing", Id = ContactsId });
        await db.SaveChangesAsync(Ct);

        var id = Ids.NewShortId(12);
        const string layout = """{"rows":[{"t":"row","cols":[{"items":["Name"]}]}]}""";
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO _forms (Id,TableId,Kind,Actions,Title,Description,LayoutJson,ConfigJson,IsReadOnly,IsPublished,CreatedAt,UpdatedAt)
            VALUES ({id},{ContactsId},'form','submit','Contact','',{layout},{new JsonObject().ToJsonString()},0,1,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)
            """, Ct);
        await migrator.MigrateAsync("20261215201224_FormSubmissions", Ct);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE _forms SET DraftJson = {new JsonObject { ["title"] = "Private draft" }.ToJsonString()} WHERE Id = {id};
            INSERT INTO _form_receipts (Id,FormId,PublishedRevision,RecordId,KeyHash,Digest,RowIdsJson,CreatedAt)
            VALUES ({Ids.NewShortId(12)},{id},{id},{Ids.NewShortId(12)},'key','digest','[]',CURRENT_TIMESTAMP)
            """, Ct);
        await db.Database.MigrateAsync(Ct);
        var form = await db.FormConfigs.SingleAsync(Ct);
        Assert.Equal(id, form.Id);
        Assert.True(form.IsPublished);
        Assert.Contains("Private draft", form.DraftJson);
        var release = Assert.Single(db.FormReleases);
        Assert.Equal(id, release.FormId);
        Assert.Equal(form.PublishedRevision, release.PublishedRevision);
        Assert.Null(release.AuthorId);
        Assert.Null(release.PublisherId);
        Assert.Null(release.PublishedAt);
        Assert.Equal("Contact", (string?)JsonNode.Parse(release.DocumentJson)!["title"]);
        Assert.Equal(layout, form.LayoutJson);
        Assert.NotEmpty(form.EditRevision);
        Assert.NotEmpty(form.PublishedRevision);

        db.FormConfigs.Remove(form);
        await db.SaveChangesAsync(Ct);
        Assert.Single(db.FormReleases);
        Assert.Equal(release.PublishedRevision, Assert.Single(db.SubmissionReceipts).PublishedRevision);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SubmitReturns409AfterPublishDuringBodyRead(bool useSubmissionsRoute)
    {
        var created = await CreateDraftAsync();
        var id = created.Id;
        var first = await PublishAsync(id, created.Tag);
        var revision = first.Revision;
        var document = first.Document;
        document["title"] = "Next";
        var saved = await SaveDraftAsync(id, document, first.Tag);
        var data = new JsonObject { ["Subject"] = "Example" };
        var body = useSubmissionsRoute ? SubmissionBody(revision, data) : data;
        var response = await SendAsync("POST", useSubmissionsRoute ? SubmissionsRoute : SubmitRoute, id, body,
            revision: revision, beforeRead: async () =>
            {
                AssertStatus(200, await PublishAsync(id, saved.Tag));
            });
        AssertStatus(409, response);
        Assert.Contains("Reload", response.Body!.ToString());

        await using var db = TestDb.Open(Connection);
        Assert.Empty(db.Records);
        Assert.Empty(db.SubmissionReceipts);
        Assert.Empty(db.PendingActionRuns);
    }

    [Fact]
    public async Task RecreatedFieldRequiresRebindBeforePublish()
    {
        await using var db = TestDb.Open(Connection);
        var field = await db.Fields.SingleAsync(f => f.Name == "Subject", Ct);
        var created = await CreateDraftAsync();
        var id = created.Id;
        var binding = Assert.Single(created.Document["contract"]!["bindings"]!.AsArray());
        Assert.Equal(field.Id, (string?)binding!["fieldId"]);

        var first = await PublishAsync(id, created.Tag);
        var release = (await db.FormReleases.SingleAsync(Ct)).Id;
        AssertStatus(409, await SendAsync("DELETE", TableRoute, ContactsId));
        AssertStatus(409, await SendAsync("DELETE", FieldRoute, ContactsId, field: field.Id));
        AssertStatus(409, await SendAsync("PATCH", FieldRoute, ContactsId, new JsonObject { ["name"] = "NewName" }, field: field.Id));
        AssertStatus(200, await GetSchemaAsync(id));

        db.Fields.Remove(field);
        await db.SaveChangesAsync(Ct);

        db.Fields.Add(new() { Id = Ids.NewShortId(12), TableId = ContactsId, Name = "Subject" });
        await db.SaveChangesAsync(Ct);
        AssertStatus(404, await GetSchemaAsync(id));
        AssertStatus(404, await SubmitAsync(id, new JsonObject { ["Subject"] = "Wrong" }));

        var withdrawn = await UnpublishAsync(id, first.Tag);
        var restored = await SendAsync("POST", RestoreRoute, id, release: release, tag: withdrawn.Tag);
        var issue = Assert.Single(restored.Diagnostics);
        Assert.Equal("field.changed", (string?)issue!["code"]);
        Assert.Equal((string?)binding["componentId"], (string?)issue["componentId"]);
        Assert.Equal("layout.rows[0].cols[0].items[0]", (string?)issue["path"]);
        Assert.Contains("fields", restored.Changes);

        var document = restored.Document;
        document.AsObject().Remove("contract");
        var saved = await SaveDraftAsync(id, document, restored.Tag);
        var denied = await PublishAsync(id, saved.Tag);
        AssertStatus(422, denied);
        Assert.Equal("field.changed", (string?)denied.Diagnostics[0]!["code"]);

        var reviewed = await SaveDraftAsync(id, document, saved.Tag, rebind: true);
        Assert.Empty(reviewed.Diagnostics);
        AssertStatus(200, await PublishAsync(id, reviewed.Tag));
        Assert.Empty(db.Records);
    }

    [Fact]
    public async Task UpgradePinsChildTableFields()
    {
        await using var db = TestDb.Open(Connection);
        var child = new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Replies",
            Fields =
            [
                ReferenceField("Parent", ContactsId),
                new() { Id = Ids.NewShortId(12), Name = "Reply" }
            ]
        };
        var form = new FormConfig
        {
            Id = Ids.NewShortId(12),
            TableId = ContactsId,
            Title = "Contact",
            LayoutJson = $$"""{"rows":[{"t":"row","cols":[{"items":["Subject"]}]},{"t":"child_table","table":"{{child.Id}}","refField":"Parent"}]}"""
        };
        db.Tables.Add(child);
        db.FormConfigs.Add(form);
        await db.SaveChangesAsync(Ct);

        var revision = form.PublishedRevision;
        await FormReview.UpgradeAsync(db, Ct);
        Assert.NotNull(form.ContractJson);
        Assert.False(FormPlan.Read(form.LayoutJson)!.RequiresSubmission);

        var initial = await GetSchemaAsync(form.Id);
        AssertStatus(200, initial);
        AssertStatus(409, await SendAsync("DELETE", TableRoute, child.Id));
        foreach (var f in child.Fields)
            AssertStatus(409, await SendAsync("DELETE", FieldRoute, child.Id, field: f.Id));

        child.Fields.Add(new() { Id = Ids.NewShortId(12), Name = "Confidential" });
        await db.SaveChangesAsync(Ct);

        await FormReview.UpgradeAsync(db, Ct);
        var schema = await GetSchemaAsync(form.Id);
        Assert.Equal(revision, (string?)schema.Body!["form"]!["publishedRevision"]);
        Assert.DoesNotContain("Confidential", schema.Body!.ToString());
        Assert.True(JsonNode.DeepEquals(initial.Body, schema.Body));

        db.Tables.Remove(child);
        await db.SaveChangesAsync(Ct);
        AssertStatus(404, await SendAsync("GET", HostedRoute, form.Id));
    }

    [Fact]
    public async Task DeleteReturns409ForFieldsAndTablesUsedByPublishedForms()
    {
        await using var db = TestDb.Open(Connection);
        var target = new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Products",
            Fields = [new() { Id = Ids.NewShortId(12), Name = "Name" }]
        };
        db.Tables.Add(target);
        var other = new FieldDefinition { Id = Ids.NewShortId(12), TableId = ContactsId, Name = "Other" };
        db.Fields.Add(other);
        db.Fields.Add(ReferenceField("Product", target.Id, ContactsId));
        await db.SaveChangesAsync(Ct);

        var form = await CreatePublishedFormAsync(audience: "public");
        AssertStatus(409, await SendAsync("DELETE", TableRoute, target.Id));
        AssertStatus(409, await SendAsync("DELETE", FieldRoute, target.Id, field: target.Fields[0].Id));

        var draft = await GetDraftAsync(form);
        var document = draft.Document;
        document["actions"] = new JsonArray("lookup");
        document["layout"] = new JsonArray();
        var saved = await SaveDraftAsync(form, document, draft.Tag);
        Assert.Contains("actions", saved.Changes);
        AssertStatus(200, await PublishAsync(form, saved.Tag));

        var subject = await db.Fields.SingleAsync(f => f.Name == "Subject", Ct);
        AssertStatus(409, await SendAsync("DELETE", FieldRoute, ContactsId, field: subject.Id));

        var list = await SendAsync("POST", FormsRoute, body: new JsonObject
        {
            ["tableId"] = ContactsId,
            ["kind"] = "list",
            ["title"] = "List",
            ["configJson"] = """{"columns":["Subject"],"filters":[{"field":"Other","op":"eq","value":"1"}]}"""
        });
        AssertStatus(200, list);
        AssertStatus(409, await SendAsync("DELETE", FieldRoute, ContactsId, field: other.Id));

        db.Fields.Remove(other);
        await db.SaveChangesAsync(Ct);
        AssertStatus(404, await SendAsync("GET", ListRoute, list.Id));
    }

    [Fact]
    public async Task PublishStoresActionHashWithoutCredentials()
    {
        await using var db = TestDb.Open(Connection);
        var action = new ActionDef
        {
            Id = Ids.NewShortId(12),
            Name = "Send",
            TableId = ContactsId,
            StepsJson = """[{"type":"httpRequest","url":"https://example.test","headers":{"Authorization":"private"}}]"""
        };
        db.Actions.Add(action);
        await db.SaveChangesAsync(Ct);

        var created = await CreateDraftAsync();
        var id = created.Id;
        Assert.DoesNotContain("private", created.Body!.ToString());
        Assert.Contains(ActionRunner.Hash(action.StepsJson), created.Body!.ToString());

        var first = await PublishAsync(id, created.Tag);
        AssertStatus(200, first);
        AssertStatus(200, await SubmitAsync(id, new JsonObject { ["Subject"] = "Example" }));
        Assert.Equal(ActionRunner.Hash(action.StepsJson), Assert.Single(db.PendingActionRuns).StepsHash);
        Assert.DoesNotContain("private", Assert.Single(db.FormReleases).ContractJson);
        AssertStatus(409, await SendAsync("DELETE", "/api/_admin/actions/{apid}", action.Id));

        action.StepsJson = "[]";
        await db.SaveChangesAsync(Ct);
        AssertStatus(404, await GetSchemaAsync(id));

        var draft = await GetDraftAsync(id);
        Assert.Contains("workflow.changed", draft.Diagnostics.ToString());
        Assert.Contains("actions", draft.Changes);
        AssertStatus(422, await PublishAsync(id, first.Tag));
    }

    [Fact]
    public async Task UpgradeKeepsLegacyLayoutAndDraft()
    {
        await using var db = TestDb.Open(Connection);
        var draft = (await CreateDraftAsync()).Document;
        draft.AsObject().Remove("contract");
        var form = new FormConfig
        {
            Id = Ids.NewShortId(12),
            TableId = ContactsId,
            Title = "Contact",
            LayoutJson = """[["Subject","spacer"]]""",
            DraftJson = draft.ToJsonString()
        };
        db.FormConfigs.Add(form);
        await db.SaveChangesAsync(Ct);

        await FormReview.UpgradeAsync(db, Ct);
        var layout = form.LayoutJson;
        var field = await db.Fields.SingleAsync(f => f.Name == "Subject", Ct);
        Assert.Equal(field.Id, Assert.Single(FormContract.Read(form.ContractJson)!.Bindings).FieldId);
        Assert.Equal(field.Id, Assert.Single(FormDocument.Current(form).Contract!.Bindings).FieldId);
        Assert.Equal("Contact us", FormDocument.Current(form).Title);

        await FormReview.UpgradeAsync(db, Ct);
        Assert.Equal(layout, form.LayoutJson);
        Assert.Equal("Contact", (await GetSchemaAsync(form.Id)).FormTitle);
    }
}
