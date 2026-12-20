using System.Net.Sockets;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

[Collection(nameof(UserAuthTests))]
public sealed class PrivateUploadTests : FormTestHost
{
    private const string BucketsRoute = "/api/_admin/buckets";
    private const string BucketRoute = BucketsRoute + "/{id}";
    private const string AdminAttachmentRoute = "/api/_admin/attachments/{attachmentId}";

    private readonly string _root = Directory.CreateTempSubdirectory("baseport-private-").FullName;

    public PrivateUploadTests() => FileStore.Initialize($"Data Source={Path.Combine(_root, "baseport.db")}");

    public override void Dispose()
    {
        FileScanner.Address = "";
        FileStore.Initialize("Data Source=baseport.db");
        Directory.Delete(_root, recursive: true);
        base.Dispose();
    }

    private string[] Objects() => Directory.GetFiles(FileStore.PrivateDirectory, "*", SearchOption.AllDirectories);

    private Task<Response> BucketAsync(string name, string? visibility = "private", string types = "", int megabytes = 1) =>
        SendAsync("POST", BucketsRoute, body: new JsonObject
        {
            ["name"] = name,
            ["visibility"] = visibility,
            ["contentTypes"] = types,
            ["maxMegabytes"] = megabytes
        });

    private sealed record Setup(string Form, string Revision, string Bucket, string Owner);

    // Two file fields on one form: Contract in a private bucket, Photo in the database.
    private async Task<Setup> CreateFormAsync(AppDbContext db, string types = "", string? showIf = null)
    {
        var owner = await SignInAsync(db);
        db.Fields.AddRange(
            new() { Id = Ids.NewShortId(12), TableId = ContactsId, Name = "Contract", DataType = "file", Position = 1 },
            new() { Id = Ids.NewShortId(12), TableId = ContactsId, Name = "Photo", DataType = "file", Position = 2 });
        await db.SaveChangesAsync(Ct);
        var bucket = await BucketAsync("contracts", types: types);
        AssertStatus(200, bucket);

        var draft = await CreateDraftAsync();
        var document = draft.Document;
        document["actions"] = new JsonArray("submit", "view", "update");
        document["config"] = new JsonObject { ["ownerField"] = "Internal", ["audience"] = "authenticated" };
        document["layout"]!["fieldSettings"] = new JsonObject { ["Contract"] = new JsonObject { ["bucket"] = bucket.Id } };
        if (showIf != null)
            foreach (var row in document["layout"]!["rows"]!.AsArray().Where(r => r!["cols"]!.ToJsonString().Contains("Contract")))
                row!["showIf"] = showIf;
        var saved = await SaveDraftAsync(draft.Id, document, draft.Tag);
        AssertStatus(200, saved);
        var published = await PublishAsync(draft.Id, saved.Tag);
        AssertStatus(200, published);
        return new(draft.Id, published.Revision, bucket.Id, owner);
    }

    private static MultipartFormDataContent Form(JsonObject document, params (string Field, string Name, string Content)[] files)
    {
        var form = new MultipartFormDataContent { { new StringContent(document.ToJsonString()), "document" } };
        foreach (var (field, name, content) in files) form.Add(new ByteArrayContent(Encoding.Latin1.GetBytes(content)), field, name);
        return form;
    }

    private async Task<Response> UploadAsync(Setup setup, string? key = null, params (string Field, string Name, string Content)[] files)
    {
        using var form = Form(SubmissionBody(setup.Revision, new JsonObject { ["Subject"] = "Files" }), files);
        return await SendAsync("POST", SubmissionsRoute, setup.Form, token: setup.Owner, content: form, retry: key ?? Guid.NewGuid().ToString());
    }

    private Task<Response> DownloadAsync(Setup setup, string attachment, string? token) =>
        SendAsync("GET", AttachmentRoute, setup.Form, token: token, attachment: attachment);

