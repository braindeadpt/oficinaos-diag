using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using OficinaDiag.Ui;

namespace OficinaDiag;

/// <summary>
/// Um diálogo nunca maior que o ecrã do dono: limita Max, baixa Min quando não
/// cabem, centra no dono sem sair do ecrã e refaz a conta quando muda a escala
/// ou o monitor. A matemática está em <see cref="DialogMath"/> (Core).
/// Janelas com <c>WindowStartupLocation.Manual</c> só são limitadas: quem pediu
/// a posição manda nela.
/// </summary>
internal sealed class DialogFit
{
    private readonly Window _window;
    private double _minW, _minH, _maxW, _maxH;
    private IntPtr _monitor;
    private bool _pronto, _aArrastar, _mudouDeEscala, _aAjustar;

    public static void Attach(Window window) => _ = new DialogFit(window);

    private DialogFit(Window window)
    {
        _window = window;
        window.SourceInitialized += AoCriar;
        window.Loaded += (_, _) => Centrar();
        window.SizeChanged += (_, _) => { if (window.IsLoaded && !_aArrastar) Encostar(); };
        // Adiado: o WPF ainda vai aplicar o retângulo que o Windows sugere.
        window.DpiChanged += (_, _) =>
        {
            _mudouDeEscala = true;
            window.Dispatcher.BeginInvoke(Reajustar, DispatcherPriority.Loaded);
        };
        window.LocationChanged += (_, _) =>
        {
            if (WindowMonitorHelper.GetMonitorHandle(window) != _monitor) Reajustar();
        };
    }

    private bool Posiciona => _window.WindowStartupLocation != WindowStartupLocation.Manual;

    private void AoCriar(object? sender, EventArgs e)
    {
        // Lidos aqui e não no construtor: apanham limites postos por quem criou.
        (_minW, _minH, _maxW, _maxH) = (_window.MinWidth, _window.MinHeight, _window.MaxWidth, _window.MaxHeight);
        var hwnd = WindowMonitorHelper.Handle(_window);
        HwndSource.FromHwnd(hwnd)?.AddHook(Mensagens);

        var dono = WindowMonitorHelper.Handle(_window.Owner);
        var destino = WindowMonitorHelper.Monitor(dono != IntPtr.Zero ? dono : hwnd);
        // Leva a janela já para o monitor do dono: o layout faz-se na escala certa.
        if (Posiciona && dono != IntPtr.Zero && destino is { } m
            && WindowMonitorHelper.Retangulo(hwnd) is { } atual)
        {
            var p = DialogMath.Centrar(m.Trabalho, WindowMonitorHelper.Retangulo(dono), atual.Width, atual.Height);
            WindowMonitorHelper.Mover(hwnd, p.Left, p.Top);
        }
        _monitor = WindowMonitorHelper.GetMonitorHandle(_window);
        _pronto = true;
        Limitar(destino);
    }

    private void Limitar(MonitorFisico? monitor)
    {
        if (monitor is not { } m) return;
        var l = DialogMath.Limites(m, _minW, _minH, _maxW, _maxH);
        // Baixar o mínimo primeiro: o mínimo ganha ao máximo no WPF.
        _window.MinWidth = l.MinWidth;
        _window.MinHeight = l.MinHeight;
        _window.MaxWidth = l.MaxWidth;
        _window.MaxHeight = l.MaxHeight;
        if (_window.Width > l.MaxWidth) _window.Width = l.MaxWidth;
        if (_window.Height > l.MaxHeight) _window.Height = l.MaxHeight;
    }

    private void Centrar()
    {
        if (!Posiciona) return;
        var hwnd = WindowMonitorHelper.Handle(_window);
        var dono = WindowMonitorHelper.Handle(_window.Owner);
        if (WindowMonitorHelper.Monitor(dono != IntPtr.Zero ? dono : hwnd) is not { } m
            || WindowMonitorHelper.Retangulo(hwnd) is not { } atual)
            return;
        var p = DialogMath.Centrar(m.Trabalho, WindowMonitorHelper.Retangulo(dono), atual.Width, atual.Height);
        WindowMonitorHelper.Mover(hwnd, p.Left, p.Top);
    }

    private void Encostar()
    {
        if (!Posiciona || _aAjustar || _window.WindowState != WindowState.Normal) return;
        var hwnd = WindowMonitorHelper.Handle(_window);
        if (WindowMonitorHelper.Monitor(hwnd) is not { } m
            || WindowMonitorHelper.Retangulo(hwnd) is not { } atual)
            return;
        var p = DialogMath.Encostar(m.Trabalho, atual);
        if (p == atual) return;
        _aAjustar = true;
        try { WindowMonitorHelper.Mover(hwnd, p.Left, p.Top); }
        finally { _aAjustar = false; }
    }

    private void Reajustar()
    {
        if (!_pronto || _aArrastar || _aAjustar) return;
        _mudouDeEscala = false;
        _monitor = WindowMonitorHelper.GetMonitorHandle(_window);
        Limitar(WindowMonitorHelper.Monitor(WindowMonitorHelper.Handle(_window)));
        Encostar();
    }

    // Enquanto o utilizador arrasta não se mexe na janela: empurrá-la a meio do
    // gesto podia atirá-la de volta ao monitor anterior, em ciclo.
    private IntPtr Mensagens(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WindowMonitorHelper.WmEnterSizeMove)
        {
            _aArrastar = true;
            _window.MaxWidth = _maxW;
            _window.MaxHeight = _maxH;
        }
        else if (msg == WindowMonitorHelper.WmExitSizeMove)
        {
            _aArrastar = false;
            if (_mudouDeEscala || WindowMonitorHelper.GetMonitorHandle(_window) != _monitor) Reajustar();
            else Limitar(WindowMonitorHelper.Monitor(hwnd));
        }
        return IntPtr.Zero;
    }
}
