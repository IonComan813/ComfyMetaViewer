using System.Reflection;
using System.Text;
using ComfyMetaViewer.Core;

namespace ComfyMetaViewer;

internal sealed class MainForm : Form
{
    private const string AppTitle = "ComfyUI 图片元数据查看器";

    internal static readonly Lazy<Icon?> AppIcon = new(() =>
    {
        using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("app.ico");
        return stream is null ? null : new Icon(stream);
    });
    private const int CellPreviewLength = 400;

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".tif", ".tiff", ".avif", ".heic", ".heif" };

    private static readonly Color ShadeA = Color.White;
    private static readonly Color ShadeB = Color.FromArgb(244, 246, 250);
    private static readonly Color LinkColor = Color.FromArgb(70, 100, 150);
    private static readonly Color WarnColor = Color.FromArgb(190, 90, 0);

    // ---------------------------------------------------------------- 状态
    private ImageReport? _report;
    private OutputDetection? _detection;
    private HashSet<string>? _branchIds;
    private BranchSummary? _summary;
    private bool _suppressOutputEvent;

    // ---------------------------------------------------------------- 控件
    private readonly ToolStripComboBox _cboOutput = new() { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false };
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly SplitContainer _split = new() { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, FixedPanel = FixedPanel.Panel1 };
    private readonly PictureBox _preview = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.FromArgb(38, 38, 40) };
    private readonly Label _previewCaption = new()
    {
        Dock = DockStyle.Bottom, Height = Dpi.S(58), TextAlign = ContentAlignment.MiddleCenter,
        BackColor = Color.FromArgb(38, 38, 40), ForeColor = Color.Gainsboro, Text = "拖入图片，或点击「打开」",
    };

    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly TabPage _tabSummary = new("生成参数");
    private readonly TabPage _tabNodes = new("分支节点");
    private readonly TabPage _tabAll = new("全部元数据");
    private readonly TabPage _tabRaw = new("原始 JSON");

    private readonly Label _lblPositive = HeaderLabel("正向提示词");
    private readonly Label _lblNegative = HeaderLabel("反向提示词");
    private readonly TextBox _txtPositive = PromptBox();
    private readonly TextBox _txtNegative = PromptBox();
    private readonly DataGridView _gridSummary;
    private readonly DataGridView _gridNodes;
    private readonly DataGridView _gridAll;
    private readonly TextBox _txtFilter = new() { Dock = DockStyle.Fill, PlaceholderText = "筛选（分组 / 标签 / 值）…" };
    private readonly ComboBox _cboRaw = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = Dpi.S(320) };
    private readonly TextBox _txtRaw = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
        Font = new Font("Consolas", 9.75F), BackColor = SystemColors.Window,
    };

    public MainForm(string? initialFile)
    {
        Text = AppTitle;
        Icon = AppIcon.Value;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = Dpi.S(new Size(1320, 840));
        MinimumSize = Dpi.S(new Size(900, 600));
        KeyPreview = true;

        _gridSummary = CreateGrid(("类别", 64, false), ("节点", 230, false), ("参数", 150, false), ("值", 0, true));
        _gridNodes = CreateGrid(("节点", 250, false), ("类型", 190, false), ("输入", 150, false), ("值", 0, true));
        _gridAll = CreateGrid(("分组", 170, false), ("标签", 210, false), ("值", 0, true));
        foreach (DataGridViewColumn c in _gridAll.Columns) c.SortMode = DataGridViewColumnSortMode.Automatic;

        BuildToolbar();
        BuildSummaryTab();
        BuildNodesTab();
        BuildAllTab();
        BuildRawTab();

        _tabs.TabPages.AddRange(new[] { _tabSummary, _tabNodes, _tabAll, _tabRaw });
        _split.Panel1.Controls.Add(_preview);
        _split.Panel1.Controls.Add(_previewCaption);
        _split.Panel2.Controls.Add(_tabs);
        Controls.Add(_split);

        var statusStrip = new StatusStrip();
        statusStrip.Items.Add(_status);
        Controls.Add(statusStrip);
        _split.BringToFront(); // 填充区最后停靠，避免被工具栏 / 状态栏盖住

        EnableDrop(this);
        Load += (_, _) =>
        {
            _split.Panel1MinSize = Dpi.S(180);
            _split.SplitterDistance = Dpi.S(360);
            if (initialFile is not null) LoadFile(initialFile);
        };
        FormClosed += (_, _) => _preview.Image?.Dispose();
    }

    // ================================================================ 界面搭建

    private void BuildToolbar()
    {
        var bar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 2, 6, 2), ImageScalingSize = new Size(16, 16) };

        var btnOpen = new ToolStripButton("打开…") { ToolTipText = "打开图片 (Ctrl+O)" };
        btnOpen.Click += (_, _) => OpenWithDialog();
        var btnPrev = new ToolStripButton("◀ 上一张") { ToolTipText = "同文件夹上一张 (Alt+←)" };
        btnPrev.Click += (_, _) => Navigate(-1);
        var btnNext = new ToolStripButton("下一张 ▶") { ToolTipText = "同文件夹下一张 (Alt+→)" };
        btnNext.Click += (_, _) => Navigate(+1);
        var btnReload = new ToolStripButton("重新载入") { ToolTipText = "重新读取当前文件 (F5)" };
        btnReload.Click += (_, _) => { if (_report is not null) LoadFile(_report.FilePath); };

        _cboOutput.Width = Dpi.S(480);
        _cboOutput.DropDownWidth = Dpi.S(640);
        _cboOutput.ToolTipText = "这张图片是由哪个输出节点保存的。只显示该节点上游的分支。";
        _cboOutput.SelectedIndexChanged += (_, _) => { if (!_suppressOutputEvent) ApplyBranch(); };

        var btnExport = new ToolStripDropDownButton("导出本分支");
        btnExport.DropDownItems.Add("prompt（API 格式）JSON…", null, (_, _) => ExportJson(workflow: false));
        btnExport.DropDownItems.Add("workflow JSON（可拖回 ComfyUI）…", null, (_, _) => ExportJson(workflow: true));
        btnExport.DropDownItems.Add(new ToolStripSeparator());
        btnExport.DropDownItems.Add("复制参数摘要（文本）", null, (_, _) => Clip.Set(BuildSummaryText()));

        bar.Items.AddRange(new ToolStripItem[]
        {
            btnOpen, btnPrev, btnNext, btnReload, new ToolStripSeparator(),
            new ToolStripLabel("输出节点："), _cboOutput, new ToolStripSeparator(), btnExport,
        });
        Controls.Add(bar);
    }

    private void BuildSummaryTab()
    {
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(8, 4, 8, 8) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 14));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 48));

        table.Controls.Add(Header(_lblPositive, () => _txtPositive.Text), 0, 0);
        table.Controls.Add(_txtPositive, 0, 1);
        table.Controls.Add(Header(_lblNegative, () => _txtNegative.Text), 0, 2);
        table.Controls.Add(_txtNegative, 0, 3);
        table.Controls.Add(Header(HeaderLabel("参数"), BuildSummaryText), 0, 4);
        table.Controls.Add(_gridSummary, 0, 5);
        _tabSummary.Controls.Add(table);
    }

    private void BuildNodesTab()
    {
        var hint = new Label
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 6, 8, 6), ForeColor = SystemColors.GrayText,
            Text = "只列出所选输出节点及其上游节点。「→」表示连到另一个节点的输出。双击单元格查看全文。",
        };
        _tabNodes.Controls.Add(_gridNodes);
        _tabNodes.Controls.Add(hint);
    }

    private void BuildAllTab()
    {
        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Padding = new Padding(6, 4, 6, 2) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var lblCount = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(8, 6, 0, 0), Name = "count" };
        top.Controls.Add(_txtFilter, 0, 0);
        top.Controls.Add(lblCount, 1, 0);
        _txtFilter.TextChanged += (_, _) => FillAllMetadata();
        _tabAll.Controls.Add(_gridAll);
        _tabAll.Controls.Add(top);
    }

    private void BuildRawTab()
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 4, 6, 2), WrapContents = false };
        var btnCopy = new Button { Text = "复制", AutoSize = true };
        btnCopy.Click += (_, _) => Clip.Set(_txtRaw.Text);
        var btnSave = new Button { Text = "另存为…", AutoSize = true };
        btnSave.Click += (_, _) => SaveText(_txtRaw.Text, (_cboRaw.SelectedItem as RawItem)?.FileHint ?? "metadata");
        var chkWrap = new CheckBox { Text = "自动换行", AutoSize = true, Margin = new Padding(12, 7, 3, 3) };
        chkWrap.CheckedChanged += (_, _) => _txtRaw.WordWrap = chkWrap.Checked;
        bar.Controls.AddRange(new Control[] { _cboRaw, btnCopy, btnSave, chkWrap });
        _cboRaw.SelectedIndexChanged += (_, _) => ShowRaw();
        _tabRaw.Controls.Add(_txtRaw);
        _tabRaw.Controls.Add(bar);
    }

    // ================================================================ 载入

    private void OpenWithDialog()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "打开图片",
            Filter = "图片|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp;*.tif;*.tiff;*.avif;*.heic|所有文件|*.*",
        };
        if (_report is not null) dlg.InitialDirectory = Path.GetDirectoryName(_report.FilePath);
        if (dlg.ShowDialog(this) == DialogResult.OK) LoadFile(dlg.FileName);
    }

    private void Navigate(int delta)
    {
        if (_report is null) return;
        var dir = Path.GetDirectoryName(_report.FilePath);
        if (dir is null || !Directory.Exists(dir)) return;
        var files = Directory.EnumerateFiles(dir)
            .Where(f => ImageExtensions.Contains(Path.GetExtension(f)))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
        int i = files.FindIndex(f => string.Equals(f, _report.FilePath, StringComparison.OrdinalIgnoreCase));
        int next = i + delta;
        if (next >= 0 && next < files.Count) LoadFile(files[next]);
        else SetStatus(delta < 0 ? "已经是第一张。" : "已经是最后一张。", false);
    }

    private void LoadFile(string path)
    {
        ImageReport report;
        try
        {
            UseWaitCursor = true;
            Cursor.Current = Cursors.WaitCursor;
            report = ImageReport.Load(path);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"无法读取文件：\n{path}\n\n{ex.Message}", AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        finally
        {
            UseWaitCursor = false;
        }

        _report = report;
        Text = $"{report.FileName} - {AppTitle}";
        LoadPreview(report);
        FillAllMetadata();
        SetupOutputCombo();
    }

    private void LoadPreview(ImageReport r)
    {
        var old = _preview.Image;
        _preview.Image = null;
        old?.Dispose();

        string sizeText = r.Width is not null ? $"{r.Width} × {r.Height}  ·  " : "";
        string caption = $"{r.FileName}\n{sizeText}{ImageReport.FormatBytes(r.FileSize)}";
        try
        {
            using var ms = new MemoryStream(File.ReadAllBytes(r.FilePath));
            using var img = Image.FromStream(ms);
            _preview.Image = new Bitmap(img); // 复制一份，避免锁住文件
        }
        catch
        {
            caption += "\n（此格式无法预览）";
        }
        _previewCaption.Text = caption;
    }

    // ================================================================ 输出节点 / 分支

    private sealed class OutputItem
    {
        public OutputCandidate? Candidate { get; init; }
        public bool IsAll { get; init; }
        public required string Text { get; init; }
        public override string ToString() => Text;
    }

    private void SetupOutputCombo()
    {
        _suppressOutputEvent = true;
        _cboOutput.Items.Clear();
        _detection = null;

        if (_report?.Prompt is { } p)
        {
            _detection = p.DetectOutput(_report.FileName, _report.Width, _report.Height);
            OutputItem? select = null;
            foreach (var c in _detection.Candidates)
            {
                bool isBest = c == _detection.Best && !_detection.Ambiguous;
                var item = new OutputItem { Candidate = c, Text = (isBest ? "★ " : "　 ") + c + (isBest ? "  （自动识别）" : "") };
                _cboOutput.Items.Add(item);
                if (c == _detection.Best) select = item;
            }
            var all = new OutputItem { IsAll = true, Text = "　 全部节点（不按分支过滤）" };
            _cboOutput.Items.Add(all);
            _cboOutput.SelectedItem = select ?? all;
            _cboOutput.Enabled = true;
        }
        else
        {
            _cboOutput.Items.Add(new OutputItem { Text = _report?.A1111 is not null ? "（A1111 / Forge 图片，无工作流）" : "（无 ComfyUI 工作流）" });
            _cboOutput.SelectedIndex = 0;
            _cboOutput.Enabled = false;
        }
        _suppressOutputEvent = false;
        ApplyBranch();
    }

    private void ApplyBranch()
    {
        _branchIds = null;
        _summary = null;
        var r = _report;
        if (r is null) return;

        if (r.Prompt is { } p && _cboOutput.SelectedItem is OutputItem item)
        {
            if (item.IsAll || item.Candidate is null)
            {
                _branchIds = p.Nodes.Keys.ToHashSet();
                _summary = p.Summarize(_branchIds, null);
                SetStatus("显示全部节点，没有按分支过滤。", false);
            }
            else
            {
                _branchIds = p.Ancestors(item.Candidate.Node.Id, item.Candidate.Switches);
                _summary = p.Summarize(_branchIds, item.Candidate);
                if (item.Candidate == _detection?.Best)
                    SetStatus((_detection.Ambiguous ? "⚠ " : "自动识别：") + _detection.Explanation, _detection.Ambiguous || item.Candidate.Score <= 0);
                else
                    SetStatus($"手动选择：{item.Candidate.Node.Label}" +
                              (item.Candidate.Reasons.Count > 0 ? $"（{string.Join("；", item.Candidate.Reasons)}）" : ""), false);
            }
            FillSummaryComfy(p, _summary);
            FillNodes(p, _branchIds);
        }
        else if (r.A1111 is { } a)
        {
            FillSummaryA1111(a, r.A1111Source);
            FillNodes(null, null);
            SetStatus($"A1111 / Forge 生成参数（来自 {r.A1111Source}）。", false);
        }
        else
        {
            ClearSummary();
            FillNodes(null, null);
            SetStatus(r.Workflow is not null
                ? "只找到 workflow，没有 prompt，无法判断分支；可在「原始 JSON」中查看。"
                : "没有找到生成信息，其它元数据见「全部元数据」。", r.Workflow is null);
        }

        FillRawOptions();
    }

    // ================================================================ 填充：生成参数

    private void FillSummaryComfy(ComfyPrompt p, BranchSummary s)
    {
        var pos = s.Positive.Count > 0 ? s.Positive : s.OtherTexts;
        _lblPositive.Text = s.Positive.Count > 0 || s.OtherTexts.Count == 0 ? "正向提示词" : "提示词（未能区分正 / 反向）";
        if (pos.Count == 1) _lblPositive.Text += $"　·　#{pos[0].NodeId} {pos[0].NodeTitle}";
        if (s.Negative.Count == 1) _lblNegative.Text = $"反向提示词　·　#{s.Negative[0].NodeId} {s.Negative[0].NodeTitle}";
        else _lblNegative.Text = "反向提示词";

        _txtPositive.Text = JoinTexts(pos);
        _txtNegative.Text = JoinTexts(s.Negative);
        if (!s.HasAnyPrompt)
        {
            _lblPositive.Text = "正向提示词";
            _txtPositive.Text = s.InputImages.Count > 0
                ? $"（这个分支没有提示词：图像来自 LoadImage 读入的「{string.Join("」「", s.InputImages)}」。\r\n" +
                  "　原图的提示词要打开那张图片查看。）"
                : "（这个分支里没有提示词。）";
        }

        _gridSummary.SuspendLayout();
        _gridSummary.Rows.Clear();
        string? lastCat = null;
        bool shade = false;
        foreach (var row in s.Rows)
        {
            if (row.Category != lastCat) { shade = !shade; lastCat = row.Category; }
            AddRow(_gridSummary, shade ? ShadeA : ShadeB, null, row.Category, row.Node, row.Name, row.Value);
        }
        if (_report?.PromptSource is { } ps) AddRow(_gridSummary, ShadeB, null, "来源", "", "prompt", ps);
        if (_report?.WorkflowSource is { } ws) AddRow(_gridSummary, ShadeB, null, "来源", "", "workflow", ws);
        _gridSummary.ResumeLayout();
    }

    private void FillSummaryA1111(A1111Parameters a, string? source)
    {
        _lblPositive.Text = "正向提示词";
        _lblNegative.Text = "反向提示词";
        _txtPositive.Text = Crlf(a.Positive);
        _txtNegative.Text = Crlf(a.Negative);
        _gridSummary.Rows.Clear();
        foreach (var (k, v) in a.Settings) AddRow(_gridSummary, ShadeA, null, "参数", "", k, v);
        if (source is not null) AddRow(_gridSummary, ShadeB, null, "来源", "", "parameters", source);
    }

    private void ClearSummary()
    {
        _lblPositive.Text = "正向提示词";
        _lblNegative.Text = "反向提示词";
        _txtPositive.Text = "";
        _txtNegative.Text = "";
        _gridSummary.Rows.Clear();
    }

    private static string JoinTexts(List<PromptText> texts)
    {
        if (texts.Count == 0) return "";
        if (texts.Count == 1) return Crlf(texts[0].Text);
        var sb = new StringBuilder();
        foreach (var t in texts)
        {
            if (sb.Length > 0) sb.Append("\r\n\r\n");
            sb.Append($"──── #{t.NodeId} {t.NodeTitle}（{t.Field}）────\r\n");
            sb.Append(Crlf(t.Text));
        }
        return sb.ToString();
    }

    private string BuildSummaryText()
    {
        var sb = new StringBuilder();
        if (_report is not null) sb.AppendLine($"文件：{_report.FileName}");
        if (_cboOutput.Enabled && _cboOutput.SelectedItem is OutputItem { Candidate: { } c }) sb.AppendLine($"输出节点：{c.Node.Label}");
        sb.AppendLine();
        sb.AppendLine("【正向提示词】");
        sb.AppendLine(_txtPositive.Text);
        sb.AppendLine();
        sb.AppendLine("【反向提示词】");
        sb.AppendLine(_txtNegative.Text);
        sb.AppendLine();
        sb.AppendLine("【参数】");
        foreach (DataGridViewRow row in _gridSummary.Rows)
        {
            string Cell(int i) => (row.Cells[i].Tag as string) ?? row.Cells[i].Value?.ToString() ?? "";
            var node = Cell(1);
            sb.AppendLine($"{Cell(0)}　{(node.Length > 0 ? node + "　" : "")}{Cell(2)}：{Cell(3)}");
        }
        return sb.ToString();
    }

    // ================================================================ 填充：分支节点

    private void FillNodes(ComfyPrompt? p, HashSet<string>? ids)
    {
        _gridNodes.SuspendLayout();
        _gridNodes.Rows.Clear();
        if (p is null || ids is null)
        {
            _tabNodes.Text = "分支节点";
            _gridNodes.ResumeLayout();
            return;
        }

        bool shade = false;
        foreach (var n in p.OrderedNodes(ids))
        {
            shade = !shade;
            var back = shade ? ShadeA : ShadeB;
            var inputs = n.Inputs.ToList();
            if (inputs.Count == 0)
            {
                AddRow(_gridNodes, back, null, n.Label, n.ClassType, "", "");
                continue;
            }
            for (int i = 0; i < inputs.Count; i++)
            {
                var (key, v) = inputs[i];
                string value;
                Color? fore = null;
                if (ComfyPrompt.TryGetLink(v, out var link))
                {
                    value = p.Nodes.TryGetValue(link.NodeId, out var src)
                        ? $"→ {src.Label}　[输出 {link.Slot}]"
                        : $"→ #{link.NodeId}（不在 prompt 中）　[输出 {link.Slot}]";
                    fore = LinkColor;
                }
                else
                {
                    value = Json.Display(v);
                }
                AddRow(_gridNodes, back, fore, i == 0 ? n.Label : "", i == 0 ? n.ClassType : "", key, value);
            }
        }
        _tabNodes.Text = $"分支节点 ({ids.Count}/{p.Nodes.Count})";
        _gridNodes.ResumeLayout();
    }

    // ================================================================ 填充：全部元数据

    private void FillAllMetadata()
    {
        _gridAll.SuspendLayout();
        _gridAll.Rows.Clear();
        if (_report is null) { _gridAll.ResumeLayout(); return; }

        var filter = _txtFilter.Text.Trim();
        var entries = _report.Entries.AsEnumerable();
        if (_report.Warnings.Count > 0)
            entries = entries.Concat(_report.Warnings.Select(w => new MetaEntry("⚠ 警告", "", w)));
        if (filter.Length > 0)
            entries = entries.Where(e => e.Group.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                                         e.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                                         e.Value.Contains(filter, StringComparison.OrdinalIgnoreCase));

        string? lastGroup = null;
        bool shade = false;
        int count = 0;
        foreach (var e in entries)
        {
            if (e.Group != lastGroup) { shade = !shade; lastGroup = e.Group; }
            AddRow(_gridAll, shade ? ShadeA : ShadeB, null, e.Group, e.Name, e.Value);
            count++;
        }
        _gridAll.ResumeLayout();

        if (_tabAll.Controls.Find("count", true).FirstOrDefault() is Label lbl)
            lbl.Text = filter.Length > 0 ? $"{count} / {_report.Entries.Count} 条" : $"{_report.Entries.Count} 条";
        _tabAll.Text = $"全部元数据 ({_report.Entries.Count})";
    }

    // ================================================================ 填充：原始 JSON

    private sealed class RawItem
    {
        public required string Text { get; init; }
        public required string FileHint { get; init; }
        public required Func<string> Get { get; init; }
        public override string ToString() => Text;
    }

    private void FillRawOptions()
    {
        var previous = (_cboRaw.SelectedItem as RawItem)?.Text;
        _cboRaw.Items.Clear();
        var r = _report;
        if (r is null) return;
        string stem = Path.GetFileNameWithoutExtension(r.FileName);

        bool filtered = _branchIds is not null && r.Prompt is not null && _branchIds.Count < r.Prompt.Nodes.Count;
        if (r.Prompt is { } p)
        {
            if (filtered)
            {
                var ids = _branchIds!;
                _cboRaw.Items.Add(new RawItem { Text = "prompt · 仅本分支", FileHint = stem + "_prompt_branch", Get = () => p.Subset(ids).ToJsonString(Json.Pretty) });
            }
            _cboRaw.Items.Add(new RawItem { Text = "prompt · 完整", FileHint = stem + "_prompt", Get = () => p.Raw.ToJsonString(Json.Pretty) });
        }
        if (r.Workflow is { } wf)
        {
            if (filtered)
            {
                var ids = _branchIds!;
                _cboRaw.Items.Add(new RawItem { Text = "workflow · 仅本分支", FileHint = stem + "_workflow_branch", Get = () => WorkflowJson.Filter(wf, ids).ToJsonString(Json.Pretty) });
            }
            _cboRaw.Items.Add(new RawItem { Text = "workflow · 完整", FileHint = stem + "_workflow", Get = () => wf.ToJsonString(Json.Pretty) });
        }
        foreach (var c in r.TextChunks)
        {
            var chunk = c;
            _cboRaw.Items.Add(new RawItem { Text = $"文本块原文 · {chunk.Keyword}（{chunk.ChunkType}）", FileHint = $"{stem}_{chunk.Keyword}", Get = () => chunk.Text });
        }

        if (_cboRaw.Items.Count == 0)
        {
            _txtRaw.Text = "（没有可显示的 JSON / 文本块）";
            return;
        }
        var again = _cboRaw.Items.Cast<RawItem>().FirstOrDefault(i => i.Text == previous);
        _cboRaw.SelectedItem = again ?? _cboRaw.Items[0];
        ShowRaw();
    }

    private void ShowRaw()
    {
        if (_cboRaw.SelectedItem is not RawItem item) return;
        try
        {
            _txtRaw.Text = Crlf(item.Get());
        }
        catch (Exception ex)
        {
            _txtRaw.Text = "生成失败：" + ex.Message;
        }
    }

    // ================================================================ 导出

    private void ExportJson(bool workflow)
    {
        var r = _report;
        if (r?.Prompt is null && !(workflow && r?.Workflow is not null))
        {
            MessageBox.Show(this, "当前图片没有 ComfyUI 工作流。", AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var ids = _branchIds ?? r!.Prompt?.Nodes.Keys.ToHashSet() ?? new HashSet<string>();
        string stem = Path.GetFileNameWithoutExtension(r!.FileName);
        string text;
        if (workflow)
        {
            if (r.Workflow is null)
            {
                MessageBox.Show(this, "图片里没有 workflow 字段。", AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            text = WorkflowJson.Filter(r.Workflow, ids).ToJsonString(Json.Pretty);
            SaveText(text, stem + "_workflow_branch");
        }
        else
        {
            text = r.Prompt!.Subset(ids).ToJsonString(Json.Pretty);
            SaveText(text, stem + "_prompt_branch");
        }
    }

    private void SaveText(string text, string fileHint)
    {
        if (string.IsNullOrEmpty(text)) return;
        using var dlg = new SaveFileDialog
        {
            Title = "另存为",
            FileName = fileHint + ".json",
            Filter = "JSON|*.json|文本|*.txt|所有文件|*.*",
        };
        if (_report is not null) dlg.InitialDirectory = Path.GetDirectoryName(_report.FilePath);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        File.WriteAllText(dlg.FileName, text.Replace("\r\n", "\n"), new UTF8Encoding(false));
        SetStatus("已保存：" + dlg.FileName, false);
    }

    // ================================================================ 拖放 / 快捷键

    private void EnableDrop(Control root)
    {
        root.AllowDrop = true;
        root.DragEnter += OnDragEnter;
        root.DragDrop += OnDragDrop;
        foreach (Control c in root.Controls) EnableDrop(c);
        root.ControlAdded += (_, e) => { if (e.Control is not null) EnableDrop(e.Control); };
    }

    private void OnDragEnter(object? sender, DragEventArgs e)
        => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;

    private void OnDragDrop(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files && File.Exists(files[0]))
            BeginInvoke(() => LoadFile(files[0])); // 让拖放操作先结束，资源管理器不会卡住
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.O: OpenWithDialog(); return true;
            case Keys.F5: if (_report is not null) LoadFile(_report.FilePath); return true;
            case Keys.Alt | Keys.Left: Navigate(-1); return true;
            case Keys.Alt | Keys.Right: Navigate(+1); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void SetStatus(string text, bool warn)
    {
        _status.Text = text;
        _status.ForeColor = warn ? WarnColor : SystemColors.ControlText;
    }

    // ================================================================ 控件工厂

    private static Label HeaderLabel(string text) => new()
    {
        Text = text, AutoSize = true, Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold), Margin = new Padding(0, 4, 10, 0),
    };

    private static Control Header(Label label, Func<string?> copy)
    {
        var p = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
            WrapContents = false, Margin = new Padding(0, 6, 0, 2),
        };
        var link = new LinkLabel { Text = "复制", AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
        link.LinkClicked += (_, _) => Clip.Set(copy());
        p.Controls.Add(label);
        p.Controls.Add(link);
        return p;
    }

    private static TextBox PromptBox() => new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true,
        BackColor = SystemColors.Window, Font = new Font("Microsoft YaHei UI", 10F), Margin = new Padding(0),
    };

    private DataGridView CreateGrid(params (string Header, int Width, bool Fill)[] columns)
    {
        var g = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = true,
            BackgroundColor = SystemColors.Window,
            BorderStyle = BorderStyle.None,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            GridColor = Color.FromArgb(228, 231, 236),
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
            ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
        };
        g.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        g.DefaultCellStyle.Padding = new Padding(2, 3, 2, 3);
        g.DefaultCellStyle.SelectionBackColor = Color.FromArgb(204, 228, 247);
        g.DefaultCellStyle.SelectionForeColor = Color.Black;

        foreach (var (header, width, fill) in columns)
        {
            g.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = header,
                Width = Dpi.S(fill ? 200 : width),
                AutoSizeMode = fill ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None,
                SortMode = DataGridViewColumnSortMode.NotSortable,
            });
        }

        // 减少闪烁
        typeof(DataGridView).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(g, true);

        g.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex >= 0) ShowCell(g, e.RowIndex, e.ColumnIndex); };

        var menu = new ContextMenuStrip();
        menu.Items.Add("查看全文…", null, (_, _) => { if (g.CurrentCell is { } c) ShowCell(g, c.RowIndex, c.ColumnIndex); });
        menu.Items.Add("复制此单元格", null, (_, _) => { if (g.CurrentCell is { } c) Clip.Set(FullText(c)); });
        menu.Items.Add("复制选中行", null, (_, _) => Clip.Set(SelectedRowsText(g)));
        g.ContextMenuStrip = menu;
        g.CellMouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0 || e.ColumnIndex < 0) return;
            var cell = g.Rows[e.RowIndex].Cells[e.ColumnIndex];
            if (!cell.Selected) { g.ClearSelection(); cell.Selected = true; }
            g.CurrentCell = cell;
        };
        g.KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.C) { Clip.Set(SelectedRowsText(g)); e.Handled = true; }
        };
        return g;
    }

    private static void AddRow(DataGridView g, Color back, Color? fore, params string[] values)
    {
        int idx = g.Rows.Add();
        var row = g.Rows[idx];
        row.DefaultCellStyle.BackColor = back;
        for (int i = 0; i < values.Length && i < row.Cells.Count; i++)
        {
            var full = values[i] ?? "";
            var cell = row.Cells[i];
            cell.Tag = full;
            cell.Value = full.Length > CellPreviewLength
                ? full[..CellPreviewLength] + $"…（共 {full.Length:N0} 字符，双击查看全文）"
                : full;
            if (fore is { } f && i == values.Length - 1) cell.Style.ForeColor = f;
        }
    }

    private static string FullText(DataGridViewCell c) => (c.Tag as string) ?? c.Value?.ToString() ?? "";

    private static string SelectedRowsText(DataGridView g)
    {
        var rows = g.SelectedRows.Cast<DataGridViewRow>().OrderBy(r => r.Index);
        return string.Join("\r\n", rows.Select(r => string.Join("\t", r.Cells.Cast<DataGridViewCell>().Select(FullText))));
    }

    private void ShowCell(DataGridView g, int row, int col)
    {
        var text = FullText(g.Rows[row].Cells[col]);
        if (text.Length == 0) return;
        var title = string.Join(" · ", g.Rows[row].Cells.Cast<DataGridViewCell>()
            .Where(c => c.ColumnIndex != col).Select(FullText).Where(s => s.Length is > 0 and < 80).Take(3));
        using var viewer = new TextViewerForm(title.Length > 0 ? title : g.Columns[col].HeaderText, text);
        viewer.ShowDialog(this);
    }

    private static string Crlf(string s) => s.Replace("\r\n", "\n").Replace("\n", "\r\n");
}
