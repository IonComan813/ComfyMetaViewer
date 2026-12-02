using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MetadataExtractor;
using MetadataExtractor.Formats.Png;
using MDDirectory = MetadataExtractor.Directory;

namespace ComfyMetaViewer.Core;

public sealed record MetaEntry(string Group, string Name, string Value);

/// <summary>一张图片的全部元数据，以及从中识别出的生成信息。</summary>
public sealed class ImageReport
{
    public required string FilePath { get; init; }
    public string FileName => Path.GetFileName(FilePath);
    public long FileSize { get; init; }
    public DateTime Modified { get; init; }
    public string? FormatName { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }

    /// <summary>全部元数据条目（EXIF、XMP、ICC、PNG 文本块……）。</summary>
    public List<MetaEntry> Entries { get; } = new();
    public List<PngTextChunk> TextChunks { get; } = new();
    public List<string> Warnings { get; } = new();

    public ComfyPrompt? Prompt { get; set; }
    public string? PromptSource { get; set; }
    public JsonObject? Workflow { get; set; }
    public string? WorkflowSource { get; set; }
    public A1111Parameters? A1111 { get; set; }
    public string? A1111Source { get; set; }

    public bool HasGenerationInfo => Prompt is not null || Workflow is not null || A1111 is not null;

    // ------------------------------------------------------------------

