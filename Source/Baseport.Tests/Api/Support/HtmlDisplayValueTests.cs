using System.Text.Json.Nodes;
using Xunit;
using Baseport;

namespace Baseport.Tests;

public class HtmlDisplayValueTests
{
    [Fact]
    public void ObjectCellDisplaysTypedValues()
    {
        var node = JsonNode.Parse("""{"Phone":"+31 6 1234 5678","Note":"a & b"}""");

        var shown = Html.DisplayValue(node);

        Assert.Contains("+31 6 1234 5678", shown);
        Assert.Contains("a & b", shown);
        Assert.DoesNotContain("\\u", shown);
    }

    [Theory]
    [InlineData("""{"Street":"Main 1","City":"Ghent","Zip":""}""", "Main 1, Ghent")]
    [InlineData("""{"Net":100,"Vat":21}""", "Net 100, Vat 21")]
    [InlineData("""{"Name":"A","Rows":2,"Gone":null}""", "Name A, Rows 2")]
    [InlineData("{}", "")]
    public void ObjectReadsAsText(string json, string expected) =>
        Assert.Equal(expected, Html.DisplayValue(JsonNode.Parse(json)));

    [Fact]
    public void ObjectListDisplaysTypedValues()
    {
        var node = JsonNode.Parse("""[{"Phone":"+31 6 1234 5678"}]""");
        Assert.DoesNotContain("\\u", Html.DisplayValue(node));
    }

    [Fact]
    public void CellEscapesMarkup()
    {
        var node = JsonNode.Parse("""{"X":"<script>alert(1)</script>"}""");

        var cell = Html.Cell(Html.DisplayValue(node));

        Assert.DoesNotContain("<script>", cell);
        Assert.Contains("&lt;script&gt;", cell);
    }
}
