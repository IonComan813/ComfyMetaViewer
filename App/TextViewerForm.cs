using ComfyMetaViewer.Core;

namespace ComfyMetaViewer;

/// <summary>查看长文本 / JSON 全文的窗口。</summary>
internal sealed class TextViewerForm : Form
{
    public TextViewerForm(string title, string text)
    {
        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        Size = Dpi.S(new Size(960, 680));
        MinimizeBox = false;
        Icon = MainForm.AppIcon.Value;
        KeyPreview = true;

        bool isJson = Json.PrettyIfJson(text) != text || text.TrimStart().StartsWith('{');
        string original = Normalize(text);
        string pretty = Normalize(Json.PrettyIfJson(text));

        var box = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = !isJson,
            Font = new Font("Consolas", 10F),
            BackColor = SystemColors.Window,
            Text = isJson ? pretty : original,
        };

        var chkPretty = new CheckBox { Text = "格式化 JSON", AutoSize = true, Checked = isJson, Enabled = isJson, Margin = new Padding(3, 6, 12, 3) };
        chkPretty.CheckedChanged += (_, _) => box.Text = chkPretty.Checked ? pretty : original;

        var chkWrap = new CheckBox { Text = "自动换行", AutoSize = true, Checked = box.WordWrap, Margin = new Padding(3, 6, 12, 3) };
        chkWrap.CheckedChanged += (_, _) => box.WordWrap = chkWrap.Checked;

        var btnCopy = new Button { Text = "复制全部", AutoSize = true };
        btnCopy.Click += (_, _) => Clip.Set(box.Text);

        var info = new Label { AutoSize = true, Text = $"{text.Length:N0} 字符", ForeColor = SystemColors.GrayText, Margin = new Padding(12, 8, 3, 3) };

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 4, 6, 4) };
        bar.Controls.AddRange(new Control[] { chkPretty, chkWrap, btnCopy, info });

        Controls.Add(box);
        Controls.Add(bar);

        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Shown += (_, _) => { box.SelectionStart = 0; box.SelectionLength = 0; };
    }

    private static string Normalize(string s) => s.Replace("\r\n", "\n").Replace("\n", "\r\n");
}

internal static class Clip
{
    public static void Set(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            Clipboard.SetText(text);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // 剪贴板被别的程序占用时偶尔会失败，再试一次
            Thread.Sleep(100);
            try { Clipboard.SetText(text); } catch { /* 放弃 */ }
        }
    }
}
