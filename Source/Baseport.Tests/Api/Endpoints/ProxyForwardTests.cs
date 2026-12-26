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
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer());
    }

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
}
