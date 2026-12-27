using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Baseport;

public static class OpenApiProxy
{
    public sealed record OpInfo(string Path, string Method, string Summary, string OperationId, IReadOnlyList<PathParam> PathParams, IReadOnlyList<FieldProp> Props, IReadOnlyList<string> QueryParams);
    public sealed record PathParam(string Name, bool Required, string Type, string? EnumValue, string Default);
    public sealed record FieldProp(string Name, string Type, string Format, IReadOnlyList<string> EnumValues, bool Required, IReadOnlyList<FieldProp>? Members = null);

    private static string BaseUrl(string specUrl, string? specJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(specJson ?? "{}");
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("servers", out var servers) && servers.ValueKind == JsonValueKind.Array)
                foreach (var s in servers.EnumerateArray())
                    if (s.ValueKind == JsonValueKind.Object && s.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(u.GetString()))
                        return Uri.TryCreate(new Uri(specUrl), WithDefaults(u.GetString()!, s), out var server) ? server.AbsoluteUri.TrimEnd('/') : "";
            return SpecOrigin(specUrl);
        }
        catch (JsonException) { return SpecOrigin(specUrl); }
    }

    private static string WithDefaults(string url, JsonElement server)
    {
        if (server.TryGetProperty("variables", out var variables) && variables.ValueKind == JsonValueKind.Object)
            foreach (var variable in variables.EnumerateObject())
                if (variable.Value.ValueKind == JsonValueKind.Object && variable.Value.TryGetProperty("default", out var value) && value.ValueKind == JsonValueKind.String)
                    url = url.Replace("{" + variable.Name + "}", value.GetString());
        return url;
    }

    private static string SpecOrigin(string specUrl) =>
        Uri.TryCreate(specUrl, UriKind.Absolute, out var uri) ? $"{uri.Scheme}://{uri.Authority}" : "";

    public static async Task<(IReadOnlyList<OpInfo> Ops, string BaseUrl, string? Error)> FetchOperationsAsync(HttpClient http, string specUrl)
    {
        if (ProxyTarget.Problem(specUrl) is { } blocked) return ([], "", blocked);

        string? json;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, specUrl);
            req.Headers.Accept.ParseAdd("application/json");
            using var resp = await http.SendAsync(req);
            if (!resp.IsSuccessStatusCode) return ([], "", $"Could not fetch spec ({resp.StatusCode}).");
            json = await resp.Content.ReadAsStringAsync();
        }
        catch (Exception ex) { return ([], "", $"Could not fetch spec: {ex.Message}"); }

        JsonNode? root;
        try { root = JsonNode.Parse(json!); }
        catch (Exception ex) { return ([], "", $"Spec is not valid JSON: {ex.Message}"); }
        if (root is not JsonObject rootObj || (rootObj["openapi"] is null && rootObj["swagger"] is null))
            return ([], "", "Not an OpenAPI/Swagger document.");

        var ops = new List<OpInfo>();
        if (rootObj["paths"] is JsonObject paths)
        {
            foreach (var (path, pathNode) in paths)
            {
                if (pathNode is not JsonObject pathObj) continue;
                foreach (var (m, opNode) in pathObj)
                {
                    if (m is not ("get" or "post" or "put" or "patch") || opNode is not JsonObject op) continue;
                    var pathParams = new List<PathParam>();
                    var queryParams = new List<string>();
                    // An operation's own parameter replaces the path's parameter of the same name.
                    var parameters = new[] { op["parameters"], pathObj["parameters"] }.OfType<JsonArray>()
                        .SelectMany(a => a).Select(p => ResolveRef(p, rootObj)).OfType<JsonObject>()
                        .DistinctBy(p => (StrOf(p["in"]), StrOf(p["name"])));
                    foreach (var po in parameters)
                    {
                        if (StrOf(po["in"]) == "query")
                        {
                            var qn = StrOf(po["name"]);
                            if (!string.IsNullOrEmpty(qn)) queryParams.Add(qn!);
                        }
                        if (StrOf(po["in"]) == "path")
                        {
                            var sch = ResolveRef(po["schema"], rootObj) as JsonObject;
                            var type = sch != null ? StrOf(sch["type"]) : "string";
                            if (string.IsNullOrEmpty(type)) type = "string";
                            string? enumVal = null;
                            var def = "";
                            if (sch != null)
                            {
                                if (sch["enum"] is JsonArray ea && ea.Count > 0) enumVal = Scalar(ea[0]);
                                if (sch["default"] is not null) def = Scalar(sch["default"]);
                                else if (sch["example"] is not null) def = Scalar(sch["example"]);
                            }
                            pathParams.Add(new PathParam(StrOf(po["name"]) ?? "", IsTruthy(po["required"]), type, enumVal, def));
                        }
                    }

                    var props = new List<FieldProp>();
                    var requestSchema = op["requestBody"]?["content"]?["application/json"]?["schema"];
                    if (requestSchema is JsonObject rb) props = CollectProps(rb, rootObj);
                    if (props.Count == 0)
                    {
                        var getOp = pathObj["get"] as JsonObject;
                        var respSchema = getOp?["responses"]?["200"]?["content"]?["application/json"]?["schema"];
                        if (respSchema is JsonObject rs) props = Optional(CollectProps(rs, rootObj));
                    }

                    ops.Add(new OpInfo(path, m.ToUpperInvariant(), StrOf(op["summary"]) ?? "", StrOf(op["operationId"]) ?? "", pathParams, props, queryParams));
                }
            }
        }
        return (ops, BaseUrl(specUrl, json), null);
    }

    static List<FieldProp> CollectProps(JsonObject schema, JsonObject root)
    {
        var props = new List<FieldProp>();
        var resolved = ResolveRef(schema, root) as JsonObject ?? schema;
        var required = new HashSet<string>();
        if (resolved["required"] is JsonArray ra)
            foreach (var r in ra) if (r is JsonValue rv && rv.TryGetValue<string>(out var n)) required.Add(n);
        if (resolved["properties"] is JsonObject pobj)
            foreach (var (name, pnode) in pobj)
            {
                var ps = ResolveRef(pnode, root) as JsonObject ?? pnode as JsonObject;
                if (ps == null) continue;
                var type = StrOf(ps["type"]);
                if (ps["type"] is JsonArray ta && ta.Count > 0) type = StrOf(ta[0]) ?? "string";
                if (string.IsNullOrEmpty(type)) type = ps["enum"] is null ? "string" : "string";
                var fmt = StrOf(ps["format"]) ?? "";
                var enumVals = new List<string>();
                if (ps["enum"] is JsonArray ea)
                    foreach (var e in ea) if (e is not null) enumVals.Add(StrOf(e) ?? e.ToJsonString());
                props.Add(new FieldProp(name, type, fmt, enumVals, required.Contains(name)));
            }
        return props;
    }

    public static async Task<(IReadOnlyList<FieldProp> Props, string? Error)> SampleFieldsAsync(HttpClient http, string url, string token, int limit = 20)
    {
        if (ProxyTarget.Problem(url) is { } blocked) return ([], blocked);

        var probe = url;
        if (!probe.Contains('?')) probe += "?$top=" + limit;

        JsonNode? body;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, probe);
            req.Headers.Accept.ParseAdd("application/json");
            req.Headers.UserAgent.ParseAdd(BrowserUserAgent);
            if (!string.IsNullOrWhiteSpace(token)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var resp = await http.SendAsync(req);
            var raw = await resp.Content.ReadAsStringAsync();
            Serilog.Log.Information("Proxy sample GET {Url} -> {Status}", ProxyLog.Redact(probe), (int)resp.StatusCode);
            if (!resp.IsSuccessStatusCode)
                return ([], $"Could not read a sample record ({(int)resp.StatusCode}). {TryParseError(raw) ?? ""}".Trim());
            body = TryParseJson(raw);
        }
        catch (HttpRequestException ex) { return ([], $"Could not reach the endpoint: {ex.Message}"); }
        catch (TaskCanceledException) { return ([], "The endpoint timed out."); }

        var sampled = Records(body);
        if (sampled.Count == 0) return ([], "The endpoint returned no records to infer fields from.");
        return (Optional(DefinitionImport.InferFields(sampled, fromText: false)), null);
    }

    // A record shows what the remote API returns, not what it requires: its own id is always there.
    private static List<FieldProp> Optional(IReadOnlyList<FieldProp> props) => props.Select(p => p with { Required = false }).ToList();

    public static JsonObject? FirstRecord(JsonNode? body)
    {
        if (body is JsonArray top) return top.OfType<JsonObject>().FirstOrDefault();
        if (body is not JsonObject obj) return null;

        foreach (var key in CollectionKeys)
            if (obj[key] is JsonArray arr)
                return arr.OfType<JsonObject>().FirstOrDefault();

        return obj.Any(kv => kv.Value is JsonValue) ? obj : null;
    }

    public static IReadOnlyList<JsonObject> Records(JsonNode? body)
    {
        if (body is JsonArray top) return top.OfType<JsonObject>().ToList();
        if (body is not JsonObject obj) return new List<JsonObject>();
        foreach (var key in CollectionKeys)
            if (obj[key] is JsonArray arr) return arr.OfType<JsonObject>().ToList();
        return obj.Any(kv => kv.Value is JsonValue) ? new List<JsonObject> { obj } : new List<JsonObject>();
    }

    private static readonly string[] CollectionKeys = { "value", "data", "items", "results", "records", "rows" };

    public const string BrowserUserAgent =
        "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36";

    public static string MapFieldType(FieldProp p)
    {
        if (p.EnumValues.Count > 0) return "select";
        return p.Format switch
        {
            "date" => "date",
            "date-time" => "datetime",
            "email" => "email",
            "uri" or "url" => "url",
            _ => p.Type switch
            {
                "integer" or "number" => "number",
                "boolean" => "boolean",
                "object" => "json",
                "array" => "array",
                _ => "text"
            }
        };
    }

    // A parameter without a value stays in the path as {name}.
    public static string SubstitutePath(OpInfo op, JsonObject pathParams)
    {
        var path = op.Path;
        foreach (var pp in op.PathParams)
        {
            var val = StrOf(pathParams[pp.Name]);
            if (string.IsNullOrEmpty(val)) val = pp.EnumValue ?? pp.Default;
            if (!string.IsNullOrEmpty(val)) path = path.Replace("{" + pp.Name + "}", Uri.EscapeDataString(val));
        }
        return path;
    }

    public static JsonNode? TryParseJson(string raw)
    {
        try { return JsonNode.Parse(raw); } catch (JsonException) { return null; }
    }

    public static string? TryParseError(string raw)
    {
        try
        {
            if (JsonNode.Parse(raw) is not JsonObject n) return null;
            if (n["error"] is JsonObject inner) n = inner;
            var candidates = new[] { "error", "message", "detail" };
            foreach (var c in candidates)
            {
                var v = n[c];
                if (v != null)
                {
                    var s = StrOf(v);
                    if (!string.IsNullOrWhiteSpace(s)) return s;
                }
            }
            if (n["errors"] is JsonObject eo)
            {
                var parts = eo.Select(kv => (kv.Key, Text: kv.Value is JsonArray list ? string.Join(" ", list.Select(StrOf)) : StrOf(kv.Value)))
                    .Where(e => !string.IsNullOrWhiteSpace(e.Text)).Select(e => $"{e.Key}: {e.Text}").ToList();
                if (parts.Count > 0) return string.Join("; ", parts);
            }
            return StrOf(n["title"]);
        }
        catch (JsonException) { return null; }
    }

    static JsonNode? ResolveRef(JsonNode? node, JsonObject root)
    {
        const string prefix = "#/components/";
        if (node is JsonObject o && o["$ref"] is JsonValue rv)
        {
            if (rv.TryGetValue<string>(out var refPath) && refPath.StartsWith(prefix, StringComparison.Ordinal)
                && refPath[prefix.Length..].Split('/', 2) is [var kind, var name])
                return (root["components"] as JsonObject)?[kind] is JsonObject group ? group[name] : null;
        }
        return node;
    }

    static string? StrOf(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    static string Scalar(JsonNode? node) => StrOf(node) ?? node?.ToJsonString() ?? "";
    static bool IsTruthy(JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var b) && b;
}

