using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

public sealed class FormLimitTests : FormTestHost
{
    private async Task<(string Id, string Revision)> CreateLimitedFormAsync(int limit)
    {
        var created = await CreateDraftAsync();
        var document = created.Document;
        document["config"] = new JsonObject { ["audience"] = "public", ["hourlyLimit"] = limit };
        var saved = await SaveDraftAsync(created.Id, document, created.Tag);
        AssertStatus(200, saved);
        AssertStatus(200, await PublishAsync(created.Id, saved.Tag));
        return (created.Id, (string)(await GetSchemaAsync(created.Id)).Body!["form"]!["publishedRevision"]!);
    }

    private Task<Response> CompleteAsync(string id, string revision, string? retry = null) =>
        SendAsync("POST", SubmissionsRoute, id, SubmissionBody(revision, new JsonObject { ["Subject"] = "Hello" }), retry: retry);

    [Fact]
    public async Task BothSubmitRoutesShareTheHourlyLimit()
    {
        var (id, revision) = await CreateLimitedFormAsync(2);

        AssertStatus(200, await CompleteAsync(id, revision));
        AssertStatus(200, await SubmitAsync(id, new JsonObject { ["Subject"] = "Hello" }));

        AssertStatus(429, await CompleteAsync(id, revision));
        AssertStatus(429, await SubmitAsync(id, new JsonObject { ["Subject"] = "Hello" }));
        await using var db = TestDb.Open(Connection);
        Assert.Equal(2, await db.Records.CountAsync(Ct));
    }

    [Fact]
    public async Task RefusedAnswersDoNotUseTheLimit()
    {
        var (id, revision) = await CreateLimitedFormAsync(1);

        AssertStatus(409, await CompleteAsync(id, "older"));

        AssertStatus(200, await CompleteAsync(id, revision));
    }

    [Fact]
    public async Task LimitOpensAgainAfterAnHour()
    {
        var (id, revision) = await CreateLimitedFormAsync(1);
        AssertStatus(200, await CompleteAsync(id, revision));
        await using (var db = TestDb.Open(Connection))
            await db.SubmissionReceipts.ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedAt, DateTime.UtcNow.AddMinutes(-61)), Ct);

        AssertStatus(200, await CompleteAsync(id, revision));
    }

    [Fact]
    public async Task SchemaOmitsTheLimit()
    {
        var (id, _) = await CreateLimitedFormAsync(7);

        Assert.DoesNotContain("hourlyLimit", (await GetSchemaAsync(id)).Body!.ToJsonString());
    }

    [Fact]
    public async Task ProxyFormRejectsTheLimit()
    {
        var created = await CreateDraftAsync();
        await using (var db = TestDb.Open(Connection))
            await db.Tables.ExecuteUpdateAsync(s => s.SetProperty(t => t.IsProxy, true).SetProperty(t => t.ProxyUrl, "https://example.com/api"), Ct);
        var document = created.Document;
        document["config"] = new JsonObject { ["audience"] = "public", ["hourlyLimit"] = 5 };

        var saved = await SaveDraftAsync(created.Id, document, created.Tag);

        Assert.Contains("limit.proxy", saved.Diagnostics.ToJsonString());
    }
}
