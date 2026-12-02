using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ComfyMetaViewer.Core;

/// <summary>ComfyUI API 格式（PNG 里的 "prompt" 字段）中的一个节点。</summary>
public sealed class ComfyNode
{
    public required string Id { get; init; }
    public required string ClassType { get; init; }
    public string? Title { get; init; }
    public required JsonObject Inputs { get; init; }

    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? ClassType : Title!;
    public string Label => $"#{Id} {DisplayTitle}";
}

public readonly record struct ComfyLink(string NodeId, int Slot);

/// <summary>一个可能的输出节点（SaveImage 等），以及它与当前图片的匹配情况。</summary>
public sealed class OutputCandidate
{
    public required ComfyNode Node { get; init; }
    public string? FilenamePrefix { get; init; }
    public (int W, int H)? EstimatedSize { get; init; }
    public int Score { get; set; }
    public List<string> Reasons { get; } = new();

    /// <summary>分支上的开关节点 → 实际生效的输入名。</summary>
    public Dictionary<string, string> Switches { get; init; } = new();
    public List<string> SwitchNotes { get; init; } = new();

    public override string ToString()
    {
        var size = EstimatedSize is { } s ? $"  {s.W}×{s.H}" : "";
        var prefix = FilenamePrefix is null ? "" : $"  [{FilenamePrefix}]";
        return $"{Node.Label}{prefix}{size}";
    }
}

public sealed class OutputDetection
{
    public List<OutputCandidate> Candidates { get; } = new();
    public OutputCandidate? Best { get; set; }
    public bool Ambiguous { get; set; }
    public string Explanation { get; set; } = "";
}

public sealed record PromptText(string NodeId, string NodeTitle, string Field, string Text);

public sealed record ParamRow(string Category, string Node, string Name, string Value);

public sealed class BranchSummary
{
    public List<PromptText> Positive { get; } = new();
    public List<PromptText> Negative { get; } = new();
    /// <summary>无法判断正 / 反向时，分支里找到的其它文本。</summary>
    public List<PromptText> OtherTexts { get; } = new();
    /// <summary>分支中 LoadImage 等节点读入的图片文件名。</summary>
    public List<string> InputImages { get; } = new();
    public List<ParamRow> Rows { get; } = new();

    public bool HasAnyPrompt =>
        Positive.Concat(Negative).Concat(OtherTexts).Any(t => !string.IsNullOrWhiteSpace(t.Text));
}

public sealed class ComfyPrompt
{
    private static readonly string[] OutputClassHints =
        { "SaveImage", "PreviewImage", "Image Save", "SaveAnimated", "SaveWEBM", "SaveVideo", "VHS_VideoCombine" };

    /// <summary>沿着这些输入回溯可以找到"图像 / latent"的来源，用来推算尺寸。</summary>
    private static readonly string[] ImageFlowKeys =
        { "images", "image", "pixels", "samples", "latent_image", "latent", "latents", "latent_samples", "frames" };

    private static readonly HashSet<string> NonImageKeys = new(StringComparer.OrdinalIgnoreCase)
        { "model", "clip", "vae", "positive", "negative", "conditioning", "upscale_model", "mask", "control_net", "clip_vision" };

    private static readonly HashSet<string> TextKeys = new(StringComparer.OrdinalIgnoreCase)
        { "text", "text_g", "text_l", "clip_l", "clip_g", "t5xxl", "prompt", "string", "positive_prompt", "negative_prompt", "wildcard_text", "populated_text" };

    private static readonly string[] ModelFileExt =
        { ".safetensors", ".ckpt", ".pt", ".pth", ".bin", ".gguf", ".sft", ".onnx" };

    private static readonly string[] ImageFileExt =
        { ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".tif", ".tiff", ".exr" };

    private static readonly string[] ScaleKeys =
        { "scale_by", "upscale_by", "upscale_factor", "scale_factor", "scale", "multiplier", "factor" };

