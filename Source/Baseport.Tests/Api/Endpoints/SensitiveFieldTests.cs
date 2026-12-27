using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Baseport.Tests;

[Collection(nameof(UserAuthTests))]
public sealed class SensitiveFieldTests(McpHost host) : IClassFixture<McpHost>, IAsyncLifetime
{
    private const string Street = "Lindenlaan 47";
    private const string TrustedToken = "sensitive-trusted-token";

    private static readonly HttpClient Http = new();
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly string _people = "people" + Ids.NewShortId(12).ToLowerInvariant().Replace('_', 'x').Replace('-', 'x');
    private string _visits = "";
    private string _person = "";
    private string _visit = "";
    private string _tableId = "";

    public async ValueTask InitializeAsync()
    {
        _visits = "visits" + _people;
        await using var db = TestDb.Open(host.Database);
        var people = Table(_people,
            new() { Name = "Name", IsRequired = true },
            new() { Name = "Address", IsSensitive = true },
            new() { Name = "Note" });
        var visits = Table(_visits,
            new FieldDefinition { Name = "Person", DataType = "reference", OptionsJson = $$"""{"tableId":"{{people.Id}}"}""" });
        db.Tables.AddRange(people, visits);
        var person = Row(people, new() { ["Name"] = "Ann", ["Address"] = Street, ["Note"] = "first" });
        var visit = Row(visits, new() { ["Person"] = person.Id });
        db.Records.AddRange(person, visit);
        if (!await db.UserAccounts.AnyAsync(a => a.Id == "trusted", _ct))
            db.UserAccounts.Add(new UserAccount
            {
                Id = "trusted",
                Username = "trusted",
                Role = AccountRoles.Consumer,
                ApiEnabled = true,
                CanReadSensitive = true,
                ApiTokenHash = ApiAuth.HashToken(TrustedToken),
                ApiTokenExpiresAt = DateTime.UtcNow.AddDays(1)
            });
        await db.SaveChangesAsync(_ct);
        foreach (var table in new[] { people, visits }) await RecordIndexes.SyncAsync(db, table);
        (_tableId, _person, _visit) = (people.Id, person.Id, visit.Id);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static TableDefinition Table(string apiName, params FieldDefinition[] fields)
    {
        foreach (var (field, i) in fields.Select((f, i) => (f, i))) (field.Id, field.Position) = (Ids.NewShortId(12), i);
        return new() { Id = Ids.NewShortId(12), Name = "Internal " + apiName, ApiName = apiName, ApiEnabled = true, Fields = [.. fields] };
    }

    private static Record Row(TableDefinition table, JsonObject data) =>
        new() { Id = Ids.NewShortId(12), TableId = table.Id, JsonData = data.ToJsonString(), CreatedAt = DateTime.UtcNow };

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(string method, string path, JsonNode? body = null, string token = McpHost.Token)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), host.Url + path);
        request.Headers.Add("Authorization", "Bearer " + token);
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await Http.SendAsync(request, _ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(_ct));
    }

    private async Task<string> CallToolAsync(string tool, object arguments, string token = McpHost.Token)
    {
        await using var client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(host.Url + McpEndpoints.Route),
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }
        }), cancellationToken: _ct);
        var values = JsonSerializer.SerializeToNode(arguments)!.AsObject().ToDictionary(p => p.Key, p => (object?)p.Value);
        var result = await client.CallToolAsync(tool, values, cancellationToken: _ct);
        return ((TextContentBlock)result.Content.Single()).Text;
    }

    private async Task<string> StoredAddressAsync()
    {
        await using var db = TestDb.Open(host.Database);
        var json = (await db.Records.AsNoTracking().SingleAsync(r => r.Id == _person, _ct)).JsonData;
        return JsonNode.Parse(json)!["Address"]?.ToString() ?? "";
    }

    [Theory]
    [InlineData("/api/v1/{people}/records")]
    [InlineData("/api/v1/{people}/records/{person}")]
    [InlineData("/api/v1/{visits}/records?expand=Person")]
    [InlineData("/api/v1/{visits}/records/{visit}?expand=Person")]
    public async Task RestReadOmitsSensitiveField(string path)
    {
        path = path.Replace("{people}", _people).Replace("{visits}", _visits).Replace("{person}", _person).Replace("{visit}", _visit);

        var (status, plain) = await SendAsync("GET", path);
        var (_, trusted) = await SendAsync("GET", path, token: TrustedToken);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Ann", plain);
        Assert.DoesNotContain(Street, plain);
        Assert.Contains(Street, trusted);
    }

    [Fact]
    public async Task McpReadOmitsSensitiveField()
    {
        var list = await CallToolAsync("list_records", new { table = _people });
        var one = await CallToolAsync("get_record", new { table = _people, id = _person });
        var expanded = await CallToolAsync("list_records", new { table = _visits, expand = "Person" });

        Assert.All(new[] { list, one, expanded }, text =>
        {
            Assert.Contains("Ann", text);
            Assert.DoesNotContain(Street, text);
        });
        Assert.Contains(Street, await CallToolAsync("get_record", new { table = _people, id = _person }, TrustedToken));
    }

    [Fact]
    public async Task DescribeTableListsSensitiveFieldAsRestricted()
    {
        var described = JsonNode.Parse(await CallToolAsync("describe_table", new { table = _people }))!;

        Assert.Equal(["Address"], described["restricted"]!.AsArray().Select(n => (string)n!));
    }

    [Theory]
    [InlineData("?filter=Address:Lindenlaan%2047")]
    [InlineData("?sort=Address")]
    public async Task SensitiveFieldIsNotFilteredOrSorted(string query)
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync("GET", $"/api/v1/{_people}/records{query}")).Status);
    }

    [Fact]
    public async Task SearchDoesNotMatchSensitiveField()
    {
        var (_, body) = await SendAsync("GET", $"/api/v1/{_people}/records?q=Lindenlaan");

        Assert.Empty(JsonNode.Parse(body)!["rows"]!.AsArray());
    }

    [Fact]
    public async Task PatchSetsSensitiveFieldWithoutReturningIt()
    {
        var (status, body) = await SendAsync("PATCH", $"/api/v1/{_people}/records/{_person}", new JsonObject { ["Address"] = "Kerkstraat 9" });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.DoesNotContain("Kerkstraat", body);
        Assert.Equal("Kerkstraat 9", await StoredAddressAsync());
    }

    [Fact]
    public async Task CreateDoesNotReturnSensitiveField()
    {
        var (status, body) = await SendAsync("POST", $"/api/v1/{_people}/records", new JsonObject { ["Name"] = "Bob", ["Address"] = "Kerkstraat 9" });

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.DoesNotContain("Kerkstraat", body);
    }

    [Fact]
    public async Task PutIsRefusedWhenTheAccountCannotReadTheField()
    {
        var replacement = new JsonObject { ["Name"] = "Ann" };

        var (status, body) = await SendAsync("PUT", $"/api/v1/{_people}/records/{_person}", replacement);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Contains("PATCH", body);
        Assert.Equal(Street, await StoredAddressAsync());
        Assert.Equal(HttpStatusCode.OK, (await SendAsync("PUT", $"/api/v1/{_people}/records/{_person}", replacement.DeepClone(), TrustedToken)).Status);
    }

    [Fact]
    public async Task TransactionDoesNotReturnSensitiveField()
    {
        var (status, body) = await SendAsync("POST", "/api/transaction/v1/execute", new JsonObject
        {
            ["operations"] = new JsonArray(new JsonObject
            {
                ["op"] = "update",
                ["apiName"] = _people,
                ["recordId"] = _person,
                ["value"] = new JsonObject { ["Note"] = "second" }
            })
        });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.DoesNotContain(Street, body);
        Assert.Equal(Street, await StoredAddressAsync());
    }

    [Theory]
    [InlineData(McpHost.Token, false)]
    [InlineData(TrustedToken, true)]
    public async Task StreamFollowsTheAccountPermission(string token, bool shown)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{host.Url}/api/v1/{_people}/subscribe/{_person}");
        request.Headers.Add("Authorization", "Bearer " + token);
        request.Headers.Add("Accept", "text/event-stream");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(limit.Token));

        await SendAsync("PATCH", $"/api/v1/{_people}/records/{_person}", new JsonObject { ["Note"] = "changed" });
        var line = "";
        while (!line.Contains("changed")) line = await reader.ReadLineAsync(limit.Token) ?? throw new EndOfStreamException();

        Assert.Equal(shown, line.Contains(Street));
    }

    [Fact]
    public async Task EmptyReadRuleDoesNotOpenSensitiveField()
    {
        await using (var db = TestDb.Open(host.Database))
            await db.Fields.Where(f => f.TableId == _tableId && f.Name == "Address").ExecuteUpdateAsync(f => f.SetProperty(x => x.ReadRule, "1 = 1 OR 1 = 1"), _ct);

        Assert.DoesNotContain(Street, (await SendAsync("GET", $"/api/v1/{_people}/records/{_person}")).Body);
        Assert.Contains(Street, (await SendAsync("GET", $"/api/v1/{_people}/records/{_person}", token: TrustedToken)).Body);
    }

    private string Fields => $"/api/_admin/tables/{_tableId}/fields";

    private async Task<string> FieldIdAsync(string name)
    {
        await using var db = TestDb.Open(host.Database);
        return await db.Fields.Where(f => f.TableId == _tableId && f.Name == name).Select(f => f.Id).SingleAsync(_ct);
    }

    private static JsonObject Derived(string type, bool sensitive) => new()
    {
        ["name"] = "Copy",
        ["dataType"] = type,
        ["expression"] = type == "slug" ? "" : "Address",
        ["optionsJson"] = type == "slug" ? """{"sourceField":"Address"}""" : "",
        ["isSensitive"] = sensitive
    };

    [Theory]
    [InlineData("calculated")]
    [InlineData("derived")]
    [InlineData("slug")]
    public async Task FieldUsingSensitiveFieldMustBeSensitive(string type)
    {
        var (refused, body) = await SendAsync("POST", Fields, Derived(type, sensitive: false));
        var (created, _) = await SendAsync("POST", Fields, Derived(type, sensitive: true));

        Assert.Equal(HttpStatusCode.BadRequest, refused);
        Assert.Contains("sensitive field 'Address'", JsonNode.Parse(body)!["errors"]![0]!.ToString());
        Assert.Equal(HttpStatusCode.OK, created);
    }

    [Fact]
    public async Task FieldUsedByCalculatedFieldIsMarkedAfterIt()
    {
        await SendAsync("PATCH", $"{Fields}/{await FieldIdAsync("Address")}", new JsonObject { ["isSensitive"] = false });
        await SendAsync("POST", Fields, Derived("calculated", sensitive: false));
        var mark = new JsonObject { ["isSensitive"] = true };

        var (early, _) = await SendAsync("PATCH", $"{Fields}/{await FieldIdAsync("Address")}", mark);
        await SendAsync("PATCH", $"{Fields}/{await FieldIdAsync("Copy")}", mark.DeepClone());
        var (late, _) = await SendAsync("PATCH", $"{Fields}/{await FieldIdAsync("Address")}", mark.DeepClone());

        Assert.Equal(HttpStatusCode.BadRequest, early);
        Assert.Equal(HttpStatusCode.OK, late);
    }

    [Fact]
    public async Task NestedMemberCannotBeSensitive()
    {
        var (status, body) = await SendAsync("POST", Fields, new JsonObject
        {
            ["name"] = "Home",
            ["dataType"] = "json",
            ["optionsJson"] = """{"fields":[{"name":"Street","dataType":"text","isSensitive":true}]}"""
        });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("Mark the whole field", body);
    }

    [Fact]
    public async Task RefusedTransitionDoesNotNameTheStoredValue()
    {
        await SendAsync("POST", Fields, new JsonObject
        {
            ["name"] = "Health",
            ["dataType"] = "select",
            ["optionsJson"] = """["Pregnant","Fit"]""",
            ["transitions"] = """{"Fit":["Pregnant"]}""",
            ["isSensitive"] = true
        });
        await SendAsync("PATCH", $"/api/v1/{_people}/records/{_person}", new JsonObject { ["Health"] = "Pregnant" });

        var (status, body) = await SendAsync("PATCH", $"/api/v1/{_people}/records/{_person}", new JsonObject { ["Health"] = "Fit" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.DoesNotContain("Pregnant", body);
    }

    [Fact]
    public async Task OpenStreamStopsShowingFieldAfterPermissionIsRemoved()
    {
        var token = "revoked-" + _people;
        await using (var db = TestDb.Open(host.Database))
        {
            db.UserAccounts.Add(new UserAccount
            {
                Id = _people,
                Username = _people,
                Role = AccountRoles.Consumer,
                ApiEnabled = true,
                ApiTokenHash = ApiAuth.HashToken(token),
                ApiTokenExpiresAt = DateTime.UtcNow.AddDays(1)
            });
            await db.SaveChangesAsync(_ct);
        }
        var account = $"/api/_admin/accounts/{_people}";
        Assert.True((bool)JsonNode.Parse((await SendAsync("PATCH", account, new JsonObject { ["canReadSensitive"] = true })).Body)!["canReadSensitive"]!);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{host.Url}/api/v1/{_people}/subscribe");
        request.Headers.Add("Authorization", "Bearer " + token);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(limit.Token));

        Assert.Contains(Street, await NextAsync("before"));
        await SendAsync("PATCH", account, new JsonObject { ["canReadSensitive"] = false });
        Assert.DoesNotContain(Street, await NextAsync("after"));

        async Task<string> NextAsync(string note)
        {
            await SendAsync("PATCH", $"/api/v1/{_people}/records/{_person}", new JsonObject { ["Note"] = note });
            var line = "";
            while (!line.Contains(note)) line = await reader.ReadLineAsync(limit.Token) ?? throw new EndOfStreamException();
            return line;
        }
    }

    private string Records => $"/api/_admin/tables/{_tableId}/records";

    [Fact]
    public async Task ConsoleReadsAreMasked()
    {
        var bodies = new[]
        {
            (await SendAsync("GET", Records)).Body,
            (await SendAsync("GET", $"{Records}/{_person}")).Body,
            (await SendAsync("GET", $"/api/_admin/fragments/records/{_tableId}")).Body,
            (await SendAsync("PATCH", $"{Records}/{_person}", new JsonObject { ["Note"] = "second" })).Body,
            (await SendAsync("POST", Records, new JsonObject { ["Name"] = "Bob", ["Address"] = Street })).Body
        };

        Assert.All(bodies, body => Assert.DoesNotContain(Street, body));
        Assert.True((bool)JsonNode.Parse(bodies[1])!["data"]!["Address"]!["masked"]!);
        Assert.Contains("••••••", bodies[2]);
        Assert.Equal(Street, await StoredAddressAsync());
    }

    [Fact]
    public async Task ConsoleShowsThatSensitiveFieldIsEmpty()
    {
        await SendAsync("PATCH", $"{Records}/{_person}", new JsonObject { ["Address"] = null });

        Assert.Null(JsonNode.Parse((await SendAsync("GET", $"{Records}/{_person}")).Body)!["data"]!["Address"]);
    }

    [Fact]
    public async Task DeleteLabelIsMasked()
    {
        await using (var db = TestDb.Open(host.Database))
            await db.Fields.Where(f => f.TableId == _tableId && f.Name == "Address").ExecuteUpdateAsync(f => f.SetProperty(x => x.IsIdentifier, true), _ct);

        Assert.DoesNotContain(Street, (await SendAsync("GET", $"/api/_admin/fragments/records/{_tableId}")).Body);
    }

    [Theory]
    [InlineData("q=Lindenlaan")]
    [InlineData("q=/Linden.*/")]
    public async Task ConsoleSearchSkipsSensitiveField(string query)
    {
        Assert.Equal(0, (int)JsonNode.Parse((await SendAsync("GET", $"{Records}?{query}")).Body)!["total"]!);
    }

    [Fact]
    public async Task ConsoleDoesNotSortOnSensitiveField()
    {
        await SendAsync("POST", Records, new JsonObject { ["Name"] = "Bob", ["Address"] = "Aalst" });

        var ascending = (await SendAsync("GET", $"{Records}?sort=Address&order=asc")).Body;
        var descending = (await SendAsync("GET", $"{Records}?sort=Address&order=desc")).Body;
        var first = JsonNode.Parse(ascending)!["rows"]![0]!["data"]!["Name"]!.ToString();
        var last = JsonNode.Parse(descending)!["rows"]![0]!["data"]!["Name"]!.ToString();

        Assert.Equal(("Ann", "Bob"), (first, last));
    }

    [Fact]
    public async Task RevealReturnsOneField()
    {
        var (status, body) = await SendAsync("POST", $"{Records}/{_person}/reveal", new JsonObject { ["field"] = "Address" });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal($$"""{"value":"{{Street}}"}""", body);
    }

    [Theory]
    [InlineData("Name")]
    [InlineData("Missing")]
    [InlineData("Pin")]
    public async Task RevealRefusesOtherFields(string field)
    {
        await SendAsync("POST", Fields, new JsonObject { ["name"] = "Pin", ["dataType"] = "password", ["isSensitive"] = true });

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync("POST", $"{Records}/{_person}/reveal", new JsonObject { ["field"] = field })).Status);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("json")]
    public async Task MaskedMarkerIsRefusedAsInput(string type)
    {
        await SendAsync("POST", Fields, new JsonObject { ["name"] = "Extra", ["dataType"] = type, ["isSensitive"] = true });
        var marker = new JsonObject { ["Extra"] = new JsonObject { ["masked"] = true } };

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync("PATCH", $"{Records}/{_person}", marker)).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync("PATCH", $"/api/v1/{_people}/records/{_person}", marker.DeepClone())).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DuplicateErrorDoesNotNameSensitiveValues(bool sent)
    {
        await SendAsync("POST", Records, new JsonObject { ["Name"] = "Bob", ["Address"] = Street });
        var id = await FieldIdAsync("Address");

        var (status, saved) = await SendAsync("PATCH", $"{Fields}/{id}", new JsonObject { ["isUnique"] = true });
        var (_, validated) = await SendAsync("POST", "/api/_admin/validate-field", new JsonObject
        {
            ["tableId"] = _tableId,
            ["fieldId"] = id,
            ["name"] = "Address",
            ["dataType"] = "text",
            ["isUnique"] = true,
            ["isSensitive"] = sent
        });

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Contains("duplicates", saved);
        Assert.Contains("duplicates", validated);
        Assert.DoesNotContain(Street, saved + validated);
    }
}
