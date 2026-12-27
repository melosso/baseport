using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Baseport.Tests;

public class ProxyForwardTests
{
    private sealed class Stub(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        public string Query { get; private set; } = "";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Query = Uri.UnescapeDataString(request.RequestUri!.Query);
            return Task.FromResult(answer());
        }
    }

    private static Stub Json(string body) => new(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });

    private static TableDefinition Readable() => new()
    {
        Name = "Remote",
        IsProxy = true,
        ProxyReadUrl = "https://203.0.113.10/items",
        ProxyQueryJson = """["$filter","$top"]"""
    };

    private static readonly TableDefinition Table = new()
    {
        Id = Ids.NewShortId(12),
        Name = "Remote",
        IsProxy = true,
        ProxyMethod = "POST",
        ProxyUrl = "https://203.0.113.10/orders"
    };

    private static async Task<(int Status, string Body)> AnswerAsync(Func<HttpResponseMessage> answer)
    {
        ProxyTarget.Configure(new AppSettings());
        using var http = new HttpClient(new Stub(answer));
        var result = await FormEndpoints.ForwardAsync(new DefaultHttpContext(), http, Table, new JsonObject { ["vat"] = "NL1" });
        var value = Assert.IsAssignableFrom<IValueHttpResult>(result).Value;
        return (Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode ?? 0, JsonSerializer.Serialize(value));
    }

    private static async Task<string> ForwardAsync(Func<HttpResponseMessage> answer) => (await AnswerAsync(answer)).Body;

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, 502)]
    [InlineData(HttpStatusCode.Found, 502)]
    [InlineData(HttpStatusCode.InternalServerError, 502)]
    [InlineData(HttpStatusCode.UnprocessableEntity, 400)]
    public async Task ProxyFailureHasMatchingStatus(HttpStatusCode upstream, int expected)
    {
        var (status, body) = await AnswerAsync(() => new HttpResponseMessage(upstream)
        {
            Content = new StringContent("{\"message\":\"upstream detail\"}")
        });

        Assert.Equal(expected, status);
        Assert.Equal(expected == 400, body.Contains("upstream detail"));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "{\"value\":[{\"Name\":\"\\ud800\"}]}")]
    [InlineData(HttpStatusCode.Unauthorized, "{\"message\":\"upstream detail\"}")]
    public async Task ProxyReadFailureHidesReason(HttpStatusCode upstream, string body)
    {
        ProxyTarget.AllowPrivateHere.Value = true;
        using var http = new HttpClient(new Stub(() => new HttpResponseMessage(upstream) { Content = new StringContent(body) }));
        var table = new TableDefinition { Name = "Remote", IsProxy = true, ProxyReadUrl = "https://internal.example/items" };

        var (_, error) = await ProxyQuery.LookupAsync(http, table, [new() { Name = "Name", DataType = "text" }], "a", TestContext.Current.CancellationToken);

        Assert.Equal(502, error?.Problem.Status);
        Assert.Equal("The remote service could not be reached.", error?.Detail);
    }

    [Fact]
    public async Task ProxyTimeoutWarnsAboutUnknownOutcome()
    {
        var (status, body) = await AnswerAsync(() => throw new TaskCanceledException());

        Assert.Equal(504, status);
        Assert.Contains("before retrying", body);
    }

    [Fact]
    public async Task ProxySubmitHidesUpstreamBody()
    {
        var body = await ForwardAsync(() => new HttpResponseMessage(HttpStatusCode.Created)
        {
            Content = new StringContent("""{"id":"internal-42","owner":"ops@corp.local"}""")
        });

        Assert.DoesNotContain("internal-42", body);
        Assert.DoesNotContain("ops@corp.local", body);
        Assert.Contains("201", body);
    }

    [Fact]
    public async Task ProxyErrorHidesException()
    {
        var body = await ForwardAsync(() => throw new HttpRequestException("Connection refused (erp.internal.corp:8443)"));

        Assert.DoesNotContain("erp.internal.corp", body);
        Assert.Contains("could not be reached", body);
    }

    [Fact]
    public async Task ProxyRejectionKeepsMessage()
    {
        var body = await ForwardAsync(() => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"message":"VAT number is invalid"}""")
        });

        Assert.Contains("VAT number is invalid", body);
    }

    [Theory]
    [InlineData("text", "O'Brien", "Name eq 'O''Brien'")]
    [InlineData("number", " 42 ", "Name eq 42")]
    [InlineData("boolean", "True", "Name eq true")]
    [InlineData("number", "1 or Id gt 0", null)]
    [InlineData("date", "2026-01-01", null)]
    public async Task ProxyLookupFiltersInTheFieldType(string type, string term, string? filter)
    {
        using var stub = Json("""{"value":[]}""");
        using var http = new HttpClient(stub);

        await ProxyQuery.LookupAsync(http, Readable(), [new() { Name = "Name", DataType = type }], term, TestContext.Current.CancellationToken);

        Assert.Equal(filter is null ? "?$top=1000" : "?$filter=" + filter, stub.Query);
    }

    [Fact]
    public async Task ProxyListCountsEveryRemoteRow()
    {
        using var stub = Json(new JsonObject { ["value"] = new JsonArray([.. Enumerable.Range(1, 60).Select(i => new JsonObject { ["Id"] = i })]) }.ToJsonString());
        using var http = new HttpClient(stub);
        FieldDefinition id = new() { Name = "Id", DataType = "number" };

        var (page, _) = await ProxyQuery.ListAsync(http, Readable(), [id], null, 3, 25, ct: TestContext.Current.CancellationToken);

        Assert.Equal("?$top=1000", stub.Query);
        Assert.Equal((60, 10), (page!.Total, page.Records.Count));
    }

    [Theory]
    [InlineData("/", "https://203.0.113.10")]
    [InlineData("/v2/", "https://203.0.113.10/v2")]
    [InlineData("https://203.0.113.20/api", "https://203.0.113.20/api")]
    [InlineData("https://{region}.example.com", "https://eu.example.com")]
    [InlineData("https://{unknown}.example.com", "")]
    public async Task SpecServerResolvesAgainstTheSpecUrl(string server, string expected)
    {
        using var http = new HttpClient(Json($$$"""{"openapi":"3.1.0","servers":[{"url":"{{{server}}}","variables":{"region":{"default":"eu"}} }],"paths":{} }"""));

        var (_, baseUrl, error) = await OpenApiProxy.FetchOperationsAsync(http, "https://203.0.113.10/docs/openapi.json");

        Assert.Null(error);
        Assert.Equal(expected, baseUrl);
    }

    [Fact]
    public async Task SharedPathParametersAreRead()
    {
        using var http = new HttpClient(Json("""
            {"openapi":"3.1.0",
             "components":{"parameters":{"Tenant":{"name":"tenant","in":"path","schema":{"type":"integer","default":7}}}},
             "paths":{"/{tenant}/{site}/items":{
               "parameters":[{"$ref":"#/components/parameters/Tenant"},{"name":"site","in":"path"}],
               "post":{},"delete":{}}}}
            """));

        var (ops, _, _) = await OpenApiProxy.FetchOperationsAsync(http, "https://203.0.113.10/openapi.json");

        var op = Assert.Single(ops);
        Assert.Equal(["tenant", "site"], op.PathParams.Select(p => p.Name));
        Assert.Equal("/7/{site}/items", OpenApiProxy.SubstitutePath(op, []));
    }

    [Fact]
    public async Task SampledFieldsAreOptionalAndKeepTheirType()
    {
        using var http = new HttpClient(Json("""{"value":[{"Id":1,"Sku":"001"},{"Id":2,"Sku":"002"}]}"""));

        var (props, _) = await OpenApiProxy.SampleFieldsAsync(http, "https://203.0.113.10/items", "");

        Assert.Equal([("Id", "number"), ("Sku", "text")], props.Select(p => (p.Name, OpenApiProxy.MapFieldType(p))));
        Assert.DoesNotContain(props, p => p.Required);
    }

    [Theory]
    [InlineData("""{"title":"Validation failed","errors":{"Sku":["Unknown sku."]}}""", "Sku: Unknown sku.")]
    [InlineData("""{"error":{"code":"400","message":"Unknown sku."}}""", "Unknown sku.")]
    public void RemoteErrorKeepsItsReason(string body, string expected) =>
        Assert.Equal(expected, OpenApiProxy.TryParseError(body));

    [Fact]
    public void ProxyTableIsNotPublished()
    {
        var table = Readable();
        table.ProxyUrl = table.ProxyReadUrl;
        table.ApiName = "remote";
        Assert.Empty(FieldValidation.ValidateTable(table, []));

        table.ApiEnabled = true;
        Assert.Equal([FieldValidation.ProxyNotPublished], FieldValidation.ValidateTable(table, []));
    }
}
