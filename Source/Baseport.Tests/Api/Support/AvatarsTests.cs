using Xunit;
using Baseport;

namespace Baseport.Tests;

public class AvatarsTests
{
    [Fact]
    public void DataUri_RendersSliceAvatarOnAConfiguredBackground()
    {
        var uri = Avatars.DataUri("ada@example.com");

        Assert.NotNull(uri);
        Assert.StartsWith("data:image/svg+xml", uri);
        var svg = Uri.UnescapeDataString(uri);
        Assert.Contains(new[] { "ffe3ea", "e3edff", "e2f5e9", "fdf1d4", "efe6ff" }, color => svg.Contains(color, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DataUri_IsStableForTheSameSeed() =>
        Assert.Equal(Avatars.DataUri("grace@example.com"), Avatars.DataUri("grace@example.com"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void DataUri_ReturnsNullWithoutASeed(string? seed) =>
        Assert.Null(Avatars.DataUri(seed));
}
