using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

[Collection(nameof(UserAuthTests))]
public sealed class FormSensitiveTests : FormTestHost
{
    private const string Address = "Lindenlaan 47";

    private async Task<FieldDefinition> AddAddressAsync(AppDbContext db, bool sensitive = true)
    {
        var field = new FieldDefinition { Id = Ids.NewShortId(12), TableId = ContactsId, Name = "Address", DataType = "text", IsSensitive = sensitive };
        db.Fields.Add(field);
        db.Records.Add(new Record
        {
            Id = Ids.NewShortId(12),
            TableId = ContactsId,
            CreatedAt = DateTime.UtcNow,
            JsonData = new JsonObject { ["Subject"] = "Example", ["Address"] = Address }.ToJsonString()
        });
        await db.SaveChangesAsync(Ct);
        await RecordIndexes.SyncAsync(db, await db.Tables.Include(t => t.Fields).SingleAsync(t => t.Id == ContactsId, Ct));
        return field;
    }

    private async Task<(string Id, Response Published)> PublishFormAsync(string kind, string audience, JsonObject config, string? related = null, params string[] actions)
    {
        var created = await SendAsync("POST", DraftsRoute, body: new JsonObject { ["tableId"] = ContactsId, ["kind"] = kind, ["title"] = "Address book" });
        var document = created.Document;
        config["audience"] = audience;
        document["config"] = config;
        if (kind == "form") document["actions"] = new JsonArray([.. actions]);
        if (related != null)
            document["layout"]!["rows"]!.AsArray().Add(new JsonObject
            {
                ["t"] = "child_table",
                ["id"] = "visitLines01",
                ["table"] = related,
                ["refField"] = "Parent",
                ["columns"] = new JsonArray("Street")
            });
        var saved = await SaveDraftAsync(created.Id, document, created.Tag);
        return (created.Id, await PublishAsync(created.Id, saved.Tag));
    }

    private static JsonObject List() => new() { ["columns"] = new JsonArray("Subject", "Address") };

    private static JsonObject Lookup(params string[] result) => new()
    {
        ["matchFields"] = new JsonArray("Subject"),
        ["resultFields"] = new JsonArray([.. result])
    };

    [Theory]
    [InlineData("list")]
    [InlineData("form")]
    public async Task PublicFormRejectsSensitiveResult(string kind)
    {
        await using var db = TestDb.Open(Connection);
        await AddAddressAsync(db);

        var (_, published) = await PublishFormAsync(kind, "public", kind == "list" ? List() : Lookup("Subject", "Address"), actions: "lookup");

        AssertStatus(422, published);
        Assert.Contains("Address", published.Diagnostics.ToString());
    }

    [Fact]
    public async Task PublicLookupRejectsSensitiveChildColumn()
    {
        await using var db = TestDb.Open(Connection);
        var visits = Ids.NewShortId(12);
        db.Tables.Add(new TableDefinition
        {
            Id = visits,
            Name = "Visits",
            Fields = [ReferenceField("Parent", ContactsId), new() { Id = Ids.NewShortId(12), Name = "Street", DataType = "text", IsSensitive = true }]
        });
        await db.SaveChangesAsync(Ct);

        var (_, published) = await PublishFormAsync("form", "public", Lookup("Subject"), visits, "submit", "lookup");

        AssertStatus(422, published);
        Assert.Contains("Street", published.Diagnostics.ToString());
    }

    [Theory]
    [InlineData("list")]
    [InlineData("form")]
    public async Task MarkingFieldNamesPublicFormThatShowsIt(string kind)
    {
        await using var db = TestDb.Open(Connection);
        var field = await AddAddressAsync(db, sensitive: false);
        var (_, published) = await PublishFormAsync(kind, "public", kind == "list" ? List() : Lookup("Subject", "Address"), actions: "lookup");
        AssertStatus(200, published);

        var marked = await SendAsync("PATCH", FieldRoute, ContactsId, new JsonObject { ["isSensitive"] = true }, field: field.Id);

        AssertStatus(409, marked);
        Assert.Contains("Address book", marked.Body!.ToString());
        Assert.False(await db.Fields.AsNoTracking().Where(f => f.Id == field.Id).Select(f => f.IsSensitive).SingleAsync(Ct));
    }

