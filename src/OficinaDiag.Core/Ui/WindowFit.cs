namespace OficinaDiag.Ui;

/// <summary>
/// Área útil de um monitor, em DIP (96 = 100%). Um monitor de 1920×1080 a
/// 150% tem 1280×720 DIP — é essa conta que faz a janela deixar de caber.
/// </summary>
public readonly record struct AreaEcra(double Left, double Top, double Width, double Height)
{
    /// <summary>Área que serve para posicionar: nada de zeros nem de NaN.</summary>
    public bool Valida =>
        Width > 0 && Height > 0
        && double.IsFinite(Left) && double.IsFinite(Top)
        && double.IsFinite(Width) && double.IsFinite(Height);
}

/// <summary>O que a janela passa a ter. <c>Left</c>/<c>Top</c> nulos = não mexer na posição.</summary>
public readonly record struct CaixaJanela(
    double MaxWidth, double MaxHeight, double Width, double Height, double? Left, double? Top);

/// <summary>Medida em DIP da janela principal.</summary>
public readonly record struct MedidaJanela(double Width, double Height);

/// <summary>
/// A conta da janela dentro da área útil, sem WPF e sem P/Invoke: o
/// <c>MainWindow</c> só aplica. Assim a regra é testável em qualquer sistema e
/// o harness injecta a área para provar 100/125/150% sem mudar a escala do
/// Windows.
/// </summary>
public static class WindowFit
{
    /// <summary>
    /// Nunca maior que a área. Com <paramref name="recentrar"/> centra-se nela
    /// (arranque); sem ele fica onde o utilizador a deixou, só **encostada
    /// para dentro** — arrastar a janela para o segundo ecrã não a pode atirar
    /// para o centro do ecrã novo.
    /// </summary>
    public static CaixaJanela Calcular(
        AreaEcra? area, double larguraPedida, double alturaPedida,
        bool recentrar = true, double? esquerdaPedida = null, double? topoPedido = null)
    {
        // Sem área fiável não se corta nada: um P/Invoke que falhou não pode
        // encolher a janela a zero.
        if (area is not { } a || !a.Valida)
            return new(double.PositiveInfinity, double.PositiveInfinity,
                larguraPedida, alturaPedida, null, null);

        var largura = Math.Min(Math.Max(larguraPedida, 0), a.Width);
        var altura = Math.Min(Math.Max(alturaPedida, 0), a.Height);

        if (recentrar)
            return new(a.Width, a.Height, largura, altura,
                a.Left + Math.Max(0, (a.Width - largura) / 2),
                a.Top + Math.Max(0, (a.Height - altura) / 2));

        return new(a.Width, a.Height, largura, altura,
            Encaixar(esquerdaPedida ?? a.Left, a.Left, a.Width - largura),
            Encaixar(topoPedido ?? a.Top, a.Top, a.Height - altura));
    }

    /// <summary>
    /// Tamanho do primeiro arranque: cerca de 85% da área útil, sem descer de
    /// 960×640 quando há espaço nem passar de 1280×800, a medida para que os
    /// ecrãs foram desenhados. Num ecrã mais pequeno que o mínimo manda a área
    /// real — a janela nunca nasce maior que o monitor.
    /// </summary>
    public static MedidaJanela TamanhoInicial(
        AreaEcra? area, double larguraMinima = 960, double alturaMinima = 640, double proporcao = 0.85)
    {
        if (area is not { } a || !a.Valida) return new MedidaJanela(larguraMinima, alturaMinima);
        return new MedidaJanela(
            Math.Min(a.Width, Math.Max(larguraMinima, Math.Min(1280, a.Width * proporcao))),
            Math.Min(a.Height, Math.Max(alturaMinima, Math.Min(800, a.Height * proporcao))));
    }

    /// <summary>
    /// Verdadeiro para o tamanho que as versões anteriores davam sozinhas (85%
    /// da área, sem teto) e gravavam ao fechar: ninguém o escolheu.
    /// </summary>
    public static bool EraOTamanhoAutomaticoAntigo(AreaEcra area, double largura, double altura) =>
        area.Valida && (area.Width * 0.85 > 1280 || area.Height * 0.85 > 800)
        && Math.Abs(largura - Math.Max(960, area.Width * 0.85)) <= 2
        && Math.Abs(altura - Math.Max(640, area.Height * 0.85)) <= 2;

    /// <summary>
    /// Uma posição guardada só é restaurada quando continua visível num dos
    /// monitores ligados. Exigem-se 48 DIP (ou a janela inteira, se for mais
    /// estreita/baixa) nas duas direções — um resto de poucos píxeis não conta
    /// como «está no ecrã».
    /// </summary>
    public static bool CaixaVisivelEmMonitor(
        IEnumerable<AreaEcra> monitores, double left, double top, double width, double height)
    {
        if (!double.IsFinite(left) || !double.IsFinite(top)
            || !double.IsFinite(width) || !double.IsFinite(height)
            || width <= 0 || height <= 0)
            return false;
        var precisaX = Math.Min(48, width);
        var precisaY = Math.Min(48, height);
        foreach (var monitor in monitores)
        {
            if (!monitor.Valida) continue;
            var sobreX = Math.Min(left + width, monitor.Left + monitor.Width)
                - Math.Max(left, monitor.Left);
            var sobreY = Math.Min(top + height, monitor.Top + monitor.Height)
                - Math.Max(top, monitor.Top);
            if (sobreX >= precisaX && sobreY >= precisaY) return true;
        }
        return false;
    }

    /// <summary>Mantém o valor, empurrando-o para dentro se estiver fora.</summary>
    private static double Encaixar(double valor, double minimo, double folga) =>
        Math.Clamp(valor, minimo, minimo + Math.Max(0, folga));

    /// <summary>
    /// Pixels físicos → DIP. DPI inválido (0 ou negativo) cai para 96 em vez de
    /// dividir por zero.
    /// </summary>
    public static double ParaDip(double pixeis, double dpi) =>
        pixeis * 96.0 / (dpi > 0 ? dpi : 96.0);

    /// <summary>
    /// Costura de teste: quando não é nula, a janela usa esta área em vez de
    /// perguntar ao monitor. Existe para o harness abrir a janela já com a área
    /// de 100/125/150% numa máquina a 100%; em produção é sempre nula.
    /// </summary>
    public static AreaEcra? AreaForcada { get; set; }
}
