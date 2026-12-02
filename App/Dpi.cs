namespace ComfyMetaViewer;

/// <summary>
/// 按系统 DPI 缩放像素尺寸。界面是纯代码搭建的，没有设计器的自动缩放，
/// 在 125% / 150% 缩放的屏幕上需要手动放大固定尺寸，否则会显得拥挤。
/// </summary>
internal static class Dpi
{
    private static readonly float Factor = GetFactor();

    private static float GetFactor()
    {
        try
        {
            using var g = Graphics.FromHwnd(IntPtr.Zero);
            return Math.Max(1f, g.DpiX / 96f);
        }
        catch
        {
            return 1f;
        }
    }

    public static int S(int px) => (int)Math.Round(px * Factor);

    public static Size S(Size size) => new(S(size.Width), S(size.Height));
}
