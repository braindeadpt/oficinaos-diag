using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using OficinaDiag.Ui;

namespace OficinaDiag;

// A janela dentro do ecrã: DPI e multi-monitor.
public partial class MainWindow : Window
{
    private IntPtr _monitorAtual;
    private bool _aAjustar;
    private bool _maximizarDepoisDoAjusteInicial;
    private DpiChangedEventHandler? _assinaturaDpi;
    private (double Width, double Height)? _minimoOriginal;
    private bool _aArrastar, _mudouDeEscala, _ganchoLigado;

    /// <summary>A prova do harness lê isto: a assinatura do `DpiChanged` existe?</summary>
    internal bool DpiLigado => _assinaturaDpi is not null;

    /// <summary>
    /// Falso só nas janelas artificiais do harness de capturas: elas pedem o
    /// próprio tamanho antes do Show e não podem herdar nem gravar memória.
    /// </summary>
    internal bool GerirCaixaDaJanela { get; set; } = true;

    private AreaEcra? AreaDoMonitor() => WindowMonitorHelper.GetWorkArea(this);

    private AreaEcra AreaCorrente()
    {
        if (WindowFit.AreaForcada is { } forcada) return forcada;
        if (AreaDoMonitor() is { } medida) return medida;
        // Último recurso: a work area do WPF (monitor principal), como antes.
        var wa = SystemParameters.WorkArea;
        return new AreaEcra(wa.Left, wa.Top, wa.Width, wa.Height);
    }

    /// <summary>
    /// Prepara a caixa do arranque e devolve se ela deve ser centrada: sem
    /// memória válida usa 85% da área útil (entre 960×640 e 1280×800 quando cabe); com
    /// memória visível num monitor ligado restaura-a. O maximizado é aplicado
    /// só depois do ajuste, para a caixa guardada ficar como restore bounds.
    /// </summary>
    private bool PrepararArranqueJanela()
    {
        _maximizarDepoisDoAjusteInicial = false;
        if (!GerirCaixaDaJanela) return true;
        LigarGancho();
        if (_firstRunOpen)
        {
            var pergunta = WindowFit.TamanhoInicial(AreaCorrente(),
                Views.FirstRunView.WindowWidth, Views.FirstRunView.WindowHeight, proporcao: 0);
            Width = pergunta.Width;
            Height = pergunta.Height;
            return true;
        }
        if (_config.WindowWidth is { } largura && _config.WindowHeight is { } altura
            && _config.WindowLeft is { } esquerda && _config.WindowTop is { } topo
            && (_config.WindowMaximized || !WindowFit.EraOTamanhoAutomaticoAntigo(AreaCorrente(), largura, altura))
            && ReporCaixa(new CaixaGravada(esquerda, topo, largura, altura)))
        {
            _maximizarDepoisDoAjusteInicial = _config.WindowMaximized;
            return false;
        }

        var medida = WindowFit.TamanhoInicial(AreaCorrente());
        Width = medida.Width;
        Height = medida.Height;
        return true;
    }

    /// <summary>
    /// Fim da primeira utilização: a janela cresce para o tamanho normal, no
    /// monitor onde está. Se a pessoa a maximizou, fica como está.
    /// </summary>
    private void CrescerDepoisDaPrimeiraUtilizacao()
    {
        if (!GerirCaixaDaJanela || !IsLoaded || WindowState != WindowState.Normal) return;
        AjustarAoEcra(PrepararArranqueJanela());
        if (_maximizarDepoisDoAjusteInicial) WindowState = WindowState.Maximized;
    }

    /// <summary>
    /// Põe a janela onde estava, no monitor onde ainda se vê. Falso quando esse
    /// monitor já não existe. A área forçada do harness usa as unidades WPF.
    /// </summary>
    private bool ReporCaixa(CaixaGravada caixa)
    {
        if (WindowFit.AreaForcada is { } forcada)
        {
            if (!WindowFit.CaixaVisivelEmMonitor([forcada], caixa.Left, caixa.Top, caixa.Width, caixa.Height))
                return false;
            (Width, Height, Left, Top) = (caixa.Width, caixa.Height, caixa.Left, caixa.Top);
            return true;
        }
        if (DialogMath.Repor(WindowMonitorHelper.Monitores(), caixa) is not { } reposta) return false;
        var hwnd = WindowMonitorHelper.Handle(this);
        _aAjustar = true;
        try
        {
            // Primeiro entrar no monitor (a janela ganha a escala dele), depois
            // o tamanho, e só então o canto exato.
            var t = reposta.Monitor.Trabalho;
            WindowMonitorHelper.Mover(hwnd,
                t.Left + Math.Max(0, (t.Width - ActualWidth * reposta.Monitor.Escala) / 2), t.Top);
            Width = reposta.Width;
            Height = reposta.Height;
            UpdateLayout();
            WindowMonitorHelper.Mover(hwnd, reposta.Posicao.Left, reposta.Posicao.Top);
        }
        finally { _aAjustar = false; }
        return true;
    }

