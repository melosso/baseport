using Xunit;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Baseport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Baseport.Tests;

[Collection(nameof(RecordEvents))]
public class FormEndpointsTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly IDataProtectionProvider _protection = new EphemeralDataProtectionProvider();

    public FormEndpointsTests()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();
        _db = TestDb.Open(_connection);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
        GC.SuppressFinalize(this);
    }

    private TableDefinition Seed(string name, params FieldDefinition[] fields)
    {
        var table = new TableDefinition { Id = Ids.NewShortId(12), Name = name, Fields = fields.ToList() };
        _db.Tables.Add(table);
        _db.SaveChanges();
        RecordIndexes.SyncAsync(_db, table).GetAwaiter().GetResult();
        return table;
    }

    private (TableDefinition Header, TableDefinition Lines) SeedHeaderAndLines()
    {
        var header = Seed("Orders", new FieldDefinition { Id = Ids.NewShortId(12), Name = "Reference", DataType = "text" });
        var lines = Seed("OrderLines",
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "OrderId", DataType = "reference", OptionsJson = $$"""{"tableId":"{{header.Id}}"}""" },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Sku", DataType = "text" });
        return (header, lines);
    }

    private static FormConfig Form(string tableId, string layoutJson) => new()
    {
        Id = Ids.NewShortId(12),
        TableId = tableId,
        Kind = FormKinds.Form,
        Actions = FormActions.Submit,
        Title = "Order form",
        LayoutJson = layoutJson,
        ConfigJson = "{}",
        IsPublished = true
    };

    [Fact]
    public async Task ChildTableBlockResolvesBackReference()
    {
        var (header, lines) = SeedHeaderAndLines();
        var form = Form(header.Id, $$"""{"rows":[{"t":"child_table","table":"{{lines.Id}}","refField":"OrderId","columns":["Sku"]}]}""");

        var (child, childFields, block) = await FormEndpoints.ChildTableBlockAsync(_db, header, FormPlan.Read(form.LayoutJson)!.ChildFor(lines.Id), TestContext.Current.CancellationToken);

        Assert.NotNull(child);
        Assert.NotNull(block);
        Assert.Equal("OrderId", block!.RefField.Name);
        Assert.Equal(new[] { "Sku" }, block.Columns);
        Assert.Equal(2, childFields.Count);
    }

    [Fact]
    public async Task ChildTableBlockIsNullForTableOutsideLayout()
    {
        var (header, lines) = SeedHeaderAndLines();
        var form = Form(header.Id, "{\"rows\":[]}");

        var (_, _, block) = await FormEndpoints.ChildTableBlockAsync(_db, header, FormPlan.Read(form.LayoutJson)!.ChildFor(lines.Id), TestContext.Current.CancellationToken);

        Assert.Null(block);
    }

    [Fact]
    public async Task ChildTableRejectsFieldWithoutBackReference()
    {
        var (header, lines) = SeedHeaderAndLines();

        var form = Form(header.Id, $$"""{"rows":[{"t":"child_table","table":"{{lines.Id}}","refField":"Sku"}]}""");

        var (_, _, block) = await FormEndpoints.ChildTableBlockAsync(_db, header, FormPlan.Read(form.LayoutJson)!.ChildFor(lines.Id), TestContext.Current.CancellationToken);

        Assert.Null(block);
    }

    [Fact]
    public async Task DefaultColumnsSkipReference()
    {
        var (header, lines) = SeedHeaderAndLines();

        var form = Form(header.Id, $$"""{"rows":[{"t":"child_table","table":"{{lines.Id}}","refField":"OrderId"}]}""");

        var (_, childFields, block) = await FormEndpoints.ChildTableBlockAsync(_db, header, FormPlan.Read(form.LayoutJson)!.ChildFor(lines.Id), TestContext.Current.CancellationToken);
        var visible = FormEndpoints.VisibleChildColumns(childFields, block!);

        Assert.DoesNotContain(visible, f => f.Name == "OrderId");
        Assert.Contains(visible, f => f.Name == "Sku");
    }

    [Fact]
    public void ChildTableIdsReturnsEveryTable()
    {
        var layout = """{"rows":[{"t":"child_table","table":"tbl_a"},{"t":"row"},{"t":"child_table","table":"tbl_b"}]}""";
        Assert.Equal(new[] { "tbl_a", "tbl_b" }, FormPlan.Read(layout)!.Children.Select(c => c.TableId));
    }

    [Fact]
    public void ChildTableIdsReturnsEmptyForInvalidLayout()
    {
        Assert.Empty(FormPlan.Read("[]")!.Children);
        Assert.Null(FormPlan.Read("not json"));
    }

    private static readonly IReadOnlyList<RouteEndpoint> Routes = ApiContractTests.Endpoints();

    private async Task<(int Status, JsonNode? Body)> RequestAsync(FormConfig form, string route,
        HttpContent? content = null, string? fieldName = null, string? childId = null, string? parentId = null, string? proof = null, string? q = null,
        string? key = null, AppDbContext? database = null, CancellationToken? cancellation = null,
        string? token = null, string? attachment = null)
    {
        var method = content is null ? "GET" : "POST";
        var endpoint = Routes.Single(e => e.RoutePattern.RawText == "/api/forms/{fpid}/" + route
            && e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Contains(method));
        await using var services = new ServiceCollection().AddLogging().AddSingleton(database ?? _db).AddSingleton(_protection).AddHttpClient().BuildServiceProvider();
        var ctx = new DefaultHttpContext { RequestServices = services };
        ctx.RequestAborted = cancellation ?? TestContext.Current.CancellationToken;
        ctx.Request.Method = method;
        if (token != null) ctx.Request.Headers.Authorization = "Bearer " + token;
        if (attachment != null) ctx.Request.RouteValues["attachmentId"] = attachment;
        ctx.Request.RouteValues["fpid"] = form.Id;
        if (fieldName != null) ctx.Request.RouteValues["fieldName"] = fieldName;
        if (childId != null) ctx.Request.RouteValues["childTable"] = childId;
        if (key != null)
        {
            ctx.Request.Headers["Idempotency-Key"] = key;
            ctx.Request.Headers["X-Form-Session"] = _session;
        }
        if (proof != null) ctx.Request.Headers["X-Form-Parent"] = proof;
        if (q != null) ctx.Request.QueryString = new QueryString("?q=" + q);
        if (parentId != null) ctx.Request.QueryString = new QueryString("?refId=" + parentId);
        if (content != null)
        {
            ctx.Request.ContentType = content.Headers.ContentType!.ToString();
            ctx.Request.Body = await content.ReadAsStreamAsync(TestContext.Current.CancellationToken);
            ctx.Request.ContentLength = ctx.Request.Body.Length;
        }
        using var output = new MemoryStream();
        ctx.Response.Body = output;
        await endpoint.RequestDelegate!(ctx);
        if (ctx.Response.ContentType == "application/octet-stream")
            return (ctx.Response.StatusCode, JsonValue.Create(System.Text.Encoding.UTF8.GetString(output.ToArray())));
        return (ctx.Response.StatusCode, output.Length == 0 ? null : JsonNode.Parse(output.ToArray()));
    }

    private readonly string _session = Guid.NewGuid().ToString();

    [Fact]
    public async Task CompleteSubmissionRollsBackInvalidSecondLineAndRetriesOnce()
    {
        var (header, lines) = SeedHeaderAndLines();
        lines.Fields.Single(f => f.Name == "Sku").IsRequired = true;
        header.Fields.Add(new() { Id = Ids.NewShortId(12), Name = "Document", DataType = "file", IsRequired = true });
        var form = Form(header.Id, $$"""
            {"rows":[{"t":"row","cols":[{"items":["Reference","Document"]}]},
                     {"t":"child_table","id":"orderLines01","table":"{{lines.Id}}","refField":"OrderId","columns":["Sku"]}]}
            """);
        _db.FormConfigs.Add(form);
        _db.Actions.Add(new() { Id = Ids.NewShortId(12), TableId = header.Id, Name = "Confirm" });
        _db.SaveChanges();
        var ct = TestContext.Current.CancellationToken;
        await ActionDefCache.ReloadFromDbAsync(_db, ct);
        var events = RecordEvents.TrySubscribe()!;
        var key = Guid.NewGuid().ToString();
        async Task<(int Status, JsonNode? Body)> Submit(string sku, string file = "invoice", string name = "invoice.txt")
        {
            using var body = new MultipartFormDataContent
            {
                { new StringContent($$"""
                    {"publishedRevision":"{{form.PublishedRevision}}","parent":{"Reference":"A"},
                     "children":{"orderLines01":[{"Sku":"X"},{"Sku":"{{sku}}"}] } }
                    """), "document" },
                { new StringContent(file), "Document", name }
            };
            return await RequestAsync(form, "submissions", body, key: key);
        }
        try
        {
            using var upload = new MultipartFormDataContent
            {
                { new StringContent($$$"""{"publishedRevision":"{{{form.PublishedRevision}}}","parent":{"Reference":"A"},"children":{}}"""), "document" },
                { new ByteArrayContent(new byte[128 * 1024]), "Document", "interrupted.txt" }
            };
            var bytes = await upload.ReadAsByteArrayAsync(ct);
            using var interrupted = new ByteArrayContent(bytes, 0, bytes.Length - 4096);
            interrupted.Headers.ContentType = upload.Headers.ContentType;
            Assert.Equal(400, (await RequestAsync(form, "submissions", interrupted, key: key)).Status);

            var bad = await Submit("");
            Assert.Equal(422, bad.Status);
            Assert.Equal("orderLines01", (string?)bad.Body!["componentId"]);
            Assert.Equal(1, (int?)bad.Body["rowIndex"]);
            Assert.Equal("Sku", (string?)bad.Body["invalid"]![0]);
            Assert.Null(bad.Body["redirect"]);
            Assert.Equal(400, (await Submit("Y", name: "invoice.exe")).Status);
            var quota = FileStore.CapBytes;
            try
            {
                FileStore.CapBytes = 0;
                Assert.Equal(507, (await Submit("Y")).Status);
            }
            finally { FileStore.CapBytes = quota; }
            await _db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER reject_receipt BEFORE INSERT ON _form_receipts
                BEGIN SELECT RAISE(ABORT, 'receipt unavailable'); END;
                """, ct);
            await Assert.ThrowsAsync<DbUpdateException>(() => Submit("Y"));
            await _db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_receipt", ct);
            // Force SQLite itself to reject COMMIT after all inserts have succeeded.
            await _db.Database.ExecuteSqlRawAsync("""
                PRAGMA foreign_keys=ON;
                CREATE TABLE commit_check (RecordId TEXT REFERENCES _records(Id) DEFERRABLE INITIALLY DEFERRED);
                CREATE TRIGGER reject_commit AFTER INSERT ON _form_receipts
                BEGIN INSERT INTO commit_check VALUES ('missing'); END;
                """, ct);
            var rejected = await Assert.ThrowsAsync<SqliteException>(() => Submit("Y"));
            Assert.Equal(787, rejected.SqliteExtendedErrorCode);
            await _db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_commit", ct);
            Assert.Empty(_db.Records);
            Assert.Empty(_db.PendingActionRuns);
            Assert.Empty(_db.SubmissionReceipts);
            Assert.Empty(_db.FormAttachments);
            Assert.False(events.Reader.TryRead(out _));

            var saved = await Submit("Y");
            Assert.Equal(200, saved.Status);
            Assert.Equal(Assert.Single(_db.SubmissionReceipts).Id, (string?)saved.Body!["receiptId"]);
            var attachment = Assert.Single(_db.FormAttachments);
            Assert.Equal("invoice", System.Text.Encoding.UTF8.GetString(attachment.Content));
            Assert.Equal(404, (await RequestAsync(form, "attachments/{attachmentId}", attachment: attachment.Id)).Status);
            Assert.True(JsonNode.DeepEquals(saved.Body, (await Submit("Y")).Body));
            Assert.Equal(409, (await Submit("Y", "changed")).Status);
            Assert.Equal(409, (await Submit("Z")).Status);
            var order = Assert.Single(_db.Records.Where(r => r.TableId == header.Id));
            Assert.Equal(order.Id, (string?)saved.Body["recordId"]);
            var children = await _db.Records.Where(r => r.TableId == lines.Id).ToListAsync(ct);
            Assert.Equal(2, children.Count);
            Assert.All(children, row => Assert.Equal(order.Id, (string?)JsonNode.Parse(row.JsonData)!["OrderId"]));
            Assert.Single(_db.PendingActionRuns);
            Assert.Equal(3, events.Reader.Count);
        }
        finally
        {
            RecordEvents.Unsubscribe(events);
            ActionDefCache.Reload([]);
            await _db.Records.ExecuteDeleteAsync(ct);
            await FileStore.CountPrivateAsync(_db, ct);
        }
    }

    [Fact]
    public async Task SubmissionRequiresThePublishedContractAndServerOwnedLinks()
    {
        var (header, lines) = SeedHeaderAndLines();
        var form = Form(header.Id, $$"""
            {"rows":[{"t":"child_table","table":"{{lines.Id}}","refField":"OrderId","columns":["Sku"]}]}
            """);
        var draft = FormDocument.Current(form);
        draft.ApplyTo(form);
        var component = Assert.Single(FormPlan.Read(form.LayoutJson)!.Children);
        Assert.NotNull(component.Id);
        Assert.Equal(component.Id, Assert.Single(FormPlan.Read(FormDocument.Current(form).Layout.GetRawText())!.Children).Id);
        _db.FormConfigs.Add(form);
        _db.SaveChanges();
        var key = Guid.NewGuid().ToString();
        var document = new JsonObject
        {
            ["publishedRevision"] = form.PublishedRevision,
            ["parent"] = new JsonObject(),
            ["children"] = new JsonObject { [component.Id] = new JsonArray(new JsonObject { ["Sku"] = "One" }) }
        };
        async Task<int> Post(string? retryKey, string path = "submissions")
        {
            using var body = new StringContent(document.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
            return (await RequestAsync(form, path, body, childId: lines.Id, key: retryKey)).Status;
        }

        Assert.Equal(409, await Post(key, "form"));
        Assert.Equal(409, await Post(key, "child/{childTable}"));
        Assert.Equal(400, await Post(null));
        Assert.Equal(400, await Post("weak"));
        using var oversized = new StringContent(new string(' ', (int)BodyLimits.TransactionBytes + 1), System.Text.Encoding.UTF8, "application/json");
        Assert.Equal(413, (await RequestAsync(form, "submissions", oversized, key: key)).Status);
        document["publishedRevision"] = "old";
        Assert.Equal(409, await Post(key));
        document["publishedRevision"] = form.PublishedRevision;
        var blocks = document["children"]!.AsObject();
        blocks["unknown"] = new JsonArray();
        Assert.Equal(400, await Post(key));
        blocks.Remove("unknown");
        var rows = blocks[component.Id]!.AsArray();
        rows[0]!["OrderId"] = "another";
        Assert.Equal(400, await Post(key));
        rows[0]!.AsObject().Remove("OrderId");
        while (rows.Count < RecordTransactions.MaxOperations) rows.Add(new JsonObject());
        Assert.Equal(400, await Post(key));
        Assert.Empty(_db.Records);
        Assert.Empty(_db.SubmissionReceipts);
        rows.Clear();
        rows.Add(new JsonObject { ["Sku"] = "Two" });
        Assert.Equal(200, await Post(key));
        await _db.Tables.Where(t => t.Id == lines.Id).ExecuteUpdateAsync(set => set.SetProperty(t => t.CreateRule, "0"), TestContext.Current.CancellationToken);
        Assert.Equal(403, await Post(key));
        Assert.Single(_db.SubmissionReceipts);
    }

    [Fact]
    public async Task ConcurrentSubmissionsAndRestartReturnOneReceiptAndOnePendingAction()
    {
        var ct = TestContext.Current.CancellationToken;
        var path = Path.GetTempFileName();
        var connection = $"Data Source={path};Pooling=False";
        var table = new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Orders",
            Fields =
            [
                new() { Id = Ids.NewShortId(12), Name = "Reference", DataType = "text", IsUnique = true },
                new() { Id = Ids.NewShortId(12), Name = "Document", DataType = "file" }
            ]
        };
        var lines = new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "OrderLines",
            Fields =
            [
                new() { Id = Ids.NewShortId(12), Name = "OrderId", DataType = "reference", OptionsJson = $$"""{"tableId":"{{table.Id}}"}""" },
                new() { Id = Ids.NewShortId(12), Name = "Sku", DataType = "text", IsRequired = true }
            ]
        };
        var form = Form(table.Id, $$"""
            {"rows":[{"t":"row","cols":[{"items":["Reference","Document"]}]},
                     {"t":"child_table","id":"orderLines01","table":"{{lines.Id}}","refField":"OrderId","columns":["Sku"]}]}
            """);
        var key = Guid.NewGuid().ToString();
        async Task<JsonNode?> Send(bool reversed)
        {
            await using var db = TestDb.Open(connection);
            const string children = """{"orderLines01":[{"Sku":"X"},{"Sku":"Y"}]}""";
            var json = reversed
                ? $$$"""{"children":{{{children}}},"publishedRevision":"{{{form.PublishedRevision}}}","parent":{"Reference":"A"}}"""
                : $$$"""{"publishedRevision":"{{{form.PublishedRevision}}}","parent":{"Reference":"A"},"children":{{{children}}}}""";
            using var content = new MultipartFormDataContent
            {
                { new StringContent(json), "document" },
                { new StringContent("invoice"), "Document", "invoice.txt" }
            };
            var result = await RequestAsync(form, "submissions", content, key: key, database: db);
            Assert.Equal(200, result.Status);
            return result.Body;
        }
        try
        {
            await using (var seed = TestDb.Open(connection))
            {
                await seed.Database.MigrateAsync(ct);
                seed.AddRange(table, lines, form, new ActionDef
                {
                    Id = Ids.NewShortId(12),
                    TableId = table.Id,
                    Name = "Confirm",
                    StepsJson = """[{"type":"updateRecord","setJson":{"Reference":"'confirmed'"}}]"""
                });
                await seed.SaveChangesAsync(ct);
                await RecordIndexes.SyncAsync(seed, table);
                await RecordIndexes.SyncAsync(seed, lines);
                await ActionDefCache.ReloadFromDbAsync(seed, ct);
            }
            var replies = await Task.WhenAll(Task.Run(() => Send(false), ct), Task.Run(() => Send(true), ct));
            Assert.True(JsonNode.DeepEquals(replies[0], replies[1]));
            var retries = await Task.WhenAll(Task.Run(() => Send(true), ct), Task.Run(() => Send(false), ct));
            Assert.All(retries, response => Assert.True(JsonNode.DeepEquals(replies[0], response)));
            await using var reopened = TestDb.Open(connection);
            Assert.Single(reopened.SubmissionReceipts);
            var run = Assert.Single(reopened.PendingActionRuns);
            Assert.Single(reopened.FormAttachments);
            Assert.Equal(2, await reopened.Records.CountAsync(r => r.TableId == lines.Id, ct));
            Assert.Equal(Assert.Single(reopened.Records.Where(r => r.TableId == table.Id)).Id, run.RecordId);
            await using var services = new ServiceCollection().AddHttpClient().BuildServiceProvider();
            await ActionRunner.RunAsync(reopened, run, services.GetRequiredService<IHttpClientFactory>(), Serilog.Log.Logger, ct);
            await reopened.SaveChangesAsync(ct);
            Assert.Equal(ActionRunStatus.Done, run.Status);
            var updated = await reopened.Records.AsNoTracking().SingleAsync(r => r.TableId == table.Id, ct);
            Assert.Equal("confirmed", (string?)JsonNode.Parse(updated.JsonData)!["Reference"]);
            Assert.True(JsonNode.DeepEquals(replies[0], await Send(true)));
            Assert.Single(reopened.PendingActionRuns);
        }
        finally
        {
            ActionDefCache.Reload([]);
            File.Delete(path);
            await FileStore.CountPrivateAsync(_db, ct);
        }
    }

    [Fact]
    public async Task CancellationAfterParentSaveRollsBackBeforePublishingEvents()
    {
        var (header, _) = SeedHeaderAndLines();
        var form = Form(header.Id, """{"rows":[{"t":"row","cols":[{"items":["Reference"]}]}]}""");
        _db.FormConfigs.Add(form);
        _db.SaveChanges();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        _db.SavedChanges += (_, _) => cancel.Cancel();
        var events = RecordEvents.TrySubscribe()!;
        try
        {
            using var body = new StringContent($$$"""{"publishedRevision":"{{{form.PublishedRevision}}}","parent":{"Reference":"A"},"children":{}}""",
                System.Text.Encoding.UTF8, "application/json");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                RequestAsync(form, "submissions", body, key: Guid.NewGuid().ToString(), cancellation: cancel.Token));
            Assert.Empty(_db.Records);
            Assert.Empty(_db.SubmissionReceipts);
            Assert.False(events.Reader.TryRead(out _));
        }
        finally { RecordEvents.Unsubscribe(events); }
    }

    [Fact]
    public async Task PrivateAttachmentRequiresOwnerSessionRowAndFieldAccess()
    {
        var ct = TestContext.Current.CancellationToken;
        UserTokens.Initialize(null);
        var settings = new AppSettings { PublicAuthEnabled = true };
        UserTokens.Configure(settings);
        var owner = new UserAccount { Id = Ids.NewShortId(12), Username = "owner", Role = AccountRoles.User };
        var other = new UserAccount { Id = Ids.NewShortId(12), Username = "other", Role = AccountRoles.User };
        _db.AddRange(settings, owner, other);
        var token = (await UserTokens.IssueAsync(_db, owner, DateTime.UtcNow)).AuthToken;
        var otherToken = (await UserTokens.IssueAsync(_db, other, DateTime.UtcNow)).AuthToken;
        var table = Seed("Orders", new FieldDefinition { Id = Ids.NewShortId(12), Name = "Document", DataType = "file" });
        var form = Form(table.Id, """{"rows":[{"t":"row","cols":[{"items":["Document"]}]}]}""");
        form.ConfigJson = """{"audience":"authenticated"}""";
        _db.FormConfigs.Add(form);
        await _db.SaveChangesAsync(ct);
        var key = Guid.NewGuid().ToString();
        async Task<int> Submit()
        {
            using var body = new MultipartFormDataContent
            {
                { new StringContent($$$"""{"publishedRevision":"{{{form.PublishedRevision}}}","parent":{},"children":{}}"""), "document" },
                { new StringContent("private"), "Document", "order.txt" }
            };
            return (await RequestAsync(form, "submissions", body, key: key, token: token)).Status;
        }

        Assert.Equal(200, await Submit());
        var file = Assert.Single(_db.FormAttachments);
        Assert.Equal(file.Path, (string?)JsonNode.Parse(Assert.Single(_db.Records).JsonData)!["Document"]);
        Task<(int Status, JsonNode? Body)> Read(string? bearer) =>
            RequestAsync(form, "attachments/{attachmentId}", token: bearer, attachment: file.Id);

        Assert.Equal("private", (string?)(await Read(token)).Body);
        Assert.Equal(404, (await Read(null)).Status);
        Assert.Equal(404, (await Read(otherToken)).Status);
        await _db.Fields.ExecuteUpdateAsync(set => set.SetProperty(f => f.ReadRule, "0"), ct);
        Assert.Equal(404, (await Read(token)).Status);
        await _db.Fields.ExecuteUpdateAsync(set => set.SetProperty(f => f.ReadRule, ""), ct);
        await _db.Tables.ExecuteUpdateAsync(set => set.SetProperty(t => t.ReadRule, "0"), ct);
        Assert.Equal(404, (await Read(token)).Status);
        await _db.Tables.ExecuteUpdateAsync(set => set.SetProperty(t => t.ReadRule, ""), ct);
        await UserTokens.RevokeAllAsync(_db, owner.Id);
        Assert.Equal(404, (await Read(token)).Status);
        Assert.Equal(404, await Submit());
        Assert.Single(_db.SubmissionReceipts);
        await _db.Records.ExecuteDeleteAsync(ct);
        Assert.Empty(_db.FormAttachments);
        await FileStore.CountPrivateAsync(_db, ct);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SubmitAcceptsOnlyLayoutInputsEvenWhenLookupReturnsOtherFields(bool multipart)
    {
        var table = Seed("Cases",
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Subject", DataType = "text" },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Status", DataType = "text", DefaultValue = "pending" },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Internal", DataType = "text" });
        var form = Form(table.Id, """{"rows":[{"t":"container","rows":[{"t":"row","cols":[{"items":["Subject"]}]}]}]}""");
        form.Actions = "submit,lookup";
        form.ConfigJson = """{"matchFields":["Subject"],"resultFields":["Status"]}""";
        _db.FormConfigs.Add(form);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        using HttpContent body = multipart
            ? new MultipartFormDataContent
            {
                { new StringContent("Broken"), "Subject" },
                { new StringContent("approved"), "Status" },
                { new StringContent("private"), "Internal" }
            }
            : new StringContent("""{"Subject":"Broken","Status":"approved","Internal":"private"}""", System.Text.Encoding.UTF8, "application/json");
        var response = await RequestAsync(form, "form", body);
        Assert.Equal(200, response.Status);
        var saved = JsonNode.Parse((await _db.Records.SingleAsync(TestContext.Current.CancellationToken)).JsonData)!;
        Assert.Equal("Broken", (string?)saved["Subject"]);
        Assert.Equal("pending", (string?)saved["Status"]);
        Assert.Null(saved["Internal"]);

        var schema = await RequestAsync(form, "schema");
        var fields = schema.Body!["table"]!["fields"]!.AsArray().Select(f => (string?)f!["name"]).Order();
        Assert.Equal(["Status", "Subject"], fields);
    }

    [Theory]
    [InlineData("US", "external", false)]
    [InlineData("NL", "internal", false)]
    [InlineData("NL", "external", true)]
    public async Task SubmitRespectsBothContainerAndRowConditions(string country, string kind, bool active)
    {
        var table = Seed("Addresses",
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Country", DataType = "text" },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Kind", DataType = "text" },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Address", DataType = "text" });
        var form = Form(table.Id, """
            {"rows":[
                {"t":"container","showIf":"data.Country === 'NL'","rows":[
                    {"t":"row","showIf":"data.Kind === 'external'","cols":[{"items":["Address"]}]}]},
                {"t":"group","cols":[{"items":["Kind","Country"]}]}
            ]}
            """);
        _db.FormConfigs.Add(form);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        using var body = new StringContent($$"""{"Country":"{{country}}","Kind":"{{kind}}","Address":"Canal"}""",
            System.Text.Encoding.UTF8, "application/json");
        Assert.Equal(200, (await RequestAsync(form, "form", body)).Status);
        var saved = JsonNode.Parse((await _db.Records.SingleAsync(TestContext.Current.CancellationToken)).JsonData)!;
        Assert.Equal(active ? "Canal" : null, (string?)saved["Address"]);
    }

    [Theory]
    [InlineData("lookup", """{"matchFields":["Subject"],"resultFields":["Deleted"]}""")]
    [InlineData("list", """{"columns":["Deleted"]}""")]
    [InlineData("list", """{"columns":["Subject"],"filters":[{"field":"Deleted","value":"Public"}]}""")]
    public async Task UnresolvedSelectionDoesNotExpandToEveryColumn(string action, string config)
    {
        var table = Seed("Cases", new FieldDefinition { Id = Ids.NewShortId(12), Name = "Subject", DataType = "text" });
        var form = Form(table.Id, "[]");
        if (action == "list") form.Kind = FormKinds.List;
        else form.Actions = action;
        form.ConfigJson = config;
        _db.FormConfigs.Add(form);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(404, (await RequestAsync(form, "schema")).Status);
    }

    [Theory]
    [InlineData("""[["Subject","spacer"]]""")]
    [InlineData("""[{"t":"row","cols":[{"items":["Subject"]}]}]""")]
    [InlineData("""{"rows":[{"t":"line_items","field":"Subject"}]}""")]
    public void LayoutReaderAcceptsLegacyAndStructuredBindings(string layout) =>
        Assert.Equal(["Subject"], FormPlan.Read(layout)!.Bindings.Keys);

    [Fact]
    public async Task ReferenceSearchRequiresAnEditableBinding()
    {
        var table = Seed("Orders",
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Subject", DataType = "text" },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Customer", DataType = "reference" });
        var form = Form(table.Id, """{"rows":[{"t":"group","cols":[{"items":["Subject"]}]}]}""");
        _db.FormConfigs.Add(form);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(404, (await RequestAsync(form, "reference/{fieldName}", fieldName: "Customer")).Status);
    }

    [Fact]
    public async Task ChildWriteUsesOnlyBlockColumnsAndServerParent()
    {
        var (header, lines) = SeedHeaderAndLines();
        lines.Fields.Add(new FieldDefinition { Id = Ids.NewShortId(12), Name = "Price", DataType = "number", DefaultValue = "12" });
        var form = Form(header.Id, $$"""{"rows":[{"t":"child_table","table":"{{lines.Id}}","refField":"OrderId","columns":["Sku"]}]}""");
        form.Actions = "submit,lookup";
        form.ConfigJson = """{"matchFields":["Reference"],"resultFields":["Reference"]}""";
        var other = new Record { Id = Ids.NewShortId(12), TableId = header.Id, JsonData = """{"Reference":"Test"}""" };
        _db.Records.Add(other);
        _db.FormConfigs.Add(form);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        using var parentBody = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
        var created = await RequestAsync(form, "form", parentBody);
        Assert.Equal(200, created.Status);
        var parent = created.Body!["recordId"]!.GetValue<string>();
        var proof = created.Body["childToken"]!.GetValue<string>();
        const string path = "child/{childTable}";
        using var body = new StringContent("""{"Sku":"BLUE","Price":1,"OrderId":"other"}""", System.Text.Encoding.UTF8, "application/json");
        Assert.Equal(404, (await RequestAsync(form, path, body, childId: lines.Id, parentId: parent)).Status);
        Assert.Equal(404, (await RequestAsync(form, path, body, childId: lines.Id, parentId: parent, proof: "bad")).Status);
        Assert.Equal(404, (await RequestAsync(form, path, body, childId: lines.Id, parentId: other.Id, proof: proof)).Status);
        Assert.Equal(404, (await RequestAsync(form, path, childId: lines.Id, parentId: parent, proof: proof)).Status);
        var lookup = await RequestAsync(form, "form", q: "Test");
        var read = lookup.Body!["childToken"]!.GetValue<string>();
        Assert.Equal(200, (await RequestAsync(form, path, childId: lines.Id, parentId: other.Id, proof: read)).Status);
        Assert.Equal(404, (await RequestAsync(form, path, body, childId: lines.Id, parentId: other.Id, proof: read)).Status);
        var response = await RequestAsync(form, path, body, childId: lines.Id, parentId: parent, proof: proof);
        Assert.Equal(200, response.Status);
        var saved = JsonNode.Parse((await _db.Records.SingleAsync(r => r.TableId == lines.Id, TestContext.Current.CancellationToken)).JsonData)!;
        Assert.Equal(parent, (string?)saved["OrderId"]);
        Assert.Equal("BLUE", (string?)saved["Sku"]);
        Assert.Equal(12, (int?)saved["Price"]);

        form.PublishedRevision = Ids.NewShortId(12);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        Assert.Equal(404, (await RequestAsync(form, path, childId: lines.Id, parentId: other.Id, proof: read)).Status);
    }

    [Fact]
    public async Task ChildRowKeepsItsOwnIdField()
    {
        var (header, lines) = SeedHeaderAndLines();
        lines.Fields.Add(new FieldDefinition { Id = Ids.NewShortId(12), Name = "id", DataType = "text" });
        var form = Form(header.Id, $$"""{"rows":[{"t":"child_table","table":"{{lines.Id}}","refField":"OrderId","columns":["id"]}]}""");
        form.Actions = "lookup";
        form.ConfigJson = """{"matchFields":["Reference"],"resultFields":["Reference"]}""";
        var parent = new Record { Id = Ids.NewShortId(12), TableId = header.Id, JsonData = """{"Reference":"Test"}""" };
        var line = new Record { Id = Ids.NewShortId(12), TableId = lines.Id, JsonData = $$"""{"OrderId":"{{parent.Id}}","id":"42"}""" };
        _db.Records.AddRange(parent, line);
        _db.FormConfigs.Add(form);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await RecordIndexes.SyncAsync(_db, lines);

        var lookup = await RequestAsync(form, "form", q: "Test");
        var children = await RequestAsync(form, "child/{childTable}", childId: lines.Id, parentId: parent.Id, proof: (string)lookup.Body!["childToken"]!);

        var row = Assert.Single(children.Body!["rows"]!.AsArray())!;
        Assert.Equal("42", (string?)row["id"]);
        Assert.Equal(line.Id, (string?)row["_id"]);
    }

    [Fact]
    public async Task SubmitCannotSetProtectedFields()
    {
        var table = Seed("Cases",
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Subject", DataType = "text" },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Status", DataType = "text", IsHidden = true, DefaultValue = "pending" },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Owner", DataType = "text", IsReadOnly = true },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Ref", DataType = "systemid" });
        var obj = new System.Text.Json.Nodes.JsonObject
        {
            ["Subject"] = "Broken",
            ["Status"] = "approved",
            ["Owner"] = "mallory",
            ["Ref"] = "chosen"
        };

        FormPlan.KeepInputs(obj, table.Fields.Where(FormPlan.Editable).ToList());
        var outcome = await RecordEngine.PrepareAsync(_db, table, table.Fields.ToList(), obj);

        Assert.False(outcome.HasErrors);
        Assert.Equal("Broken", (string?)obj["Subject"]);
        Assert.Equal("pending", (string?)obj["Status"]);
        Assert.False(obj.ContainsKey("Owner"));
        Assert.NotEqual("chosen", (string?)obj["Ref"]);
    }

    [Fact]
    public void ChildRowsRequireSubmitAction()
    {
        var (header, _) = SeedHeaderAndLines();
        var lookup = Form(header.Id, "[]");
        lookup.Actions = FormActions.Lookup;
        var list = Form(header.Id, "[]");
        list.Kind = FormKinds.List;

        Assert.False(FormMethods.For(lookup).Submit);
        Assert.False(FormMethods.For(list).Submit);
        Assert.True(FormMethods.For(Form(header.Id, "[]")).Submit);
    }

    [Fact]
    public async Task ChildTableRejectsProxy()
    {
        var header = Seed("Orders", new FieldDefinition { Id = Ids.NewShortId(12), Name = "Reference", DataType = "text" });
        var proxyLines = new TableDefinition { Id = Ids.NewShortId(12), Name = "RemoteLines", IsProxy = true, ProxyUrl = "https://example.com/lines" };
        _db.Tables.Add(proxyLines);
        _db.SaveChanges();
        var form = Form(header.Id, $$"""{"rows":[{"t":"child_table","table":"{{proxyLines.Id}}","refField":"OrderId"}]}""");

        var (child, _, block) = await FormEndpoints.ChildTableBlockAsync(_db, header, FormPlan.Read(form.LayoutJson)!.ChildFor(proxyLines.Id), TestContext.Current.CancellationToken);

        Assert.Null(child);
        Assert.Null(block);
    }

    private TableDefinition SeedCustomer()
    {
        var customers = Seed("Customers",
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Name", DataType = "text", Position = 0 },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Code", DataType = "text", IsIdentifier = true, Position = 1 },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Note", DataType = "text", IsHidden = true, Position = 2 },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Pin", DataType = "password", Position = 3 });
        _db.Records.Add(new Record
        {
            Id = Ids.NewShortId(12),
            TableId = customers.Id,
            CreatedAt = DateTime.UtcNow,
            JsonData = """{"Note":"internal-only","Pin":"hunter2","Name":"Acme","Code":"AC-1"}"""
        });
        _db.SaveChanges();
        return customers;
    }

    [Theory]
    [InlineData("internal-only")]
    [InlineData("hunter2")]
    [InlineData("\"")]
    public async Task ReferenceSearchSkipsHiddenFields(string q)
    {
        var customers = SeedCustomer();

        Assert.Empty(await FormEndpoints.ReferenceRowsAsync(_db, customers.Id, q, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReferenceSearchAndSubmittedIdsRespectTargetReadRules()
    {
        var customers = SeedCustomer();
        customers.ReadRule = "_USER_.id IS NOT NULL";
        var orders = Seed("Orders", new FieldDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Customer",
            DataType = "reference",
            OptionsJson = $$"""{"tableId":"{{customers.Id}}"}"""
        });
        var form = Form(orders.Id, """{"rows":[{"t":"row","cols":[{"items":["Customer"]}]}]}""");
        _db.FormConfigs.Add(form);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var existing = await _db.Records.SingleAsync(TestContext.Current.CancellationToken);

        var results = await RequestAsync(form, "reference/{fieldName}", fieldName: "Customer", q: "AC-1");
        Assert.Empty(results.Body!["rows"]!.AsArray());
        using var body = new StringContent($$"""{"Customer":"{{existing.Id}}"}""", System.Text.Encoding.UTF8, "application/json");
        Assert.Equal(400, (await RequestAsync(form, "form", body)).Status);
        Assert.False(await _db.Records.AnyAsync(r => r.TableId == orders.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReferenceRowUsesIdentifier()
    {
        var customers = SeedCustomer();

        var row = Assert.Single(await FormEndpoints.ReferenceRowsAsync(_db, customers.Id, "AC-1", TestContext.Current.CancellationToken));

        Assert.Equal("AC-1", row.Label);
    }
}