    private static readonly Dictionary<string, string> KnownLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["seed"] = "种子 seed",
        ["noise_seed"] = "种子 noise_seed",
        ["steps"] = "步数 steps",
        ["cfg"] = "CFG",
        ["guidance"] = "Guidance",
        ["sampler_name"] = "采样器 sampler_name",
        ["sampler"] = "采样器 sampler",
        ["scheduler"] = "调度器 scheduler",
        ["denoise"] = "降噪 denoise",
        ["start_at_step"] = "起始步 start_at_step",
        ["end_at_step"] = "结束步 end_at_step",
        ["add_noise"] = "加噪 add_noise",
        ["return_with_leftover_noise"] = "保留剩余噪声",
        ["width"] = "宽 width",
        ["height"] = "高 height",
        ["batch_size"] = "批量 batch_size",
        ["scale_by"] = "放大倍数 scale_by",
        ["upscale_method"] = "放大算法 upscale_method",
        ["strength_model"] = "模型强度 strength_model",
        ["strength_clip"] = "CLIP 强度 strength_clip",
        ["filename_prefix"] = "filename_prefix",
    };

    private static readonly HashSet<string> SamplingKeySet = new(StringComparer.OrdinalIgnoreCase)
        { "seed", "noise_seed", "steps", "cfg", "guidance", "sampler_name", "scheduler", "denoise", "start_at_step", "end_at_step", "add_noise" };

    public Dictionary<string, ComfyNode> Nodes { get; } = new();
    public JsonObject Raw { get; }

    private ComfyPrompt(JsonObject raw) => Raw = raw;

    // ================================================================== 解析

    /// <summary>判断一段 JSON 是否是 ComfyUI API prompt（键为节点 id，值含 class_type）。</summary>
    public static bool LooksLikePrompt(JsonNode? node)
        => node is JsonObject o && o.Count > 0 &&
           o.Any(kv => kv.Value is JsonObject n && n["class_type"] is not null);

    public static ComfyPrompt? TryCreate(JsonNode? node)
    {
        if (!LooksLikePrompt(node)) return null;
        var root = (JsonObject)node!;
        var p = new ComfyPrompt(root);
        foreach (var (id, value) in root)
        {
            if (value is not JsonObject n) continue;
            var cls = Json.GetString(n["class_type"]);
            if (cls is null) continue;
            p.Nodes[id] = new ComfyNode
            {
                Id = id,
                ClassType = cls,
                Title = Json.GetString(n["_meta"]?["title"]),
                Inputs = n["inputs"] as JsonObject ?? new JsonObject(),
            };
        }
        return p;
    }

    public static bool TryGetLink(JsonNode? v, out ComfyLink link)
    {
        link = default;
        if (v is JsonArray a && a.Count == 2 && Json.GetString(a[0]) is { } id && Json.GetNumber(a[1]) is { } slot)
        {
            link = new ComfyLink(id, (int)slot);
            return true;
        }
        return false;
    }

    public IEnumerable<ComfyNode> OrderedNodes(IEnumerable<string>? subset = null)
        => (subset ?? Nodes.Keys).Where(Nodes.ContainsKey).Distinct()
            .OrderBy(id => id, NodeIdComparer.Instance).Select(id => Nodes[id]);

    private static IEnumerable<(string Key, ComfyLink Link)> Links(ComfyNode n)
    {
        foreach (var (k, v) in n.Inputs)
            if (TryGetLink(v, out var l)) yield return (k, l);
    }

    // ================================================================== 分支

    /// <summary>
    /// 某个节点及其全部上游节点的 id（也就是这个输出所在的分支）。
    /// 遇到开关节点时，若 <paramref name="switches"/> 指定了生效的输入，只沿那一路回溯。
    /// </summary>
    public HashSet<string> Ancestors(string nodeId, IReadOnlyDictionary<string, string>? switches = null)
    {
        var seen = new HashSet<string>();
        var stack = new Stack<string>();
        stack.Push(nodeId);
        while (stack.Count > 0)
        {
            var id = stack.Pop();
            if (!seen.Add(id) || !Nodes.TryGetValue(id, out var n)) continue;
            string? only = switches is not null && switches.TryGetValue(id, out var k) ? k : null;
            foreach (var (key, link) in Links(n))
                if (only is null || key == only)
                    stack.Push(link.NodeId);
        }
        seen.RemoveWhere(id => !Nodes.ContainsKey(id));
        return seen;
    }

    /// <summary>只保留指定节点的 prompt JSON。</summary>
    public JsonObject Subset(IEnumerable<string> ids)
    {
        var obj = new JsonObject();
        foreach (var n in OrderedNodes(ids))
            obj[n.Id] = Raw[n.Id]?.DeepClone();
        return obj;
    }

    // ================================================================== 开关节点

    private static readonly Regex SwitchClass = new(@"switch|selector|select|chooser|router|toggle", RegexOptions.IgnoreCase);

    /// <summary>有 ≥2 个连线输入、类型名像"开关"的节点。</summary>
    public bool IsSwitch(ComfyNode n, out List<string> linkKeys)
    {
        linkKeys = Links(n).Select(x => x.Key).Where(k => !NonImageKeys.Contains(k) || n.ClassType.Contains("Model", StringComparison.OrdinalIgnoreCase)).ToList();
        return linkKeys.Count >= 2 && SwitchClass.IsMatch(n.ClassType) && !n.Inputs.ContainsKey("seed");
    }

    /// <summary>把分支上开关节点的实际走向确定下来：先看开关自身的选项，再用图片尺寸排除。</summary>
    public Dictionary<string, string> ResolveSwitches(string outputId, int? imageW, int? imageH, List<string> notes)
    {
        var chosen = new Dictionary<string, string>();
        for (int pass = 0; pass < 8; pass++)
        {
            bool changed = false;
            foreach (var n in OrderedNodes(Ancestors(outputId, chosen)).Reverse())
            {
                if (chosen.ContainsKey(n.Id) || !IsSwitch(n, out var keys)) continue;

                if (TrySelectByWidget(n, keys, out var key, out var why))
                {
                    chosen[n.Id] = key;
                    notes.Add($"开关 {n.Label}：{why}，只看「{key}」这一路");
                    changed = true;
                    continue;
                }

                if (imageW is int w && imageH is int h)
                {
                    var ok = keys.Where(k =>
                    {
                        var trial = new Dictionary<string, string>(chosen) { [n.Id] = k };
                        return EstimateSize(outputId, trial) is not { } e || SizeMatches(e, w, h);
                    }).ToList();
                    if (ok.Count == 1 && keys.Count > 1)
                    {
                        chosen[n.Id] = ok[0];
                        notes.Add($"开关 {n.Label}：其它输入推算出的尺寸与图片不符，判断走「{ok[0]}」");
                        changed = true;
                    }
                }
            }
            if (!changed) break;
        }
        return chosen;
    }

    private static readonly (string Zh, string En)[] ModeWords =
    {
        ("自定义", "custom"), ("底图", "base"), ("基础", "base"), ("原图", "original"), ("原始", "original"),
        ("超分", "upscale"), ("放大", "upscale"), ("参考", "reference"), ("遮罩", "mask"), ("蒙版", "mask"),
        ("第一", "1"), ("第二", "2"), ("第三", "3"), ("左", "left"), ("右", "right"), ("真", "true"), ("假", "false"),
    };

    private static readonly HashSet<string> GenericTokens = new(StringComparer.OrdinalIgnoreCase)
        { "image", "images", "img", "input", "in", "latent", "pixels", "the", "any", "value" };

    private static bool TrySelectByWidget(ComfyNode n, List<string> keys, out string key, out string why)
    {
        key = ""; why = "";
        foreach (var (k, v) in n.Inputs)
        {
            if (TryGetLink(v, out _)) continue;

            // 布尔：on_true / on_false
            if (v is JsonValue bv && bv.TryGetValue<bool>(out var b))
            {
                var want = b ? "true" : "false";
                var hit = keys.Where(x => x.Contains(want, StringComparison.OrdinalIgnoreCase)).ToList();
                if (hit.Count == 1) { key = hit[0]; why = $"{k} = {want}"; return true; }
                continue;
            }

            // 数字：select = 2 → input2 / image_2
            if (Json.GetNumber(v) is { } num && Regex.IsMatch(k, "select|index|input|choice|which|slot|option", RegexOptions.IgnoreCase))
            {
                int idx = (int)num;
                var hit = keys.Where(x => Regex.Match(x, @"(\d+)$") is { Success: true } m && int.Parse(m.Groups[1].Value) == idx).ToList();
                if (hit.Count == 1) { key = hit[0]; why = $"{k} = {idx}"; return true; }
                if (idx >= 1 && idx <= keys.Count && keys.All(x => !Regex.IsMatch(x, @"\d$")))
                {
                    key = keys[idx - 1]; why = $"{k} = {idx}（按输入顺序）"; return true;
                }
                continue;
            }

            // 文字：mode = "超分自定义图片" → custom_image
            if (Json.GetString(v) is { Length: > 0 } s && Regex.IsMatch(k, "mode|select|choice|option|switch|branch|source|input|use", RegexOptions.IgnoreCase))
            {
                var norm = s.ToLowerInvariant();
                foreach (var (zh, en) in ModeWords) norm = norm.Replace(zh, " " + en + " ");
                var scored = keys.Select(x => (Key: x, Score: Regex.Split(x.ToLowerInvariant(), @"[_\s\-\.]+")
                        .Where(t => t.Length > 0 && !GenericTokens.Contains(t))
                        .Count(t => norm.Contains(t))))
                    .OrderByDescending(x => x.Score).ToList();
                if (scored.Count > 0 && scored[0].Score > 0 && (scored.Count == 1 || scored[1].Score < scored[0].Score))
                {
                    key = scored[0].Key; why = $"{k} = 「{s}」"; return true;
                }
            }
        }
        return false;
    }

    // ================================================================== 输出节点识别

    public static bool IsOutputClass(string cls)
        => OutputClassHints.Any(h => cls.Contains(h, StringComparison.OrdinalIgnoreCase)) ||
           (cls.Contains("Save", StringComparison.OrdinalIgnoreCase) && !cls.Contains("Load", StringComparison.OrdinalIgnoreCase));

    private static bool SizeMatches((int W, int H) est, int w, int h)
        => Math.Abs(est.W - w) <= Math.Max(16, w / 100) && Math.Abs(est.H - h) <= Math.Max(16, h / 100);

    public OutputDetection DetectOutput(string? fileName, int? imageWidth, int? imageHeight)
    {
        var det = new OutputDetection();
        var referenced = Nodes.Values.SelectMany(Links).Select(x => x.Link.NodeId).ToHashSet();

        var outputs = Nodes.Values.Where(n => IsOutputClass(n.ClassType)).ToList();
        if (outputs.Count == 0)
            outputs = Nodes.Values.Where(n => !referenced.Contains(n.Id)).ToList(); // 退而求其次：图的末端节点

        string? stemBase = null;
        if (!string.IsNullOrEmpty(fileName))
        {
            var stem = Path.GetFileNameWithoutExtension(fileName);
            var m = Regex.Match(stem, @"^(.*?)_(\d{4,})_?$"); // ComfyUI 计数后缀：_00001_
            stemBase = m.Success ? m.Groups[1].Value : stem;
        }

        foreach (var n in OrderedNodes(outputs.Select(o => o.Id)))
        {
            var prefix = Json.GetString(n.Inputs["filename_prefix"]) ?? Json.GetString(n.Inputs["filename"]) ??
                         Json.GetString(n.Inputs["prefix"]);
            var notes = new List<string>();
            var switches = ResolveSwitches(n.Id, imageWidth, imageHeight, notes);
            var c = new OutputCandidate
            {
                Node = n, FilenamePrefix = prefix, EstimatedSize = EstimateSize(n.Id, switches),
                Switches = switches, SwitchNotes = notes,
            };

            if (stemBase is not null && prefix is not null)
            {
                var prefixBase = prefix.Replace('\\', '/').Split('/').Last();
                if (PrefixMatches(prefixBase, stemBase, exact: true))
                {
                    c.Score += 100;
                    c.Reasons.Add($"文件名与 filename_prefix「{prefixBase}」一致");
                }
                else if (PrefixMatches(prefixBase, stemBase, exact: false))
                {
                    c.Score += 60;
                    c.Reasons.Add($"文件名以 filename_prefix「{prefixBase}」开头");
                }
            }

            if (imageWidth is int w && imageHeight is int h && c.EstimatedSize is { } est)
            {
                if (SizeMatches(est, w, h))
                {
                    c.Score += 30;
                    c.Reasons.Add($"推算尺寸 {est.W}×{est.H} 与图片相符");
                }
                else
                {
                    c.Score -= 50;
                    c.Reasons.Add($"推算尺寸 {est.W}×{est.H} 与图片 {w}×{h} 不符");
                }
            }

            if (n.ClassType.Contains("Preview", StringComparison.OrdinalIgnoreCase))
                c.Score -= 5; // 预览图一般不会被保存成文件

            det.Candidates.Add(c);
        }

        var ranked = det.Candidates.OrderByDescending(c => c.Score).ToList();
        det.Best = ranked.FirstOrDefault();
        if (det.Best is null)
        {
            det.Explanation = "工作流中没有找到输出节点，将显示全部节点。";
        }
        else if (ranked.Count == 1)
        {
            det.Explanation = "工作流只有一个输出节点" + (det.Best.Reasons.Count > 0 ? "（" + string.Join("；", det.Best.Reasons) + "）" : "") + "。";
        }
        else
        {
            det.Ambiguous = ranked[1].Score == ranked[0].Score;
            det.Explanation = det.Ambiguous
                ? $"有 {ranked.Count(c => c.Score == ranked[0].Score)} 个输出节点同样符合，无法唯一确定，请在上方手动选择。"
                : string.Join("；", det.Best.Reasons) + "。";
            if (det.Best.Score <= 0 && !det.Ambiguous)
                det.Explanation = "无法从文件名或尺寸判断，请在上方手动选择。";
        }
        if (det.Best is { SwitchNotes.Count: > 0 } b)
            det.Explanation += " " + string.Join("；", b.SwitchNotes) + "。";
        return det;
    }

    private static bool PrefixMatches(string prefixBase, string stemBase, bool exact)
    {
        string pattern;
        if (prefixBase.Contains('%'))
        {
            // %date:yyyy-MM-dd%、%KSampler.seed% 之类的占位符当作通配符
            var parts = Regex.Split(prefixBase, "%[^%]*%").Select(Regex.Escape);
            pattern = string.Join(".*?", parts);
        }
        else
        {
            pattern = Regex.Escape(prefixBase);
        }
        pattern = exact ? $"^{pattern}$" : $"^{pattern}";
        return Regex.IsMatch(stemBase, pattern, RegexOptions.IgnoreCase);
    }

    // ================================================================== 尺寸推算

    /// <summary>沿图像 / latent 链路往上游推算某个节点输出的像素尺寸，推不出来返回 null。</summary>
    public (int W, int H)? EstimateSize(string nodeId, IReadOnlyDictionary<string, string>? switches = null)
        => EstimateSize(nodeId, switches, 0);

    private (int W, int H)? EstimateSize(string nodeId, IReadOnlyDictionary<string, string>? switches, int depth)
    {
        if (depth > 64 || !Nodes.TryGetValue(nodeId, out var n)) return null;
        var inp = n.Inputs;

        double? w = null, h = null;
        foreach (var (k, v) in inp)
        {
            if (k.Equals("width", StringComparison.OrdinalIgnoreCase) || k.EndsWith(".width", StringComparison.OrdinalIgnoreCase)) w ??= Json.GetNumber(v);
            if (k.Equals("height", StringComparison.OrdinalIgnoreCase) || k.EndsWith(".height", StringComparison.OrdinalIgnoreCase)) h ??= Json.GetNumber(v);
        }
        if (w is > 0 && h is > 0) return ((int)w.Value, (int)h.Value);

        // 上游
        (int W, int H)? upstream = null;
        if (switches is not null && switches.TryGetValue(nodeId, out var only))
        {
            if (TryGetLink(inp[only], out var l)) upstream = EstimateSize(l.NodeId, switches, depth + 1);
        }
        else
        {
            bool followed = false;
            foreach (var key in ImageFlowKeys)
                if (TryGetLink(inp[key], out var l)) { upstream = EstimateSize(l.NodeId, switches, depth + 1); followed = true; break; }
            if (!followed)
            {
                // 没有标准的图像输入时（例如开关节点），尝试任意一条非模型连线
                foreach (var (k, l) in Links(n))
                    if (!NonImageKeys.Contains(k) && EstimateSize(l.NodeId, switches, depth + 1) is { } s) { upstream = s; break; }
            }
        }
        if (upstream is not { } up) return null;

        if (w is > 0 && h is not > 0) return ((int)w.Value, (int)Math.Round(up.H * w.Value / up.W));
        if (h is > 0 && w is not > 0) return ((int)Math.Round(up.W * h.Value / up.H), (int)h.Value);

        // 放大倍数：scale_by、resize_type.scale ……
        double? scale = null;
        foreach (var (k, v) in inp)
        {
            if (TryGetLink(v, out _)) continue;
            var last = k.Split('.').Last();
            if (ScaleKeys.Any(s => s.Equals(last, StringComparison.OrdinalIgnoreCase)) && Json.GetNumber(v) is double sc && sc > 0)
            {
                scale = sc; break;
            }
        }
        // 放大模型：4x-UltraSharp 之类
        if (scale is null && TryGetLink(inp["upscale_model"], out var um) && Nodes.TryGetValue(um.NodeId, out var umNode) &&
            Json.GetString(umNode.Inputs["model_name"]) is { } modelName &&
            Regex.Match(modelName, @"(?:^|[^\d])(\d)x|x(\d)(?:[^\d]|$)", RegexOptions.IgnoreCase) is { Success: true } mm)
        {
            scale = double.Parse(mm.Groups[1].Success ? mm.Groups[1].Value : mm.Groups[2].Value);
        }
        // 按总像素缩放
        if (scale is null && Json.GetNumber(inp["megapixels"]) is double mp && mp > 0)
            scale = Math.Sqrt(mp * 1024 * 1024 / (up.W * (double)up.H));

        if (scale is > 0) return ((int)Math.Round(up.W * scale.Value), (int)Math.Round(up.H * scale.Value));
        return up;
    }

    // ================================================================== 摘要

    private enum Polarity { Positive, Negative }

    private sealed class TextCollector
    {
        public readonly List<PromptText> Positive = new();
        public readonly List<PromptText> Negative = new();
        public readonly HashSet<string> SeenPos = new();
        public readonly HashSet<string> SeenNeg = new();
        public readonly HashSet<string> TextNodes = new();
    }

    public BranchSummary Summarize(HashSet<string> branch, OutputCandidate? output)
    {
        var s = new BranchSummary();
        var ordered = OrderedNodes(branch).ToList();

        // 1. 提示词：从采样器（或 Guider、NegPiP 之类）的 positive / negative 输入往上游追溯
        var tc = new TextCollector();
        foreach (var n in ordered)
        {
            if (!IsConditioningConsumer(n)) continue;
            foreach (var (key, l) in Links(n))
            {
                var k = key.ToLowerInvariant();
                if (k == "positive" || k == "conditioning" || k.StartsWith("positive"))
                    CollectTexts(l.NodeId, Polarity.Positive, tc, branch, new HashSet<string>());
                else if (k == "negative" || k.StartsWith("negative"))
                    CollectTexts(l.NodeId, Polarity.Negative, tc, branch, new HashSet<string>());
            }
        }
        s.Positive.AddRange(tc.Positive);
        s.Negative.AddRange(tc.Negative);
        if (s.Positive.Count == 0 && s.Negative.Count == 0)
        {
            // 找不到采样器时：分支里所有文本节点都列出来
            foreach (var n in ordered)
                foreach (var (key, v) in n.Inputs)
                    if (IsTextField(n, key) && Json.GetString(v) is { } t && t.Trim().Length > 0)
                    {
                        s.OtherTexts.Add(new PromptText(n.Id, n.DisplayTitle, key, t));
                        tc.TextNodes.Add($"{n.Id}/{key}");
                    }
        }

        // 2. 每个节点的全部参数（连线除外），按类别归组
        var buckets = new Dictionary<string, List<ParamRow>>();
        string[] order = { "模型", "采样", "尺寸 / 放大", "输入图片", "其它", "输出" };
        foreach (var c in order) buckets[c] = new List<ParamRow>();

        foreach (var n in ordered)
        {
            var cat = Classify(n, output);
            foreach (var (key, v) in n.Inputs)
            {
                if (TryGetLink(v, out _)) continue;
                if (tc.TextNodes.Contains($"{n.Id}/{key}")) continue; // 已经显示在提示词框里
                var label = KnownLabels.TryGetValue(key, out var lb) ? lb : key;
                var value = Json.Display(v);
                if (IsTextField(n, key) && value.Length == 0) value = "（空）";
                buckets[cat].Add(new ParamRow(cat, n.Label, label, value));
            }
            if (cat == "输入图片" && Json.GetString(n.Inputs["image"]) is { } img) s.InputImages.Add(img);
        }

        if (output is not null)
        {
            buckets["输出"].Insert(0, new ParamRow("输出", output.Node.Label, "节点类型", output.Node.ClassType));
            if (output.EstimatedSize is { } est)
                buckets["输出"].Add(new ParamRow("输出", output.Node.Label, "推算输出尺寸", $"{est.W} × {est.H}"));
        }

        foreach (var c in order) s.Rows.AddRange(buckets[c]);

        if (output is not null)
            foreach (var note in output.SwitchNotes)
                s.Rows.Add(new ParamRow("分支", "", "开关", note));
        s.Rows.Add(new ParamRow("分支", "", "节点数", $"{branch.Count} / {Nodes.Count}"));
        return s;
    }

    private string Classify(ComfyNode n, OutputCandidate? output)
    {
        if (output is not null && n.Id == output.Node.Id) return "输出";
        if (IsOutputClass(n.ClassType)) return "输出";

        var cls = n.ClassType;
        if (cls.Contains("LoadImage", StringComparison.OrdinalIgnoreCase) ||
            n.Inputs.Any(kv => kv.Key.Equals("image", StringComparison.OrdinalIgnoreCase) &&
                               Json.GetString(kv.Value) is { } f && ImageFileExt.Any(e => f.EndsWith(e, StringComparison.OrdinalIgnoreCase))))
            return "输入图片";

        if (n.Inputs.Any(kv => Json.GetString(kv.Value) is { } str &&
                               (kv.Key.EndsWith("_name", StringComparison.OrdinalIgnoreCase) && !kv.Key.Equals("sampler_name", StringComparison.OrdinalIgnoreCase) ||
                                ModelFileExt.Any(e => str.EndsWith(e, StringComparison.OrdinalIgnoreCase)))))
            return "模型";

        if (n.Inputs.Any(kv => SamplingKeySet.Contains(kv.Key)) ||
            Regex.IsMatch(cls, "Sampler|Scheduler|Guider|Noise|Sigma", RegexOptions.IgnoreCase))
            return "采样";

        if (n.Inputs.Any(kv => !TryGetLink(kv.Value, out _) &&
                               (kv.Key is "width" or "height" || ScaleKeys.Contains(kv.Key.Split('.').Last()) ||
                                kv.Key.Contains("upscale", StringComparison.OrdinalIgnoreCase) || kv.Key.Contains("resize", StringComparison.OrdinalIgnoreCase))) ||
            Regex.IsMatch(cls, "EmptyLatent|Upscale|Scale|Resize|Resolution", RegexOptions.IgnoreCase))
            return "尺寸 / 放大";

        return "其它";
    }

    /// <summary>这个节点会"吃"条件（采样器、Guider、NegPiP 这类）。</summary>
    private static bool IsConditioningConsumer(ComfyNode n)
        => Regex.IsMatch(n.ClassType, "Sampler|Guider", RegexOptions.IgnoreCase) ||
           n.Inputs.ContainsKey("negative") || n.Inputs.ContainsKey("positive");

    private static bool IsTextField(ComfyNode n, string key)
        => TextKeys.Contains(key) ||
           (key.Equals("value", StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(n.ClassType, "String|Text|Prompt|Primitive", RegexOptions.IgnoreCase));

    /// <summary>
    /// 从某个条件节点向上游收集提示词。
    /// 同时有 positive / negative 输入的中间节点（ControlNetApply、NegPiP 等）：
    /// 沿当前极性那一路继续追，另一路记到相反的列表里。
    /// </summary>
    private void CollectTexts(string nodeId, Polarity pol, TextCollector tc, HashSet<string> branch, HashSet<string> visited)
    {
        if (!branch.Contains(nodeId) || !visited.Add($"{nodeId}/{pol}") || !Nodes.TryGetValue(nodeId, out var n)) return;

        var list = pol == Polarity.Positive ? tc.Positive : tc.Negative;
        var seen = pol == Polarity.Positive ? tc.SeenPos : tc.SeenNeg;

        foreach (var (key, v) in n.Inputs)
        {
            if (!IsTextField(n, key)) continue;
            string? text = Json.GetString(v);
            string sourceNode = n.Id;
            if (text is null && TryGetLink(v, out var l))
            {
                text = ResolveString(l.NodeId, 0, out var src, out var srcKey);
                if (src is not null) { sourceNode = src; tc.TextNodes.Add($"{src}/{srcKey}"); }
            }
            if (text is null) continue;
            tc.TextNodes.Add($"{n.Id}/{key}");
            if (seen.Add($"{n.Id}/{key}"))
                list.Add(new PromptText(n.Id, Nodes[sourceNode].DisplayTitle, key, text));
        }

        var links = Links(n).ToList();
        bool hasPos = links.Any(x => x.Key.Equals("positive", StringComparison.OrdinalIgnoreCase));
        bool hasNeg = links.Any(x => x.Key.Equals("negative", StringComparison.OrdinalIgnoreCase));
        foreach (var (key, l) in links)
        {
            var k = key.ToLowerInvariant();
            if (hasPos && hasNeg && (k == "positive" || k == "negative"))
            {
                var p = k == "positive" ? Polarity.Positive : Polarity.Negative;
                CollectTexts(l.NodeId, p, tc, branch, visited);
                continue;
            }
            if (k.Contains("cond") || k is "positive" or "negative" or "guider" || IsTextField(n, key))
                CollectTexts(l.NodeId, pol, tc, branch, visited);
        }
    }

    /// <summary>文本输入接的是 Primitive / String 节点时，取出它的字符串。</summary>
    private string? ResolveString(string nodeId, int depth, out string? sourceNodeId, out string? sourceKey)
    {
        sourceNodeId = null;
        sourceKey = null;
        if (depth > 16 || !Nodes.TryGetValue(nodeId, out var n)) return null;
        foreach (var key in new[] { "value", "string", "text", "String", "Text", "prompt" })
        {
            var v = n.Inputs[key];
            if (Json.GetString(v) is { } s) { sourceNodeId = n.Id; sourceKey = key; return s; }
            if (TryGetLink(v, out var l)) return ResolveString(l.NodeId, depth + 1, out sourceNodeId, out sourceKey);
        }
        // 文本拼接节点之类：把所有字符串输入拼起来
        var parts = new List<string>();
        foreach (var (_, v) in n.Inputs)
        {
            if (Json.GetString(v) is { Length: > 0 } s) parts.Add(s);
            else if (TryGetLink(v, out var l2) && ResolveString(l2.NodeId, depth + 1, out _, out _) is { Length: > 0 } s2) parts.Add(s2);
        }
        if (parts.Count == 0) return null;
        sourceNodeId = n.Id;
        return string.Join(" ", parts);
    }
}

/// <summary>按数字顺序比较节点 id（支持子图的 "12:5" 形式）。</summary>
public sealed class NodeIdComparer : IComparer<string>
{
    public static readonly NodeIdComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        if (x is null || y is null) return string.Compare(x, y, StringComparison.Ordinal);
        var a = x.Split(':'); var b = y.Split(':');
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            int c = long.TryParse(a[i], out var na) && long.TryParse(b[i], out var nb)
                ? na.CompareTo(nb)
                : string.Compare(a[i], b[i], StringComparison.Ordinal);
            if (c != 0) return c;
        }
        return a.Length.CompareTo(b.Length);
    }
}
