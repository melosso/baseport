using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

[Collection(nameof(UserAuthTests))]
public sealed class FormDistributionTests : FormTestHost
{
    private async Task<Response> RestrictAsync(string id, string distribution = "apps")
    {
        var draft = await GetDraftAsync(id);
        var document = draft.Document;
        document["distribution"] = distribution;
        return await SaveDraftAsync(id, document, draft.Tag);
    }

    private async Task<(string Id, string Token)> PublishAppsOnlyAsync()
    {
        string token;
        await using (var db = TestDb.Open(Connection)) token = await SignInAsync(db);
        var id = await CreatePublishedFormAsync();
        var saved = await RestrictAsync(id);
        AssertStatus(200, await PublishAsync(id, saved.Tag));
        return (id, token);
    }

    [Theory]
    [InlineData("GET", SchemaRoute)]
    [InlineData("GET", HostedRoute)]
    [InlineData("POST", SubmitRoute)]
    [InlineData("POST", SubmissionsRoute)]
    [InlineData("GET", FormRoute + "/preview-token")]
    public async Task AppsOnlyFormRefusesStandaloneRoute(string method, string route)
    {
        var (id, token) = await PublishAppsOnlyAsync();

        AssertStatus(404, await SendAsync(method, route, id, token: token, body: method == "GET" ? null : new JsonObject()));
    }

    [Fact]
    public async Task RestrictionAppliesWhenPublished()
    {
        string token;
        await using (var db = TestDb.Open(Connection)) token = await SignInAsync(db);
        var id = await CreatePublishedFormAsync();

        var saved = await RestrictAsync(id);
        Assert.Contains("availability", saved.Body!["comparison"]!["changes"]!.AsArray().Select(c => (string)c!));
        AssertStatus(200, await GetSchemaAsync(id, token));
        AssertStatus(200, await PublishAsync(id, saved.Tag));

        AssertStatus(404, await GetSchemaAsync(id, token));
        await using var after = TestDb.Open(Connection);
        var form = await after.FormConfigs.SingleAsync(f => f.Id == id, Ct);
        Assert.False(form.IsPublished);
        Assert.True(form.IsReleased);
    }

    [Fact]
    public async Task LegacyUpdateKeepsRestriction()
    {
        var (id, token) = await PublishAppsOnlyAsync();
        var current = await SendAsync("GET", FormRoute, id);

        AssertStatus(200, await SendAsync("PATCH", FormRoute, id, new JsonObject { ["title"] = "Renamed", ["isPublished"] = true }, tag: current.Tag));

        AssertStatus(404, await GetSchemaAsync(id, token));
        await using var db = TestDb.Open(Connection);
        Assert.False((await db.FormConfigs.SingleAsync(f => f.Id == id, Ct)).IsPublished);
    }

    [Fact]
    public async Task DraftWithoutDistributionKeepsRestriction()
    {
        var (id, token) = await PublishAppsOnlyAsync();
        var draft = await GetDraftAsync(id);
        var document = draft.Document;
        document.AsObject().Remove("distribution");

        var saved = await SaveDraftAsync(id, document, draft.Tag);
        Assert.Equal("apps", (string?)saved.Document["distribution"]);
        AssertStatus(200, await PublishAsync(id, saved.Tag));

        AssertStatus(404, await GetSchemaAsync(id, token));
    }

    [Fact]
    public async Task RestoreKeepsRestriction()
    {
        var (id, _) = await PublishAppsOnlyAsync();
        string first;
        await using (var db = TestDb.Open(Connection))
            first = await db.FormReleases.Where(r => r.FormId == id).OrderBy(r => r.Version).Select(r => r.Id).FirstAsync(Ct);

        var restored = await SendAsync("POST", RestoreRoute, id, release: first, tag: (await GetDraftAsync(id)).Tag);

        AssertStatus(200, restored);
        Assert.Equal("apps", (string?)restored.Document["distribution"]);
    }

    [Fact]
    public async Task PublishingStandaloneReopensLink()
    {
        var (id, token) = await PublishAppsOnlyAsync();

        var saved = await RestrictAsync(id, "standalone");
        AssertStatus(404, await GetSchemaAsync(id, token));
        AssertStatus(200, await PublishAsync(id, saved.Tag));

        AssertStatus(200, await GetSchemaAsync(id, token));
    }

    [Fact]
    public async Task AppsOnlyFormRequiresSignIn()
    {
        var id = await CreatePublishedFormAsync(audience: "public");

        var saved = await RestrictAsync(id);

        Assert.Contains(saved.Diagnostics, d => (string?)d!["code"] == "distribution.audience");
        AssertStatus(422, await PublishAsync(id, saved.Tag));
    }

    [Fact]
    public async Task UnknownDistributionFailsClosed()
    {
        var (id, token) = await PublishAppsOnlyAsync();
        AssertStatus(400, await RestrictAsync(id, "everywhere"));
        await using (var db = TestDb.Open(Connection))
            await db.FormConfigs.Where(f => f.Id == id).ExecuteUpdateAsync(f => f.SetProperty(x => x.IsPublished, true).SetProperty(x => x.Distribution, "later"), Ct);

        AssertStatus(404, await GetSchemaAsync(id, token));
    }
}
