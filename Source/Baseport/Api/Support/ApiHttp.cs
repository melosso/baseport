using System.Globalization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Net.Http.Headers;

namespace Baseport;

internal static class ApiHttp
{
    internal static bool IsPublic(PathString path) =>
        path.StartsWithSegments("/api/v1") || path.StartsWithSegments("/api/auth/v1")
        || path.StartsWithSegments("/api/forms") || path.StartsWithSegments("/api/portal") || path.StartsWithSegments("/api/hooks")
        || path.StartsWithSegments("/api/transaction") || path.Equals("/api/openapi.json") || path.Equals(McpEndpoints.Route);

    internal static void UseApiHttp(this IApplicationBuilder app)
    {
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            // The handler logs faults itself. The framework logs a refused parameter as an error.
            SuppressDiagnosticsCallback = _ => true,
            ExceptionHandler = async ctx =>
            {
                var ex = ctx.Features.Get<IExceptionHandlerFeature>()?.Error;
                var status = ex is BadHttpRequestException bad ? bad.StatusCode : 500;
                if (ex != null && status >= 500) Serilog.Log.Error(ex, "Unhandled exception on {Path}", ctx.Request.Path);
                ctx.Response.StatusCode = status;
                if (ctx.Request.Path.StartsWithSegments("/api")) await WriteErrorAsync(ctx, (ex as SearchPatternException)?.Message);
            }
        });

        // Include empty framework responses such as routing's 405 and binding's 415.
        app.UseWhen(ctx => IsPublic(ctx.Request.Path) ||
            (ctx.GetEndpoint() is null && ctx.Request.Path.StartsWithSegments("/api")), api =>
        {
            api.UseStatusCodePages(error => WriteErrorAsync(error.HttpContext));
            api.Use(async (ctx, next) =>
            {
                ctx.Response.Headers.CacheControl = "no-store";
                ctx.GetEndpoint()?.Metadata.GetMetadata<ApiRetirement>()?.Apply(ctx.Response.Headers);
                var req = ctx.Request;
                if (ctx.GetEndpoint() is RouteEndpoint &&
                    (req.Path.StartsWithSegments("/api/auth/v1") || req.Path.StartsWithSegments("/api/transaction")))
                {
                    if (AcceptGate(ctx) is { } refusal)
                    {
                        await refusal.ExecuteAsync(ctx);
                        return;
                    }
                    if (HttpMethods.IsPost(req.Method) && req.ContentType != null && !IsJson(req))
                    {
                        await ApiProblems.Write(ctx, ApiProblem.UnsupportedMediaType, "Send UTF-8 application/json.").ExecuteAsync(ctx);
                        return;
                    }
                }
                await next(ctx);
            });
        });
    }

    private static Task WriteErrorAsync(HttpContext ctx, string? detail = null)
    {
        var status = ctx.Response.StatusCode;
        var problem = ApiProblem.ForStatus(status);
        if (problem.Status != status) problem = problem with { Status = status };
        ctx.Response.Headers.CacheControl = "no-store";
        return ApiProblems.Write(ctx, problem, status >= 500 ? "Internal server error." : detail ?? problem.Title).ExecuteAsync(ctx);
    }

    internal static bool IsJson(HttpRequest request) =>
        MediaTypeHeaderValue.TryParse(request.ContentType, out var type)
        && type.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
        && (!type.Charset.HasValue || HeaderUtilities.RemoveQuotes(type.Charset).Equals("utf-8", StringComparison.OrdinalIgnoreCase));

    internal static IResult? AcceptGate(HttpContext ctx, string type = "application/json")
    {
        if (!ctx.Request.Headers.ContainsKey(HeaderNames.Accept)) return null;
        var offered = new MediaTypeHeaderValue(type);
        var match = ctx.Request.GetTypedHeaders().Accept?
            .Where(offered.IsSubsetOf)
            .OrderBy(x => x.MatchesAllTypes ? 2 : x.MatchesAllSubTypes ? 1 : 0)
            .ThenByDescending(x => x.Quality ?? 1)
            .FirstOrDefault();
        return match is not null && match.Quality is not 0 ? null
            : ApiProblems.Write(ctx, ApiProblem.NotAcceptable, $"This endpoint returns {type}.");
    }
}

// Opt in only once a migration guide and both dates have been published.
internal sealed class ApiRetirement
{
    private readonly string _deprecation;
    private readonly string _sunset;
    private readonly string _link;

    internal ApiRetirement(DateTimeOffset deprecated, DateTimeOffset sunset, Uri guide)
    {
        if (sunset < deprecated) throw new ArgumentOutOfRangeException(nameof(sunset));
        _deprecation = "@" + deprecated.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        _sunset = sunset.ToString("R", CultureInfo.InvariantCulture);
        _link = $"<{guide.AbsoluteUri}>; rel=\"deprecation\"";
    }

    internal void Apply(IHeaderDictionary headers)
    {
        headers["Deprecation"] = _deprecation;
        headers["Sunset"] = _sunset;
        headers.Append("Link", _link);
    }
}
