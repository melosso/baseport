using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;

namespace Baseport;

public static class RateLimit
{
    public const string Submit = "form-submit";
    public const string Lookup = "form-lookup";
    public const string List = "form-list";
    public const string Schema = "form-schema";
    public const string Portal = "portal";
    public const string Auth = "auth";
    public const string Oidc = "auth-oidc";
    public const string ClientError = "client-error";
    public const string Upload = "upload";
    public const string Docs = "docs";
    public const string Health = "health";
    public const string Hook = "hook";
    public const string Mcp = "mcp";

    private static readonly (string Name, int PerMinute)[] Policies =
    {
        (Submit, 20), (Lookup, 10), (List, 60), (Schema, 60), (Portal, 600), (Auth, 10), (Oidc, 20), (ClientError, 10), (Upload, 30), (Docs, 60), (Health, 120), (Hook, 120), (Mcp, 120)
    };

    public static string ClientKey(HttpContext ctx) =>
        ctx.Connection.RemoteIpAddress is { } ip ? Bucket(ip) : "unknown";

    // key ipv6 by /64 prefix
    internal static string Bucket(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != AddressFamily.InterNetworkV6) return ip.ToString();

        var bytes = ip.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return $"{new IPAddress(bytes)}/64";
    }

    public static string PartitionKey(HttpContext ctx, string policy) =>
        $"{policy}:{(policy == Portal ? "" : ctx.Request.RouteValues["fpid"] ?? "")}:{ClientKey(ctx)}";

    // Colleagues share an office address, so signed-in portal calls also have a budget per account.
    private static readonly PartitionedRateLimiter<(string User, bool Read)> PortalCallers =
        PartitionedRateLimiter.Create<(string User, bool Read), (string, bool)>(call =>
            RateLimitPartition.GetFixedWindowLimiter((call.User, call.Read), _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = call.Read ? 240 : 30,
                Window = TimeSpan.FromMinutes(1)
            }));

    internal static bool AllowPortal(HttpContext ctx, string user)
    {
        using var lease = PortalCallers.AttemptAcquire((user, HttpMethods.IsGet(ctx.Request.Method)));
        return lease.IsAcquired;
    }

    // Take a slot only after the request body is read, or a slow upload holds it for every caller.
    internal static ValueTask<RateLimitLease> RecordSlotAsync(HttpContext ctx) =>
        ctx.RequestServices.GetRequiredService<PartitionedRateLimiter<bool>>()
            .AcquireAsync(HttpMethods.IsGet(ctx.Request.Method), 1, ctx.RequestAborted);

    internal static IResult Busy(HttpContext ctx)
    {
        ctx.Response.Headers.RetryAfter = "1";
        return ApiProblems.Write(ctx, ApiProblem.TooManyRequests, "The API is busy. Wait a second and try again.");
    }

    public static void AddBaseportRateLimiter(this IServiceCollection services)
    {
        // SQLite calls occupy workers even through the async API. Limit reads across
        // all tables and let one write prepare while another holds SQLite's write lock.
        services.AddSingleton(_ => PartitionedRateLimiter.Create<bool, bool>(read =>
            RateLimitPartition.GetConcurrencyLimiter(read, _ => new ConcurrencyLimiterOptions
            {
                PermitLimit = read ? Math.Clamp(Environment.ProcessorCount - 2, 1, 16) : 2,
                QueueLimit = 64,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst
            })));

        services.AddRateLimiter(options =>
        {
            foreach (var (name, perMinute) in Policies)
            {
                var policy = name;
                var budget = perMinute;
                options.AddPolicy(policy, ctx => RateLimitPartition.GetFixedWindowLimiter(
                    PartitionKey(ctx, policy),
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = budget, Window = TimeSpan.FromMinutes(1) }));
            }

            options.OnRejected = async (ctx, token) =>
            {
                ctx.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                ctx.HttpContext.Response.Headers.RetryAfter = "60";
                await ctx.HttpContext.Response.WriteAsJsonAsync(
                    ApiProblems.Body(ctx.HttpContext, ApiProblem.TooManyRequests, "Too many requests. Wait a minute and try again."),
                    options: null, contentType: ApiProblems.ContentType, cancellationToken: token);
            };
        });
    }
}
