using System.Text;
using System.Text.Json;

namespace Baseport;

public static class Html
{

    public static string Text(object? value)
    {
        var raw = value switch
        {
            null => "",
            string s => s,

            DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss"),
            _ => value.ToString() ?? ""
        };

        var sb = new StringBuilder(raw.Length);
        foreach (var c in raw)
        {
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\'': sb.Append("&#39;"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    public static string Row(params string[] cells) => $"<tr>{string.Concat(cells)}</tr>";

    public static string Cell(object? value, string? className = null) =>
        $"<td{Class(className)}>{Text(value)}</td>";

    public static string RawCell(string html, string? className = null) =>
        $"<td{Class(className)}>{html}</td>";

    public static string Muted(object? value) => $"<span class=\"muted\">{Text(value)}</span>";

    public static string Num(double value, int decimals = 0)
    {
        var s = value.ToString("F" + decimals, System.Globalization.CultureInfo.InvariantCulture);
        return $"<span class=\"num\" data-n=\"{s}\">{s}</span>";
    }

    public static string BytesHtml(double bytes)
    {
        var (v, unit) = bytes switch
        {
            < 1024 => (bytes, "B"),
            < 1024 * 1024 => (bytes / 1024, "KB"),
            _ => (bytes / 1024 / 1024, "MB"),
        };
        return $"{Num(v, unit == "B" ? 0 : 1)} {unit}";
    }

    public static string Badge(object? value, string? extra = null) =>
        $"<span class=\"badge{(extra is null ? "" : " " + extra)}\">{Text(value)}</span>";

    public static string Icon(string name, string? extra = null) =>
        $"<i class=\"ph ph-{name}{(extra is null ? "" : " " + extra)}\" aria-hidden=\"true\"></i>";

    public static string Object(string icon, string color, string name) =>
        $"<span class=\"object\">{Icon(icon + "-fill", color)}<strong>{Text(name)}</strong></span>";

    public static string IconButton(string icon, string title, string function, params string[] args) =>
        $"<button type=\"button\" class=\"icon-btn{(icon == "trash" ? " danger" : "")}\" title=\"{Text(title)}\" aria-label=\"{Text(title)}\"{Click(function, args)}>{Icon(icon)}</button>";

    public static string When(DateTime utc, TimeZoneInfo zone, bool seconds = false) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone)
            .ToString(seconds ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    public static string Click(string function, params string[] args) =>
        $" data-click=\"{Text(function)}\"" + (args.Length == 0 ? "" : $" data-args=\"{Text(JsonSerializer.Serialize(args))}\"");

    public static string DisplayValue(System.Text.Json.Nodes.JsonNode? node)
    {
        if (node is null) return "";
        if (node is System.Text.Json.Nodes.JsonArray arr)
            return string.Join(", ", arr.Select(DisplayValue));
        if (node is System.Text.Json.Nodes.JsonObject obj)
        {
            var named = obj.Any(m => m.Value is not null && m.Value.GetValueKind() != JsonValueKind.String);
            return string.Join(", ", obj.Select(m => (m.Key, Shown: DisplayValue(m.Value))).Where(m => m.Shown.Length > 0)
                .Select(m => named ? $"{m.Key} {m.Shown}" : m.Shown));
        }
        return node.ToString();
    }

    public static string Shorten(string value, int max = 60) =>
        value.Length <= max ? value : value[..max].TrimEnd() + "\u2026";

    private static readonly System.Text.Json.JsonSerializerOptions BootstrapJson =
        new(System.Text.Json.JsonSerializerDefaults.Web) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Default };

    public static string BootstrapScript(object payload)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(payload, BootstrapJson);

        if (json.Contains('<')) json = json.Replace("<", "\\u003C", StringComparison.Ordinal);
        return $"\n<script type=\"application/json\" id=\"bootstrap\">{json}</script>\n";
    }

    private static string Class(string? className) =>
        className is null ? "" : $" class=\"{Text(className)}\"";
}
