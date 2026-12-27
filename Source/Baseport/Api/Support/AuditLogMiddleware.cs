namespace Baseport;

public static class AuditLogMiddleware
{
    private const string NoteKey = "baseport.audit-note";
    private const string StatusKey = "baseport.audit-status";
    private const string TableKey = "baseport.audit-table";

    // status and table let an MCP tool record the inner operation's outcome; the /api/mcp response is always 200.
    public static void Note(HttpContext ctx, string message, int? status = null, string? table = null)
    {
        ctx.Items[NoteKey] = ClientErrorEndpoints.Clean(message, 200);
        if (status is not null) ctx.Items[StatusKey] = status;
        if (!string.IsNullOrEmpty(table)) ctx.Items[TableKey] = ClientErrorEndpoints.Clean(table, 200);
    }

    // routing ignores case
    internal static bool ShouldLog(string path, string method, bool hasNote)
    {
        if (!path.StartsWith("/api", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/_admin/logs", StringComparison.OrdinalIgnoreCase)
            || path.Equals(ClientErrorEndpoints.Route, StringComparison.OrdinalIgnoreCase)) return false;

        // Tool calls that write leave a note. The rest is protocol traffic and reads.
        if (path.Equals(McpEndpoints.Route, StringComparison.OrdinalIgnoreCase)) return hasNote;

        return hasNote
            || !(HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method))
            || path.StartsWith("/api/_admin", StringComparison.OrdinalIgnoreCase);
    }

    public static IApplicationBuilder UseAuditLog(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            await next();

            if (Build(context) is { } entry)
                context.RequestServices.GetRequiredService<AuditLogWriter>().Enqueue(entry);
        });

    internal static AuditLog? Build(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "";
        var method = context.Request.Method;

        var note = context.Items[NoteKey] as string;
        if (!ShouldLog(path, method, note is not null)) return null;

        return new AuditLog
        {
            Id = Ids.NewShortId(12),
            CreatedAt = DateTime.UtcNow,
            Method = method,
            Path = path,
            Status = context.Items[StatusKey] as int? ?? context.Response.StatusCode,
            Message = note ?? "",
            TableName = context.Items[TableKey] as string ?? "",
            UserId = AdminAuth.UserIdFor(context) ?? "",
            ClientIp = context.Connection.RemoteIpAddress?.ToString() ?? "unknown"
        };
    }
}
