using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Baseport;

public static class ApiConditional
{
    internal static string ContentTag(string json) =>
        $"\"{Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(json)).AsSpan(0, 16))}\"";

    public static EntityTagHeaderValue ETag(Record record) =>
        new($"\"{record.Id}-{record.UpdatedAt.Ticks}\"", isWeak: false);

    public static void SetETag(HttpContext ctx, Record record) =>
        ctx.Response.Headers.ETag = ETag(record).ToString();

    public static bool Matches(HttpContext ctx, Record record) =>
        ctx.Request.Headers.IfMatch.Count == 0 || Contains(ctx.Request.Headers.IfMatch, ETag(record), strong: true);

    public static bool NotModified(HttpContext ctx, Record record) =>
        Contains(ctx.Request.Headers.IfNoneMatch, ETag(record), strong: false);

    internal static bool Contains(StringValues header, EntityTagHeaderValue? current, bool strong)
    {
        if (header.Count == 0) return false;
        if (header.Count == 1 && header[0]?.Trim() == "*") return true;
        return current is not null && EntityTagHeaderValue.TryParseStrictList(header, out var tags)
            && tags.Any(tag => tag.Compare(current, useStrongComparison: strong));
    }

    // RFC 9110 §13.2.2. Call after authorization and existence checks. Collections
    // exist even when empty, but have no entity tag to match except the wildcard.
    internal static IResult? Check(HttpContext ctx, EntityTagHeaderValue? current)
    {
        var headers = ctx.Request.Headers;
        if (headers.IfMatch.Count > 0 && !Contains(headers.IfMatch, current, strong: true))
            return Failed(ctx);
        if (!Contains(headers.IfNoneMatch, current, strong: false)) return null;
        return HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method)
            ? Results.StatusCode(StatusCodes.Status304NotModified) : Failed(ctx);
    }

    internal static IResult Failed(HttpContext ctx)
    {
        ctx.Response.Headers.Remove(HeaderNames.ETag);
        ctx.Response.Headers.CacheControl = "no-store";
        return ApiProblems.Write(ctx, ApiProblem.PreconditionFailed,
            "The request precondition failed. Read the current version before retrying.");
    }
}