    /// <summary>
    /// Guarda a caixa normal e o estado maximizado. Uma caixa já invisível
    /// (o harness põe janelas a -20000; um monitor pode ter sido desligado)
    /// não substitui a última memória útil.
    /// </summary>
    private void GuardarCaixaJanela()
    {
        // O tamanho pequeno da primeira pergunta não é uma preferência.
        if (!GerirCaixaDaJanela || _firstRunOpen) return;
        try
        {
            var maximizada = WindowState == WindowState.Maximized;
            if (CaixaParaGravar() is not { } caixa) return;
            _config.WindowWidth = caixa.Width;
            _config.WindowHeight = caixa.Height;
            _config.WindowLeft = caixa.Left;
            _config.WindowTop = caixa.Top;
            _config.WindowMaximized = maximizada;
            _config.Save();
        }
        catch { /* lembrar a janela é preferência, nunca motivo para impedir o fecho */ }
    }

    private CaixaGravada? CaixaParaGravar()
    {
        if (WindowFit.AreaForcada is { } forcada)
        {
            var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            return !r.IsEmpty
                && WindowFit.CaixaVisivelEmMonitor([forcada], r.Left, r.Top, r.Width, r.Height)
                ? new CaixaGravada(r.Left, r.Top, r.Width, r.Height) : null;
        }
        var hwnd = WindowMonitorHelper.Handle(this);
        var px = WindowState == WindowState.Normal
            ? WindowMonitorHelper.Retangulo(hwnd)
            : WindowMonitorHelper.RetanguloNormal(hwnd);
        if (px is not { } janela) return null;
        var monitores = WindowMonitorHelper.Monitores();
        var caixa = DialogMath.ParaGravar(janela, WindowMonitorHelper.Escala(this),
            monitores.FirstOrDefault(m => m.Principal).Escala);
        return DialogMath.Repor(monitores, caixa) is null ? null : caixa;
    }

    /// <summary>
    /// Aplica a área útil à janela. É o único sítio que o faz: o arranque, o
    /// `DpiChanged` e a mudança de monitor passam todos por aqui.
    /// <paramref name="recentrar"/> falso só limita e encosta para dentro —
    /// a janela que o técnico arrastou fica onde ele a deixou.
    /// </summary>
    internal void AjustarAoEcra(bool recentrar = true)
    {
        if (_aAjustar) return;
        _aAjustar = true;
        try
        {
            _minimoOriginal ??= (MinWidth, MinHeight);
            var (minW, minH) = _minimoOriginal.Value;
            if (WindowFit.AreaForcada is null
                && WindowMonitorHelper.Monitor(WindowMonitorHelper.Handle(this)) is { } monitor)
            {
                AjustarNoMonitor(monitor, minW, minH, recentrar);
                return;
            }

            var caixa = WindowFit.Calcular(
                AreaCorrente(), Pedida(Width, minW), Pedida(Height, minH),
                recentrar, Left, Top);
            MinWidth = Math.Min(minW, caixa.MaxWidth);
            MinHeight = Math.Min(minH, caixa.MaxHeight);
            MaxWidth = caixa.MaxWidth;
            MaxHeight = caixa.MaxHeight;
            if (double.IsFinite(caixa.Width)) Width = caixa.Width;
            if (double.IsFinite(caixa.Height)) Height = caixa.Height;
            // Posicionar depois de encolher: centrar com o tamanho antigo
            // empurrava a janela para fora do ecrã pequeno.
            if (caixa.Left is { } left) Left = left;
            if (caixa.Top is { } top) Top = top;
        }
        finally { _aAjustar = false; }
    }

