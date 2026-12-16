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
    public const string Auth = "auth";
    public const string Oidc = "auth-oidc";
    public const string ClientError = "client-error";
    public const string Upload = "upload";
    public const string Docs = "docs";
    public const string Health = "health";
    public const string Records = "records";

    private static readonly (string Name, int PerMinute)[] Policies =
    {
        (Submit, 20), (Lookup, 10), (List, 60), (Schema, 60), (Auth, 10), (Oidc, 20), (ClientError, 10), (Upload, 30), (Docs, 60), (Health, 120)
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
        $"{policy}:{ctx.Request.RouteValues["fpid"] ?? ""}:{ClientKey(ctx)}";

    public static void AddBaseportRateLimiter(this IServiceCollection services) =>
        services.AddRateLimiter(options =>
        {
            // SQLite calls occupy workers even through the async API. Limit reads across
            // all tables and let one write prepare while another holds SQLite's write lock.
            options.AddPolicy(Records, ctx => RateLimitPartition.GetConcurrencyLimiter(
                HttpMethods.IsGet(ctx.Request.Method),
                read => new ConcurrencyLimiterOptions
                {
                    PermitLimit = read ? Math.Clamp(Environment.ProcessorCount - 2, 1, 16) : 2,
                    QueueLimit = 64,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst
                }));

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
                var window = ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out _);
                ctx.HttpContext.Response.Headers.RetryAfter = window ? "60" : "1";
                await ctx.HttpContext.Response.WriteAsJsonAsync(
                    ApiProblems.Body(ctx.HttpContext, ApiProblem.TooManyRequests, window
                        ? "Too many requests. Wait a minute and try again."
                        : "The API is busy. Wait a second and try again."),
                    options: null, contentType: ApiProblems.ContentType, cancellationToken: token);
            };
        });
}