    [Fact]
    public async Task PublicFormAcceptsSensitiveAnswer()
    {
        await using var db = TestDb.Open(Connection);
        var field = await AddAddressAsync(db, sensitive: false);
        var (id, published) = await PublishFormAsync("form", "public", [], actions: "submit");
        AssertStatus(200, published);
        AssertStatus(200, await SendAsync("PATCH", FieldRoute, ContactsId, new JsonObject { ["isSensitive"] = true }, field: field.Id));

        AssertStatus(200, await GetSchemaAsync(id));
        var sent = await SubmitAsync(id, new JsonObject { ["Subject"] = "New", ["Address"] = "Kerkstraat 9" });

        AssertStatus(200, sent);
        Assert.DoesNotContain("Kerkstraat", sent.Body!.ToString());
        var record = await db.Records.AsNoTracking().SingleAsync(r => r.Id == sent.RecordId, Ct);
        Assert.Contains("Kerkstraat 9", record.JsonData);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignedInFormFollowsAccountPermission(bool allowed)
    {
        await using var db = TestDb.Open(Connection);
        var token = await SignInAsync(db);
        await AddAddressAsync(db);
        await db.UserAccounts.ExecuteUpdateAsync(a => a.SetProperty(x => x.CanReadSensitive, allowed), Ct);
        var (list, listed) = await PublishFormAsync("list", "authenticated", List());
        var (lookup, looked) = await PublishFormAsync("form", "authenticated", Lookup("Subject", "Address"), actions: "lookup");
        AssertStatus(200, listed);
        AssertStatus(200, looked);

        foreach (var reply in new[]
        {
            await SendAsync("GET", ListRoute, list, token: token),
            await SendAsync("GET", HostedRoute, list, token: token),
            await SendAsync("GET", SubmitRoute, lookup, token: token)
        })
        {
            AssertStatus(200, reply);
            Assert.Contains("Example", reply.Body!.ToString());
            Assert.Equal(allowed, reply.Body!.ToString().Contains(Address, StringComparison.Ordinal));
        }

        var found = await SendAsync("GET", ListRoute, list, token: token, query: "?q=Lindenlaan");
        Assert.Equal(0, (int)found.Body!["total"]!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OwnerNeedsPermissionToReadOwnAnswer(bool allowed)
    {
        await using var db = TestDb.Open(Connection);
        var token = await SignInAsync(db);
        await AddAddressAsync(db);
        db.Fields.Add(new FieldDefinition { Id = Ids.NewShortId(12), TableId = ContactsId, Name = "Owner", IsHidden = true });
        await db.SaveChangesAsync(Ct);
        await db.UserAccounts.ExecuteUpdateAsync(a => a.SetProperty(x => x.CanReadSensitive, allowed), Ct);
        var (id, published) = await PublishFormAsync("form", "authenticated", new JsonObject { ["ownerField"] = "Owner" }, actions: ["submit", "view", "update"]);
        AssertStatus(200, published);
        var sent = await SendAsync("POST", SubmissionsRoute, id,
            SubmissionBody(published.Revision, new JsonObject { ["Subject"] = "Mine", ["Address"] = Address }), token: token);
        AssertStatus(200, sent);

        var view = await SendAsync("GET", RecordRoute, id, token: token, record: sent.RecordId);
        AssertStatus(200, view);
        Assert.Equal(allowed, view.Body!.ToString().Contains(Address, StringComparison.Ordinal));

        var edit = await SendAsync("PATCH", RecordRoute, id, SubmissionBody(published.Revision, new JsonObject { ["Subject"] = "Edited" }), view.Tag, token,
            record: sent.RecordId, retry: Guid.NewGuid().ToString());
        AssertStatus(200, edit);
        var stored = await db.Records.AsNoTracking().SingleAsync(r => r.Id == sent.RecordId, Ct);
        Assert.Contains(Address, stored.JsonData);
        Assert.Contains("Edited", stored.JsonData);
    }
}