    /// <summary>
    /// Monitores reais: tamanhos nas unidades da janela, posição em pixéis (com
    /// escalas diferentes, Left/Top do WPF não servem de um ecrã para outro).
    /// </summary>
    private void AjustarNoMonitor(MonitorFisico monitor, double minW, double minH, bool recentrar)
    {
        // A escala é a da janela: é com ela que o WPF converte Width e Max.
        var escala = WindowMonitorHelper.Escala(this);
        var l = DialogMath.Limites(monitor with { Escala = escala },
            minW, minH, double.PositiveInfinity, double.PositiveInfinity);
        MinWidth = l.MinWidth;
        MinHeight = l.MinHeight;
        MaxWidth = l.MaxWidth;
        MaxHeight = l.MaxHeight;
        if (WindowState != WindowState.Normal) return;
        Width = Math.Min(Pedida(Width, minW), l.MaxWidth);
        Height = Math.Min(Pedida(Height, minH), l.MaxHeight);
        UpdateLayout();
        var hwnd = WindowMonitorHelper.Handle(this);
        if (WindowMonitorHelper.Retangulo(hwnd) is not { } atual) return;
        var p = recentrar
            ? DialogMath.Centrar(monitor.Trabalho, null, atual.Width, atual.Height)
            : DialogMath.Encostar(monitor.Trabalho, atual);
        if (p != atual) WindowMonitorHelper.Mover(hwnd, p.Left, p.Top);
    }

    /// <summary>
    /// Mudança de escala a meio da sessão (125% → 150%, ou arrastar entre
    /// ecrãs de escalões diferentes). Não recentra: o técnico já escolheu onde
    /// quer a janela.
    /// </summary>
    private void AoMudarEscala(object? sender, DpiChangedEventArgs e)
    {
        _mudouDeEscala = true;
        // Adiado: o WPF ainda vai aplicar o retângulo que o Windows sugere.
        Dispatcher.BeginInvoke(ReajustarDepoisDaEscala, DispatcherPriority.Loaded);
    }

    private void ReajustarDepoisDaEscala()
    {
        if (_aArrastar) return;
        _mudouDeEscala = false;
        _monitorAtual = WindowMonitorHelper.GetMonitorHandle(this);
        AjustarAoEcra(recentrar: false);
    }

    private void LigarGancho()
    {
        if (_ganchoLigado || HwndSource.FromHwnd(WindowMonitorHelper.Handle(this)) is not { } fonte) return;
        _ganchoLigado = true;
        fonte.AddHook(MensagensDeArrasto);
    }

    // Enquanto o utilizador arrasta não se mexe na janela: empurrá-la a meio do
    // gesto podia atirá-la de volta ao monitor anterior, em ciclo.
    private IntPtr MensagensDeArrasto(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WindowMonitorHelper.WmEnterSizeMove)
        {
            _aArrastar = true;
            MaxWidth = MaxHeight = double.PositiveInfinity;
        }
        else if (msg == WindowMonitorHelper.WmExitSizeMove)
        {
            _aArrastar = false;
            if (_mudouDeEscala || WindowMonitorHelper.GetMonitorHandle(this) != _monitorAtual)
                ReajustarDepoisDaEscala();
            else if (WindowFit.AreaForcada is null && AreaDoMonitor() is { } area)
                (MaxWidth, MaxHeight) = (area.Width, area.Height);
        }
        return IntPtr.Zero;
    }

    /// <summary>`Width` pode estar a NaN antes do primeiro layout.</summary>
    private static double Pedida(double valor, double minimo) =>
        double.IsFinite(valor) && valor > 0 ? valor : minimo;

    /// <summary>
    /// Mudar de monitor sem mudar de escalão não levanta `DpiChanged` — a
    /// janela ficava presa à área do ecrã anterior.
    /// </summary>
    private void TalvezMudouDeMonitor()
    {
        if (_aAjustar || _aArrastar || WindowFit.AreaForcada is not null) return;
        var monitor = WindowMonitorHelper.GetMonitorHandle(this);
        if (monitor == IntPtr.Zero || monitor == _monitorAtual) return;
        _monitorAtual = monitor;
        // Só limitar e encostar: o utilizador arrastou-a para ali de propósito.
        AjustarAoEcra(recentrar: false);
    }
}