    [Fact]
    public async Task SubmissionStoresEachFieldInItsReviewedDestination()
    {
        await using var db = TestDb.Open(Connection);
        var setup = await CreateFormAsync(db);

        var saved = await UploadAsync(setup, null, ("Contract", "deal.pdf", "%PDF-1.7 deal"), ("Photo", "me.png", "\u0089PNG\r\n\u001a\nphoto"));

        AssertStatus(200, saved);
        var files = await db.FormAttachments.AsNoTracking().ToListAsync(Ct);
        var contract = Assert.Single(files, f => f.BucketId == setup.Bucket);
        var photo = Assert.Single(files, f => f.BucketId == null);
        Assert.Empty(contract.Content);
        Assert.Null(photo.ObjectKey);
        Assert.Equal(FileStore.NameLength, contract.ObjectKey!.Length);
        Assert.Equal("%PDF-1.7 deal", await File.ReadAllTextAsync(Path.Combine(FileStore.PrivateDirectory, setup.Bucket, contract.ObjectKey), Ct));
        Assert.Equal(13, contract.Size);
        Assert.Equal("%PDF-1.7 deal", (string?)(await DownloadAsync(setup, contract.Id, setup.Owner)).Body);
        Assert.Equal("\u0089PNG\r\n\u001a\nphoto"u8.Length, photo.Size + 1);
        Assert.DoesNotContain(setup.Bucket, (await GetSchemaAsync(setup.Form, setup.Owner)).Body!.ToJsonString());
    }

    [Fact]
    public async Task PrivateFileIsUnreachableOutsideItsForm()
    {
        await using var db = TestDb.Open(Connection);
        var setup = await CreateFormAsync(db);
        AssertStatus(200, await UploadAsync(setup, null, ("Contract", "deal.pdf", "%PDF-1.7 deal")));
        var file = await db.FormAttachments.AsNoTracking().SingleAsync(Ct);
        var other = new UserAccount { Id = Ids.NewShortId(12), Username = "other", Role = AccountRoles.User, Scope = "north" };
        db.UserAccounts.Add(other);
        await db.SaveChangesAsync(Ct);
        var token = (await UserTokens.IssueAsync(db, other, DateTime.UtcNow)).AuthToken;

        AssertStatus(404, await DownloadAsync(setup, file.Id, null));
        AssertStatus(404, await DownloadAsync(setup, file.Id, token));
        // The static folder and the bucket API resolve names below uploads/public only.
        foreach (var name in new[] { $"private/{setup.Bucket}/{file.ObjectKey}", $"../private/{setup.Bucket}", $"{setup.Bucket}/{file.ObjectKey}", $"contracts/{file.ObjectKey}" })
            Assert.True(FileStore.Resolve(name) is not { } path || !File.Exists(path));
        Assert.DoesNotContain(FileStore.AllStoredNames(), n => n.Contains(file.ObjectKey!, StringComparison.Ordinal));
        await db.Buckets.ExecuteUpdateAsync(s => s.SetProperty(b => b.ApiEnabled, true), Ct);
        db.UserAccounts.Add(new UserAccount
        {
            Id = Ids.NewShortId(12),
            Username = "service",
            ApiTokenHash = ApiAuth.HashToken("service-token"),
            ApiEnabled = true,
            ApiTokenExpiresAt = DateTime.UtcNow.AddDays(1)
        });
        await db.SaveChangesAsync(Ct);
        foreach (var method in new[] { "GET", "DELETE" })
            AssertStatus(404, await SendAsync(method, "/api/v1/files/{bucket}/{name}", token: "service-token", bucket: "contracts", name: file.ObjectKey));
        Assert.Single(Objects());
    }

    [Theory]
    [InlineData("deal.pdf", "MZ not a pdf", 422)]
    [InlineData("page.svg", "<svg/>", 422)]
    [InlineData("files.zip", "PK\u0003\u0004", 422)]
    [InlineData("run.exe", "MZ", 400)]
    [InlineData("data.json", "{broken", 422)]
    [InlineData("bad\u0001name.txt", "text", 400)]
    [InlineData("..\\..\\notes.txt", "text", 200)]
    public async Task UploadIsCheckedAgainstItsDeclaredType(string name, string content, int status)
    {
        await using var db = TestDb.Open(Connection);
        var setup = await CreateFormAsync(db);

        AssertStatus(status, await UploadAsync(setup, null, ("Contract", name, content)));

        Assert.Equal(status == 200 ? 1 : 0, Objects().Length);
        if (status == 200) Assert.Equal("notes.txt", (await db.FormAttachments.SingleAsync(Ct)).Name);
    }

