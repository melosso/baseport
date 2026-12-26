using Xunit;
using Baseport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Baseport.Tests;

public class SecurityHeadersTests
{
    private static async Task<string> PolicyForAsync(string path) =>
        (await HeadersForAsync(path)).ContentSecurityPolicy.ToString();

    private static async Task<IHeaderDictionary> HeadersForAsync(string path)
    {
        var app = new ApplicationBuilder(new ServiceCollection().BuildServiceProvider());
        app.UseSecurityHeaders();
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = HttpMethods.Get;
        ctx.Request.Path = path;
        await app.Build()(ctx);
        return ctx.Response.Headers;
    }

    [Theory]
    [InlineData("/embed.js", "cross-origin")]
    [InlineData("/js/vendor/preact.min.js", "cross-origin")]
    [InlineData("/js/vendor/htm.js", "cross-origin")]
    [InlineData("/js/auth.js", "same-origin")]
    [InlineData("/_/admin", "same-origin")]
    public async Task OtherSitesLoadEmbedScriptsOnly(string path, string expected) =>
        Assert.Equal(expected, (await HeadersForAsync(path))["Cross-Origin-Resource-Policy"].ToString());

    [Theory]
    [InlineData("/uploads/drawing.svg")]
    [InlineData("/uploads/avatars/drawing.svg")]
    [InlineData("/api/v1/files/avatars")]
    public async Task UploadIsSandboxed(string path)
    {
        var policy = await PolicyForAsync(path);

        Assert.Contains("sandbox", policy);
        Assert.Contains("default-src 'none'", policy);
        Assert.DoesNotContain("script-src", policy);
    }

    [Theory]
    [InlineData("/_/admin")]
    [InlineData("/_/auth")]
    [InlineData("/auth/login")]
    public async Task ConsolePagesEnforceTrustedTypes(string path) =>
        Assert.Contains("require-trusted-types-for 'script'; trusted-types default dompurify", await PolicyForAsync(path));

    [Fact]
    public async Task ReferencePageDoesNotEnforceTrustedTypes() =>
        Assert.DoesNotContain("trusted-types", await PolicyForAsync("/docs"));

    [Fact]
    public async Task ConsoleKeepsPolicy() =>
        Assert.Contains("script-src 'self';", await PolicyForAsync("/_/admin"));
}
