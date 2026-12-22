using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using OficinaDiag.Ui;

namespace OficinaDiag;

/// <summary>
/// P/Invoke Win32 de monitor centralizado num único ponto — evita duplicação de
/// MonitorFromWindow / GetMonitorInfo / EnumDisplayMonitors entre MainWindow e
/// os diálogos modais.
/// </summary>
internal static class WindowMonitorHelper
{
    private const uint MonitorDefaultToNearest = 2;

    internal sealed record MonitorRect(int Left, int Top, int Right, int Bottom);

    [StructLayout(LayoutKind.Sequential)]
    private struct RectNativo
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public RectNativo rcMonitor;
        public RectNativo rcWork;
        public uint dwFlags;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref RectNativo rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    /// <summary>
    /// Área útil do monitor onde a janela reside, em DIP (respeitando o DPI da
    /// própria janela em setups multi-monitor / 125%–200%).
    /// </summary>
    internal static AreaEcra? GetWorkArea(Window window)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return null;
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return null;
            var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(MonitorFromWindow(hwnd, MonitorDefaultToNearest), ref info)) return null;
            var escala = PresentationSource.FromVisual(window)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            if (!(escala > 0)) escala = 1.0;
            var dpi = 96 * escala;
            var r = info.rcWork;
            return new AreaEcra(
                WindowFit.ParaDip(r.Left, dpi),
                WindowFit.ParaDip(r.Top, dpi),
                WindowFit.ParaDip(r.Right - r.Left, dpi),
                WindowFit.ParaDip(r.Bottom - r.Top, dpi));
        }
        catch { return null; }
    }

    /// <summary>Largura e altura úteis do monitor onde a janela está (com fallback para o principal).</summary>
    internal static (double Width, double Height) GetWorkAreaSize(Window window)
    {
        if (GetWorkArea(window) is { } area) return (area.Width, area.Height);
        var wa = SystemParameters.WorkArea;
        return (wa.Width, wa.Height);
    }

    /// <summary>Handle do monitor atual da janela (IntPtr.Zero se indisponível).</summary>
    internal static IntPtr GetMonitorHandle(Window window)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return IntPtr.Zero;
            var hwnd = new WindowInteropHelper(window).Handle;
            return hwnd == IntPtr.Zero ? IntPtr.Zero : MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        }
        catch { return IntPtr.Zero; }
    }

    /// <summary>Retângulos em pixéis físicos de todos os monitores ligados.</summary>
    internal static List<MonitorRect> EnumerateMonitorRects()
    {
        var rects = new List<MonitorRect>();
        if (!OperatingSystem.IsWindows()) return rects;
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr _, IntPtr _2, ref RectNativo rect, IntPtr _3) =>
            {
                rects.Add(new MonitorRect(rect.Left, rect.Top, rect.Right, rect.Bottom));
                return true;
            }, IntPtr.Zero);
        }
        catch { /* multi-monitor é best-effort */ }
        return rects;
    }
}
