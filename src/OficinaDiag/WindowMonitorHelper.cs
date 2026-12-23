using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using OficinaDiag.Ui;

namespace OficinaDiag;

/// <summary>
/// P/Invoke Win32 de monitor centralizado num único ponto. Tudo o que sai daqui
/// vem em pixéis físicos, exceto <see cref="GetWorkArea"/>: com escala por
/// monitor não há uma unidade WPF comum a todos os ecrãs.
/// </summary>
internal static class WindowMonitorHelper
{
    private const uint MonitorDefaultToNearest = 2;
    private const uint SemTamanhoNemOrdem = 0x0001 | 0x0004 | 0x0010; // NOSIZE | NOZORDER | NOACTIVATE
    internal const int WmEnterSizeMove = 0x0231;
    internal const int WmExitSizeMove = 0x0232;

    internal sealed record MonitorRect(int Left, int Top, int Right, int Bottom);

    [StructLayout(LayoutKind.Sequential)]
    private struct RectNativo
    {
        public int Left, Top, Right, Bottom;
        public readonly RetanguloPx ParaPx() => new(Left, Top, Right - Left, Bottom - Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public RectNativo rcMonitor;
        public RectNativo rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        public int length, flags, showCmd;
        public int ptMinX, ptMinY, ptMaxX, ptMaxY;
        public RectNativo rcNormalPosition;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref RectNativo rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RectNativo rect);

    [DllImport("user32.dll")]
    private static extern bool GetWindowPlacement(IntPtr hwnd, ref WindowPlacement placement);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);

    /// <summary>Handle da janela, ou zero quando ainda não existe.</summary>
    internal static IntPtr Handle(Window? window) =>
        window is null || !OperatingSystem.IsWindows() ? IntPtr.Zero : new WindowInteropHelper(window).Handle;

    /// <summary>Escala atual da janela (1.0 = 100%).</summary>
    internal static double Escala(Window window)
    {
        var escala = VisualTreeHelper.GetDpi(window).DpiScaleX;
        return escala > 0 ? escala : 1.0;
    }

    /// <summary>
    /// Área útil do monitor onde a janela reside, nas unidades WPF da própria
    /// janela (a escala dela, que durante um arrasto pode não ser ainda a do
    /// monitor: é a que o WPF usa para Width, MaxWidth e companhia).
    /// </summary>
    internal static AreaEcra? GetWorkArea(Window window)
    {
        if (Monitor(Handle(window)) is not { } m) return null;
        var dpi = 96 * Escala(window);
        var r = m.Trabalho;
        return new AreaEcra(
            WindowFit.ParaDip(r.Left, dpi), WindowFit.ParaDip(r.Top, dpi),
            WindowFit.ParaDip(r.Width, dpi), WindowFit.ParaDip(r.Height, dpi));
    }

    /// <summary>Handle do monitor atual da janela (IntPtr.Zero se indisponível).</summary>
    internal static IntPtr GetMonitorHandle(Window window)
    {
        try
        {
            var hwnd = Handle(window);
            return hwnd == IntPtr.Zero ? IntPtr.Zero : MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        }
        catch { return IntPtr.Zero; }
    }

    /// <summary>Área útil e escala do monitor onde está a janela <paramref name="hwnd"/>.</summary>
    internal static MonitorFisico? Monitor(IntPtr hwnd)
    {
        try
        {
            return hwnd == IntPtr.Zero ? null : Ler(MonitorFromWindow(hwnd, MonitorDefaultToNearest));
        }
        catch { return null; }
    }

    private static MonitorFisico? Ler(IntPtr monitor)
    {
        var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return null;
        var escala = 1.0;
        try { if (GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 && dpi > 0) escala = dpi / 96.0; }
        catch (DllNotFoundException) { /* Windows sem escala por monitor */ }
        catch (EntryPointNotFoundException) { }
        return new MonitorFisico(info.rcWork.ParaPx(), escala, (info.dwFlags & 1) != 0);
    }

    /// <summary>Todos os monitores ligados (área útil em pixéis e escala).</summary>
    internal static List<MonitorFisico> Monitores()
    {
        var lista = new List<MonitorFisico>();
        foreach (var handle in Handles())
            if (Ler(handle) is { } m) lista.Add(m);
        return lista;
    }

    private static List<IntPtr> Handles()
    {
        var handles = new List<IntPtr>();
        if (!OperatingSystem.IsWindows()) return handles;
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr _, ref RectNativo _2, IntPtr _3) =>
            {
                handles.Add(m);
                return true;
            }, IntPtr.Zero);
        }
        catch { /* multi-monitor é best-effort */ }
        return handles;
    }

    /// <summary>Retângulo da janela em pixéis.</summary>
    internal static RetanguloPx? Retangulo(IntPtr hwnd) =>
        hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var r) ? r.ParaPx() : null;

    /// <summary>
    /// A caixa «normal» de uma janela maximizada ou minimizada. O Windows dá-a
    /// relativa à área útil do monitor; soma-se a margem da barra de tarefas.
    /// </summary>
    internal static RetanguloPx? RetanguloNormal(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        var placement = new WindowPlacement { length = Marshal.SizeOf<WindowPlacement>() };
        var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetWindowPlacement(hwnd, ref placement)
            || !GetMonitorInfo(MonitorFromWindow(hwnd, MonitorDefaultToNearest), ref info))
            return null;
        var r = placement.rcNormalPosition.ParaPx();
        return r with
        {
            Left = r.Left + info.rcWork.Left - info.rcMonitor.Left,
            Top = r.Top + info.rcWork.Top - info.rcMonitor.Top,
        };
    }

    /// <summary>Move sem redimensionar, em pixéis.</summary>
    internal static void Mover(IntPtr hwnd, double x, double y)
    {
        if (hwnd != IntPtr.Zero)
            SetWindowPos(hwnd, IntPtr.Zero, (int)Math.Round(x), (int)Math.Round(y), 0, 0, SemTamanhoNemOrdem);
    }

    /// <summary>Retângulos em pixéis físicos de todos os monitores ligados.</summary>
    internal static List<MonitorRect> EnumerateMonitorRects()
    {
        var rects = new List<MonitorRect>();
        foreach (var handle in Handles())
        {
            var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(handle, ref info))
                rects.Add(new MonitorRect(info.rcMonitor.Left, info.rcMonitor.Top,
                    info.rcMonitor.Right, info.rcMonitor.Bottom));
        }
        return rects;
    }
}
