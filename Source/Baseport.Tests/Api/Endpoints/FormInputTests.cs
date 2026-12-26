using System.Text;
using Xunit;

namespace Baseport.Tests;

public sealed class FormInputTests : FormTestHost
{
    private const string HalfPair = "\\ud800";

    [Theory]
    [InlineData("application/json", "{\"Subject\":\"" + HalfPair + "\"}")]
    [InlineData("application/json", "{\"" + HalfPair + "\":\"x\"}")]
    [InlineData("application/json", "{\"Subject\":\"a\",\"Subject\":\"b\"}")]
    [InlineData("application/json", "[]")]
    [InlineData("multipart/form-data; boundary=q", "truncated")]
    [InlineData("multipart/form-data", "truncated")]
    public async Task MalformedAnswersAreRefused(string type, string body)
    {
        var id = await PublishedAsync();

        AssertStatus(400, await SendAsync("POST", SubmitRoute, id, content: Raw(type, body)));

        AssertStatus(200, await SendAsync("POST", SubmitRoute, id, content: Raw("application/json", "{\"Subject\":\"\\ud83d\\ude00\"}")));
    }

    [Fact]
    public async Task MalformedSubmissionDocumentIsRefused()
    {
        var id = await PublishedAsync();
        var document = "{\"publishedRevision\":\"x\",\"parent\":{\"Subject\":\"" + HalfPair + "\"},\"children\":{}}";

        AssertStatus(400, await SendAsync("POST", SubmissionsRoute, id, content: Raw("application/json", document)));
    }

    private async Task<string> PublishedAsync()
    {
        var draft = await CreateDraftAsync();
        AssertStatus(200, await PublishAsync(draft.Id, draft.Tag));
        return draft.Id;
    }

    private static StringContent Raw(string type, string body)
    {
        var content = new StringContent(body, Encoding.UTF8);
        content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(type);
        return content;
    }
}