    [Theory]
    [InlineData(0, 200)]
    [InlineData(1, 422)]
    public async Task BucketSizeLimitIsExact(int over, int status)
    {
        await using var db = TestDb.Open(Connection);
        var setup = await CreateFormAsync(db);

        AssertStatus(status, await UploadAsync(setup, null, ("Contract", "big.txt", new string('x', 1024 * 1024 + over))));
    }

    [Fact]
    public async Task BucketAcceptsArchivesOnlyWhenNamed()
    {
        await using var db = TestDb.Open(Connection);
        var setup = await CreateFormAsync(db, "application/zip");

        AssertStatus(200, await UploadAsync(setup, null, ("Contract", "files.zip", "PK\u0003\u0004")));
        AssertStatus(422, await UploadAsync(setup, null, ("Contract", "deal.pdf", "%PDF-1.7")));
    }

    [Fact]
    public async Task RetryReturnsOneReceiptAndOneObject()
    {
        await using var db = TestDb.Open(Connection);
        var setup = await CreateFormAsync(db);
        var key = Guid.NewGuid().ToString();
        // Public forms send a session id; an account needs only the key.
        var first = await UploadAsync(setup, key, ("Contract", "a.txt", "one"));
        var second = await UploadAsync(setup, key, ("Contract", "a.txt", "one"));

        AssertStatus(200, second);
        Assert.Equal((string?)first.Body!["receiptId"], (string?)second.Body!["receiptId"]);
        AssertStatus(409, await UploadAsync(setup, key, ("Contract", "a.txt", "two")));
        Assert.Single(Objects());
    }

