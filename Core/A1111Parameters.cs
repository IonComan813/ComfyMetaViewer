using System.Text.RegularExpressions;

namespace ComfyMetaViewer.Core;

/// <summary>A1111 / Forge / Fooocus 等写入的 "parameters" 文本。</summary>
public sealed class A1111Parameters
{
    public string Positive { get; init; } = "";
    public string Negative { get; init; } = "";
    public List<KeyValuePair<string, string>> Settings { get; } = new();

    public static bool LooksLike(string text)
        => text.Contains("Steps:", StringComparison.Ordinal) &&
           (text.Contains("Sampler:", StringComparison.Ordinal) || text.Contains("Seed:", StringComparison.Ordinal));

    public static A1111Parameters Parse(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();

        // 最后一行以 "Steps:" 开头的是参数行
        int settingsIdx = lines.FindLastIndex(l => l.TrimStart().StartsWith("Steps:", StringComparison.Ordinal));
        string settingsLine = settingsIdx >= 0 ? lines[settingsIdx] : "";
        var body = settingsIdx >= 0 ? lines.Take(settingsIdx).ToList() : lines;

        int negIdx = body.FindIndex(l => l.StartsWith("Negative prompt:", StringComparison.Ordinal));
        string positive, negative = "";
        if (negIdx >= 0)
        {
            positive = string.Join("\n", body.Take(negIdx));
            negative = string.Join("\n", body.Skip(negIdx)).Substring("Negative prompt:".Length);
        }
        else
        {
            positive = string.Join("\n", body);
        }

        var r = new A1111Parameters { Positive = positive.Trim(), Negative = negative.Trim() };
        // key: value, key: "quoted, value", ...
        foreach (Match m in Regex.Matches(settingsLine, @"\s*([^:,]+):\s*(""(?:\\.|[^\\""])*""|[^,]*)(?:,|$)"))
        {
            var key = m.Groups[1].Value.Trim();
            var val = m.Groups[2].Value.Trim();
            if (val.StartsWith('"') && val.EndsWith('"') && val.Length >= 2) val = val[1..^1].Replace("\\\"", "\"");
            if (key.Length > 0) r.Settings.Add(new(key, val));
        }
        // 参数行之后可能还有其它行（如 Template:），原样保留
        if (settingsIdx >= 0)
            foreach (var extra in lines.Skip(settingsIdx + 1).Where(l => l.Trim().Length > 0))
                r.Settings.Add(new("（附加）", extra.Trim()));
        return r;
    }
}
