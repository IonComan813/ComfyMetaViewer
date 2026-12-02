using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ComfyMetaViewer.Core;

/// <summary>JSON 小工具：统一的序列化选项、取值与格式化。</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static JsonNode? TryParse(string text)
    {
        try
        {
            return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
        }
        catch
        {
            return null;
        }
    }

    /// <summary>把任意 JSON 值转成适合在表格中显示的文本（字符串不带引号）。</summary>
    public static string Display(JsonNode? v)
    {
        if (v is null) return "null";
        if (v is JsonValue jv)
        {
            if (jv.TryGetValue<string>(out var s)) return s;
            if (jv.TryGetValue<bool>(out var b)) return b ? "true" : "false";
        }
        return v.ToJsonString(Compact);
    }

    public static string? GetString(JsonNode? v)
        => v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : null;

    public static double? GetNumber(JsonNode? v)
    {
        if (v is not JsonValue jv) return null;
        if (jv.TryGetValue<double>(out var d)) return d;
        if (jv.TryGetValue<long>(out var l)) return l;
        if (jv.TryGetValue<int>(out var i)) return i;
        if (jv.TryGetValue<string>(out var s) && double.TryParse(s, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var p)) return p;
        return null;
    }

    /// <summary>如果文本是 JSON，返回缩进后的版本；否则原样返回。</summary>
    public static string PrettyIfJson(string text)
    {
        var t = text.TrimStart();
        if (t.Length == 0 || (t[0] != '{' && t[0] != '[')) return text;
        var node = TryParse(text);
        return node is null ? text : node.ToJsonString(Pretty);
    }
}
