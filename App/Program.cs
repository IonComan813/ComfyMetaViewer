namespace ComfyMetaViewer;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
            MessageBox.Show(e.Exception.Message, "出错了", MessageBoxButtons.OK, MessageBoxIcon.Error);

        // 支持把图片拖到 exe 上，或者用"打开方式"打开
        Application.Run(new MainForm(args.FirstOrDefault(File.Exists)));
    }
}