    public static ImageReport Load(string path)
    {
        var fi = new FileInfo(path);
        var r = new ImageReport { FilePath = fi.FullName, FileSize = fi.Length, Modified = fi.LastWriteTime };

        r.Entries.Add(new("文件", "文件名", fi.Name));
        r.Entries.Add(new("文件", "路径", fi.FullName));
        r.Entries.Add(new("文件", "大小", $"{FormatBytes(fi.Length)}（{fi.Length:N0} 字节）"));
        r.Entries.Add(new("文件", "修改时间", fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss")));

        // 1. PNG 文本块（自己解析，保证拿到完整原文）
        if (PngTextReader.IsPng(path))
        {
            try
            {
                r.TextChunks.AddRange(PngTextReader.Read(path, r.Warnings));
            }
            catch (Exception ex)
            {
                r.Warnings.Add("读取 PNG 文本块失败：" + ex.Message);
            }
        }

        // 2. 其它所有元数据（EXIF / XMP / IPTC / ICC / 文件头……）
        var candidates = new List<(string Source, string Key, string Text)>();
        foreach (var c in r.TextChunks)
            candidates.Add(($"PNG {c.ChunkType}「{c.Keyword}」", c.Keyword, c.Text));

        IReadOnlyList<MDDirectory> dirs = Array.Empty<MDDirectory>();
        try
        {
            dirs = ImageMetadataReader.ReadMetadata(path);
        }
        catch (Exception ex)
        {
            r.Warnings.Add("MetadataExtractor 读取失败：" + ex.Message);
        }

        var technical = new List<MetaEntry>();
        foreach (var dir in dirs)
        {
            // PNG 文本块已经自己读过了，这里跳过避免重复
            if (dir is PngDirectory && dir.Name is "PNG-tEXt" or "PNG-iTXt" or "PNG-zTXt") continue;
            // 文件名/大小/时间已经在「文件」分组里了
            if (dir.Name == "File") continue;

            foreach (var tag in dir.Tags)
            {
                string value = tag.Description ?? dir.GetObject(tag.Type)?.ToString() ?? "";
                technical.Add(new(dir.Name, tag.Name, value));
                if (value.Length > 20) candidates.Add(($"{dir.Name}「{tag.Name}」", tag.Name, value));

                if (dir.Name == "File Type" && tag.Name == "Detected File Type Long Name") r.FormatName ??= value;
                if (dir.Name == "File Type" && tag.Name == "Detected File Type Name") r.FormatName ??= value;
            }
            foreach (var err in dir.Errors) r.Warnings.Add($"{dir.Name}：{err}");

            if (r.Width is null &&
                dir.Tags.Any(t => t.Name == "Image Width") && dir.Tags.Any(t => t.Name == "Image Height"))
            {
                var wt = dir.Tags.First(t => t.Name == "Image Width").Type;
                var ht = dir.Tags.First(t => t.Name == "Image Height").Type;
                if (dir.TryGetInt32(wt, out var w) && dir.TryGetInt32(ht, out var h)) { r.Width = w; r.Height = h; }
            }
        }
        if (r.Width is null)
        {
            // 兜底：任何目录里的 Image Width / Image Height
            foreach (var dir in dirs)
            {
                var wt = dir.Tags.FirstOrDefault(t => t.Name.EndsWith("Image Width"));
                var ht = dir.Tags.FirstOrDefault(t => t.Name.EndsWith("Image Height"));
                if (wt is not null && ht is not null && dir.TryGetInt32(wt.Type, out var w) && dir.TryGetInt32(ht.Type, out var h))
                {
                    r.Width = w; r.Height = h; break;
                }
            }
        }

        if (r.FormatName is not null) r.Entries.Add(new("文件", "格式", r.FormatName));
        if (r.Width is not null) r.Entries.Add(new("文件", "尺寸", $"{r.Width} × {r.Height}"));
        foreach (var c in r.TextChunks)
            r.Entries.Add(new($"PNG 文本块 ({c.ChunkType})", c.Keyword, c.Text));
        r.Entries.AddRange(technical);

        // 3. 识别生成信息
        DetectGenerationInfo(r, candidates);
        return r;
    }

    private static readonly Regex KeyPrefix = new(@"^\s*(prompt|workflow|parameters)\s*:\s*", RegexOptions.IgnoreCase);

    private static void DetectGenerationInfo(ImageReport r, List<(string Source, string Key, string Text)> candidates)
    {
        // 名为 prompt / workflow 的字段优先
        var ordered = candidates
            .OrderBy(c => c.Key.Equals("prompt", StringComparison.OrdinalIgnoreCase) ? 0
                        : c.Key.Equals("workflow", StringComparison.OrdinalIgnoreCase) ? 1
                        : c.Key.Equals("parameters", StringComparison.OrdinalIgnoreCase) ? 2 : 3)
            .ToList();

        foreach (var (source, _, text) in ordered)
        {
            var t = text.Trim().TrimEnd('\0');
            var stripped = KeyPrefix.Replace(t, "", 1);
            if (stripped.StartsWith('{'))
            {
                var node = Json.TryParse(stripped);
                if (r.Prompt is null && ComfyPrompt.TryCreate(node) is { } p)
                {
                    r.Prompt = p;
                    r.PromptSource = source;
                    continue;
                }
                if (r.Workflow is null && WorkflowJson.LooksLikeWorkflow(node))
                {
                    r.Workflow = (JsonObject)node!;
                    r.WorkflowSource = source;
                    continue;
                }
            }
            if (r.A1111 is null && A1111Parameters.LooksLike(t))
            {
                r.A1111 = A1111Parameters.Parse(t);
                r.A1111Source = source;
            }
        }
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB" };
        double v = bytes; int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return $"{v:0.##} {units[i]}";
    }
}

/// <summary>选定一个输出节点后，对应分支的全部信息。</summary>
public sealed class BranchAnalysis
{
    public required OutputDetection Detection { get; init; }
    public OutputCandidate? Selected { get; init; }
    public required HashSet<string> BranchIds { get; init; }
    public required BranchSummary Summary { get; init; }

    public static BranchAnalysis Analyze(ImageReport report, OutputCandidate? manual = null, OutputDetection? detection = null)
    {
        var p = report.Prompt ?? throw new InvalidOperationException("图片中没有 ComfyUI prompt。");
        detection ??= p.DetectOutput(report.FileName, report.Width, report.Height);
        var selected = manual ?? detection.Best;
        var ids = selected is null ? p.Nodes.Keys.ToHashSet() : p.Ancestors(selected.Node.Id, selected.Switches);
        return new BranchAnalysis
        {
            Detection = detection,
            Selected = selected,
            BranchIds = ids,
            Summary = p.Summarize(ids, selected),
        };
    }
}
