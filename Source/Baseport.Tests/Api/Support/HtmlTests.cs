using Xunit;
using Baseport;

namespace Baseport.Tests;

public class HtmlTests
{
    [Fact]
    public void DeleteButtonHasIdentifier()
    {
        var html = Html.IconButton("trash", "Delete", "deleteRecord", "abc123", "ACME-001");

        Assert.Contains("data-click=\"deleteRecord\"", html);
        Assert.Equal(new[] { "abc123", "ACME-001" }, Args(html));
    }

    [Fact]
    public void IdentifierCannotEscapeArguments()
    {
        var html = Html.IconButton("trash", "Delete", "deleteRecord", "abc123", "\"><img src=x onerror=alert(1)>");

        Assert.DoesNotContain("<img", html);
        Assert.Equal(new[] { "abc123", "\"><img src=x onerror=alert(1)>" }, Args(html));
    }

    private static string[]? Args(string html)
    {
        var start = html.IndexOf("data-args=\"", StringComparison.Ordinal) + "data-args=\"".Length;
        return System.Text.Json.JsonSerializer.Deserialize<string[]>(System.Net.WebUtility.HtmlDecode(html[start..html.IndexOf('"', start)]));
    }

    [Fact]
    public void LongIdentifierIsTruncated()
    {
        Assert.Equal("short", Html.Shorten("short"));
        Assert.Equal(new string('x', 60), Html.Shorten(new string('x', 60)));
        Assert.Equal(new string('x', 60) + "…", Html.Shorten(new string('x', 61)));
        Assert.Equal("cut here…", Html.Shorten("cut here      and more", 14));
    }
}