    [Fact]
    public async Task FailedCommitLeavesNoObject()
    {
        await using var db = TestDb.Open(Connection);
        var setup = await CreateFormAsync(db);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER reject_receipt BEFORE INSERT ON _form_receipts
            BEGIN SELECT RAISE(ABORT, 'receipt unavailable'); END;
            """, Ct);

        await Assert.ThrowsAsync<DbUpdateException>(() => UploadAsync(setup, null, ("Contract", "a.txt", "one")));

        Assert.Empty(Objects());
        Assert.Empty(db.FormAttachments);
        Assert.Empty(db.Records);
    }

    [Fact]
    public async Task ReplacementCommitsBeforeTheOldObjectIsReclaimed()
    {
        await using var db = TestDb.Open(Connection);
        var setup = await CreateFormAsync(db);
        var saved = await UploadAsync(setup, null, ("Contract", "a.txt", "one"));
        var old = Assert.Single(Objects());
        async Task<Response> Replace(string name)
        {
            var view = await SendAsync("GET", RecordRoute, setup.Form, token: setup.Owner, record: saved.RecordId);
            using var form = Form(SubmissionBody(setup.Revision, new JsonObject()), ("Contract", name, "two"));
            return await SendAsync("PATCH", RecordRoute, setup.Form, tag: view.Tag, token: setup.Owner, record: saved.RecordId,
                retry: Guid.NewGuid().ToString(), content: form);
        }

        AssertStatus(422, await Replace("b.pdf"));
        Assert.Equal(old, Assert.Single(Objects()));
        AssertStatus(200, await Replace("b.txt"));
        Assert.Equal(2, Objects().Length);

        Assert.Equal(0, await FileStore.ReclaimPrivateAsync(db, FileStore.Grace, Ct));
        Assert.Equal(1, await FileStore.ReclaimPrivateAsync(db, TimeSpan.Zero, Ct));
        Assert.False(File.Exists(old));
        Assert.Equal("two", (string?)(await DownloadAsync(setup, (await db.FormAttachments.SingleAsync(Ct)).Id, setup.Owner)).Body);

        await db.Records.ExecuteDeleteAsync(Ct);
        Assert.Equal(1, await FileStore.ReclaimPrivateAsync(db, TimeSpan.Zero, Ct));
        Assert.Empty(Objects());
    }

    [Fact]
    public async Task InactiveFileFieldIsDiscarded()
    {
        await using var db = TestDb.Open(Connection);
        var setup = await CreateFormAsync(db, showIf: "data.Subject === 'Other'");

        AssertStatus(200, await UploadAsync(setup, null, ("Contract", "a.txt", "one")));

        Assert.Empty(db.FormAttachments);
        Assert.Empty(Objects());
    }

    [Fact]
    public async Task WithdrawnFormRefusesUploadsAndDownloads()
    {
        await using var db = TestDb.Open(Connection);
        var setup = await CreateFormAsync(db);
        AssertStatus(200, await UploadAsync(setup, null, ("Contract", "a.txt", "one")));
        var id = (await db.FormAttachments.SingleAsync(Ct)).Id;
        AssertStatus(200, await UnpublishAsync(setup.Form, (await GetDraftAsync(setup.Form)).Tag));

        AssertStatus(404, await UploadAsync(setup, null, ("Contract", "a.txt", "two")));
        AssertStatus(404, await DownloadAsync(setup, id, setup.Owner));
        Assert.Equal("one", (string?)(await SendAsync("GET", AdminAttachmentRoute, attachment: id)).Body);
    }

    [Fact]
    public async Task LowDiskRefusesTheSubmission()
    {
        await using var db = TestDb.Open(Connection);
        var setup = await CreateFormAsync(db);
        var floor = FileStore.MinFreeBytes;
        FileStore.MinFreeBytes = long.MaxValue / 2;
        try { AssertStatus(507, await UploadAsync(setup, null, ("Contract", "a.txt", "one"))); }
        finally { FileStore.MinFreeBytes = floor; }
        Assert.Empty(db.Records);
        Assert.Empty(Objects());
    }

    [Fact]
    public async Task BackupBlocksReclaim()
    {
        await using var db = TestDb.Open(Connection);
        Directory.CreateDirectory(Path.Combine(FileStore.PrivateDirectory, "bucket000001"));
        await File.WriteAllTextAsync(Path.Combine(FileStore.PrivateDirectory, "bucket000001", "orphan"), "x", Ct);
        await FileStore.ReclaimGate.WaitAsync(Ct);
        try { Assert.Equal(0, await FileStore.ReclaimPrivateAsync(db, TimeSpan.Zero, Ct)); }
        finally { FileStore.ReclaimGate.Release(); }
        Assert.Equal(1, await FileStore.ReclaimPrivateAsync(db, TimeSpan.Zero, Ct));
    }

    [Fact]
    public async Task BucketInUseCannotBeDeletedOrMadePublic()
    {
        await using var db = TestDb.Open(Connection);
        var setup = await CreateFormAsync(db);

        Assert.Equal(400, (await BucketAsync("later", visibility: null)).Status);
        Assert.Equal(400, (await SendAsync("PATCH", BucketRoute, setup.Bucket, new JsonObject { ["visibility"] = "public" })).Status);
        Assert.Equal(400, (await SendAsync("PATCH", BucketRoute, setup.Bucket, new JsonObject { ["apiEnabled"] = true })).Status);
        Assert.Equal(409, (await SendAsync("DELETE", BucketRoute, setup.Bucket)).Status);
        AssertStatus(200, await UploadAsync(setup, null, ("Contract", "a.txt", "one")));
        AssertStatus(200, await SendAsync("PATCH", BucketRoute, setup.Bucket, new JsonObject { ["name"] = "renamed" }));
        Assert.Equal("one", (string?)(await DownloadAsync(setup, (await db.FormAttachments.SingleAsync(Ct)).Id, setup.Owner)).Body);

        var unused = await BucketAsync("unused");
        AssertStatus(200, await SendAsync("DELETE", BucketRoute, unused.Id));
    }

    [Fact]
    public async Task MissingBucketClosesTheForm()
    {
        await using var db = TestDb.Open(Connection);
        var setup = await CreateFormAsync(db);
        await db.Buckets.ExecuteDeleteAsync(Ct);

        AssertStatus(404, await UploadAsync(setup, null, ("Contract", "a.txt", "one")));
        Assert.Empty(Objects());
    }

    [Fact]
    public async Task PublicBucketIsRefusedInReview()
    {
        await using var db = TestDb.Open(Connection);
        db.Fields.Add(new() { Id = Ids.NewShortId(12), TableId = ContactsId, Name = "Contract", DataType = "file", Position = 1 });
        await db.SaveChangesAsync(Ct);
        var bucket = await BucketAsync("open", visibility: "public");
        var draft = await CreateDraftAsync();
        var document = draft.Document;
        document["layout"]!["fieldSettings"] = new JsonObject { ["Contract"] = new JsonObject { ["bucket"] = bucket.Id } };

        var saved = await SaveDraftAsync(draft.Id, document, draft.Tag);

        Assert.Contains("storage.unavailable", saved.Body!.ToJsonString());
        AssertStatus(422, await PublishAsync(draft.Id, saved.Tag.Length > 0 ? saved.Tag : draft.Tag));
    }

    [Fact]
    public async Task NewReleaseRefusesTheFlatUploadPath()
    {
        await using var db = TestDb.Open(Connection);
        db.Fields.Add(new() { Id = Ids.NewShortId(12), TableId = ContactsId, Name = "Contract", DataType = "file", Position = 1 });
        await db.SaveChangesAsync(Ct);
        var draft = await CreateDraftAsync();
        AssertStatus(200, await PublishAsync(draft.Id, draft.Tag));

        AssertStatus(409, await SubmitAsync(draft.Id, new JsonObject { ["Subject"] = "Flat" }));
    }

    [Theory]
    [InlineData("stream: OK\0", 200)]
    [InlineData("stream: Eicar-Test-Signature FOUND\0", 422)]
    [InlineData("INSTREAM size limit exceeded. ERROR\0", 503)]
    [InlineData("", 503)]
    public async Task ScannerVerdictDecidesTheUpload(string reply, int status)
    {
        await using var db = TestDb.Open(Connection);
        var setup = await CreateFormAsync(db);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        FileScanner.Address = listener.LocalEndpoint.ToString()!;
        var scanner = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(Ct);
            var stream = client.GetStream();
            var command = new byte[10];
            await stream.ReadExactlyAsync(command, Ct);
            Assert.Equal("zINSTREAM\0", Encoding.ASCII.GetString(command));
            var size = new byte[4];
            using var received = new MemoryStream();
            while (true)
            {
                await stream.ReadExactlyAsync(size, Ct);
                var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(size);
                if (length == 0) break;
                var chunk = new byte[length];
                await stream.ReadExactlyAsync(chunk, Ct);
                received.Write(chunk);
            }
            await stream.WriteAsync(Encoding.ASCII.GetBytes(reply), Ct);
            return Encoding.ASCII.GetString(received.ToArray());
        }, Ct);

        AssertStatus(status, await UploadAsync(setup, null, ("Contract", "a.txt", "one")));

        Assert.Equal("one", await scanner);
        Assert.Equal(status == 200 ? 1 : 0, Objects().Length);
    }

    [Fact]
    public async Task UnreachableScannerBlocksTheUpload()
    {
        await using var db = TestDb.Open(Connection);
        var setup = await CreateFormAsync(db);
        FileScanner.Address = "127.0.0.1:1";

        AssertStatus(503, await UploadAsync(setup, null, ("Contract", "a.txt", "one")));
        Assert.Empty(Objects());
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("localhost:3310", true)]
    [InlineData("/run/clamav/clamd.ctl", true)]
    [InlineData("localhost", false)]
    [InlineData("localhost:port", false)]
    public void ScannerAddressIsChecked(string address, bool valid) => Assert.Equal(valid, FileScanner.Problem(address) is null);

    [Fact]
    public async Task AdminDownloadsTheStoredObject()
    {
        await using var db = TestDb.Open(Connection);
        var setup = await CreateFormAsync(db);
        AssertStatus(200, await UploadAsync(setup, null, ("Contract", "a.txt", "one")));
        var id = (await db.FormAttachments.SingleAsync(Ct)).Id;

        Assert.Equal("one", (string?)(await SendAsync("GET", AdminAttachmentRoute, attachment: id)).Body);
        File.Delete(Assert.Single(Objects()));
        AssertStatus(404, await SendAsync("GET", AdminAttachmentRoute, attachment: id));
    }
}
