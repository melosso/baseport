using Microsoft.AspNetCore.Http.Features;

namespace Baseport;

public static class BodyLimits
{
    public const long FormDefinitionBytes = 1024 * 1024;
    public const long AuthBytes = 16 * 1024;
    public const long TransactionBytes = 4 * 1024 * 1024;

    public static long? For(PathString path, bool files = false) =>
        path.StartsWithSegments("/api/auth") ? AuthBytes
        : path.StartsWithSegments("/api/_admin/forms") ? FormDefinitionBytes
        : path.StartsWithSegments("/api/_admin/apps") ? FormDefinitionBytes
        : path.StartsWithSegments("/api/hooks") ? AutomationEndpoints.HookBytes
        : path.StartsWithSegments("/api/transaction") || path.StartsWithSegments(McpEndpoints.Route) ? TransactionBytes
        : !files && (path.StartsWithSegments("/api/forms") || path.StartsWithSegments("/api/portal") || path.StartsWithSegments("/api/v1")) ? TransactionBytes
        : null;

    public static IApplicationBuilder UseBodyLimits(this IApplicationBuilder app) =>
        app.Use(async (ctx, next) =>
        {
            if (For(ctx.Request.Path, ctx.Request.HasFormContentType) is not { } limit)
            {
                await next(ctx);
                return;
            }

            if (ctx.Request.ContentLength > limit)
            {
                await TooLargeAsync(ctx, limit);
                return;
            }

            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
                feature.MaxRequestBodySize = limit;

            await next(ctx);

            if (ctx.Response.StatusCode == StatusCodes.Status413PayloadTooLarge && !ctx.Response.HasStarted)
                await TooLargeAsync(ctx, limit);
        });

    private static Task TooLargeAsync(HttpContext ctx, long limit)
    {
        ctx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
        return ctx.Response.WriteAsJsonAsync(
            ApiProblems.Body(ctx, ApiProblem.TooLarge, $"The request body exceeds {limit / 1024} KB."),
            options: null, contentType: ApiProblems.ContentType);
    }
}
