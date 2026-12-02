using ComfyMetaViewer.Core;

// 用法：CoreTests <图片> [<期望的输出节点 id>] ...
// 每张图片打印识别结果；给出期望 id 时做断言。
int failures = 0;
for (int i = 0; i < args.Length; i++)
{
    var path = args[i];
    string? expect = i + 1 < args.Length && !File.Exists(args[i + 1]) ? args[++i] : null;

    var r = ImageReport.Load(path);
    Console.WriteLine($"===== {r.FileName}  {r.FormatName}  {r.Width}x{r.Height}");
    Console.WriteLine($"条目 {r.Entries.Count}，文本块 {r.TextChunks.Count}，prompt 来自 {r.PromptSource}，workflow 来自 {r.WorkflowSource}");
    foreach (var w in r.Warnings) Console.WriteLine("  警告: " + w);
    foreach (var e in r.Entries.Where(e => !e.Group.StartsWith("PNG 文本块")))
        Console.WriteLine($"  [{e.Group}] {e.Name} = {Trunc(e.Value, 80)}");

    if (r.Prompt is null) { Console.WriteLine("  (没有 ComfyUI prompt)"); continue; }

    var a = BranchAnalysis.Analyze(r);
    Console.WriteLine("候选输出节点:");
    foreach (var c in a.Detection.Candidates)
        Console.WriteLine($"  {c}  score={c.Score}  {string.Join("；", c.Reasons)}");
    Console.WriteLine($"选中: {a.Selected?.Node.Label}  模糊={a.Detection.Ambiguous}  说明: {a.Detection.Explanation}");
    Console.WriteLine($"分支节点: {string.Join(", ", a.BranchIds.OrderBy(x => x, NodeIdComparer.Instance))}");
    foreach (var t in a.Summary.Positive) Console.WriteLine($"  正向 #{t.NodeId} {t.NodeTitle}: {Trunc(t.Text, 120)}");
    foreach (var t in a.Summary.Negative) Console.WriteLine($"  反向 #{t.NodeId} {t.NodeTitle}: {Trunc(t.Text, 120)}");
    foreach (var t in a.Summary.OtherTexts) Console.WriteLine($"  文本 #{t.NodeId} {t.NodeTitle}: {Trunc(t.Text, 120)}");
    foreach (var row in a.Summary.Rows) Console.WriteLine($"  [{row.Category}] {row.Node} | {row.Name} = {row.Value}");

    if (r.Workflow is not null)
    {
        var wf = WorkflowJson.Filter(r.Workflow, a.BranchIds);
        Console.WriteLine($"workflow 过滤后: 节点 {wf["nodes"]!.AsArray().Count}，连线 {wf["links"]!.AsArray().Count}");
    }

    if (expect is not null)
    {
        bool ok = a.Selected?.Node.Id == expect && !a.Detection.Ambiguous;
        Console.WriteLine(ok ? $"✔ 期望 #{expect}，通过" : $"✘ 期望 #{expect}，实际 #{a.Selected?.Node.Id}");
        if (!ok) failures++;
    }
    Console.WriteLine();
}
return failures;

static string Trunc(string s, int n) => (s.Length <= n ? s : s[..n] + "…").Replace("\n", "⏎");
