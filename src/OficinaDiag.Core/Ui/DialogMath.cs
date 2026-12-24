namespace OficinaDiag.Ui;

/// <summary>
/// Retângulo em pixéis físicos do ambiente de trabalho virtual. Com escala por
/// monitor é o único espaço comum a todos os ecrãs: a mesma unidade WPF mede
/// coisas diferentes em cada um.
/// </summary>
public readonly record struct RetanguloPx(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;

    public bool Valido =>
        Width > 0 && Height > 0
        && double.IsFinite(Left) && double.IsFinite(Top)
        && double.IsFinite(Width) && double.IsFinite(Height);
}

/// <summary>Área útil de um monitor em pixéis e a escala dele (1.5 = 150%).</summary>
public readonly record struct MonitorFisico(RetanguloPx Trabalho, double Escala, bool Principal = false);

/// <summary>Limites de um diálogo, em unidades WPF do monitor onde fica.</summary>
public readonly record struct LimitesDialogo(double MaxWidth, double MaxHeight, double MinWidth, double MinHeight);

/// <summary>Caixa gravada na configuração e a escala com que se lê.</summary>
public readonly record struct CaixaGravada(double Left, double Top, double Width, double Height);

/// <summary>Onde e com que tamanho a janela reabre.</summary>
public readonly record struct CaixaReposta(MonitorFisico Monitor, RetanguloPx Posicao, double Width, double Height);

/// <summary>A conta das janelas em monitores com escalas diferentes, sem WPF e sem P/Invoke.</summary>
public static class DialogMath
{
    private static double Sa(double escala) => escala > 0 && double.IsFinite(escala) ? escala : 1.0;

    /// <summary>
    /// O máximo nunca passa da área útil nem de um limite mais apertado já
    /// pedido; o mínimo cede ao máximo (no WPF o mínimo ganha, e os botões
    /// saíam do ecrã). Sem área fiável devolve o que foi pedido.
    /// </summary>
    public static LimitesDialogo Limites(
        MonitorFisico monitor, double minWidth, double minHeight, double maxWidth, double maxHeight)
    {
        if (!monitor.Trabalho.Valido) return new(maxWidth, maxHeight, minWidth, minHeight);
        var escala = Sa(monitor.Escala);
        var mw = Math.Min(maxWidth, monitor.Trabalho.Width / escala);
        var mh = Math.Min(maxHeight, monitor.Trabalho.Height / escala);
        return new(mw, mh, Math.Min(minWidth, mw), Math.Min(minHeight, mh));
    }

    /// <summary>
    /// Empurra a janela para dentro da área sem a mudar de sítio mais do que o
    /// preciso. Maior do que a área: fica encostada ao canto superior esquerdo,
    /// onde está o título.
    /// </summary>
    public static RetanguloPx Encostar(RetanguloPx area, RetanguloPx janela)
    {
        if (!area.Valido) return janela;
        return janela with
        {
            Left = Math.Clamp(janela.Left, area.Left, area.Left + Math.Max(0, area.Width - janela.Width)),
            Top = Math.Clamp(janela.Top, area.Top, area.Top + Math.Max(0, area.Height - janela.Height)),
        };
    }

    /// <summary>Centrada no dono (ou na área, sem dono) e sempre dentro da área.</summary>
    public static RetanguloPx Centrar(RetanguloPx area, RetanguloPx? dono, double width, double height)
    {
        var centro = dono is { Valido: true } d ? d : area;
        return Encostar(area, new RetanguloPx(
            Math.Round(centro.Left + (centro.Width - width) / 2),
            Math.Round(centro.Top + (centro.Height - height) / 2),
            width, height));
    }

    /// <summary>
    /// A posição grava-se em pixéis a dividir pela escala do monitor principal
    /// (um só espaço para todos os ecrãs, igual ao que a app antiga gravava) e o
    /// tamanho em unidades WPF, que valem o mesmo em qualquer monitor.
    /// </summary>
    public static CaixaGravada ParaGravar(RetanguloPx janela, double escalaJanela, double escalaPrincipal) =>
        new(janela.Left / Sa(escalaPrincipal), janela.Top / Sa(escalaPrincipal),
            janela.Width / Sa(escalaJanela), janela.Height / Sa(escalaJanela));

    /// <summary>
    /// O monitor ligado onde a caixa gravada ainda se vê (48 unidades nas duas
    /// direções, ou a janela inteira se for menor). Null quando o monitor já não
    /// existe. Entre vários ganha o que mostra mais.
    /// </summary>
    public static CaixaReposta? Repor(IReadOnlyList<MonitorFisico> monitores, CaixaGravada caixa)
    {
        if (!double.IsFinite(caixa.Left) || !double.IsFinite(caixa.Top)
            || !double.IsFinite(caixa.Width) || !double.IsFinite(caixa.Height)
            || caixa.Width <= 0 || caixa.Height <= 0 || monitores.Count == 0)
            return null;

        var principal = Sa(monitores.FirstOrDefault(m => m.Principal).Escala);
        CaixaReposta? melhor = null;
        var melhorArea = 0.0;
        foreach (var monitor in monitores)
        {
            var t = monitor.Trabalho;
            if (!t.Valido) continue;
            var escala = Sa(monitor.Escala);
            var r = new RetanguloPx(caixa.Left * principal, caixa.Top * principal,
                caixa.Width * escala, caixa.Height * escala);
            var x = Math.Min(r.Right, t.Right) - Math.Max(r.Left, t.Left);
            var y = Math.Min(r.Bottom, t.Bottom) - Math.Max(r.Top, t.Top);
            if (x < Math.Min(48 * escala, r.Width) || y < Math.Min(48 * escala, r.Height)) continue;
            if (x * y <= melhorArea) continue;
            melhorArea = x * y;
            melhor = new CaixaReposta(monitor, r, caixa.Width, caixa.Height);
        }
        return melhor;
    }

    /// <summary>
    /// «Mostrar ao cliente»: quanto cresce o conteúdo, desenhado para 1280×720.
    /// Nunca encolhe (a letra mínima mantém-se, o resto desloca) e pára em 1.8.
    /// </summary>
    public static double EscalaCliente(double width, double height)
    {
        var escala = Math.Min(width / 1280.0, height / 720.0);
        return double.IsFinite(escala) ? Math.Clamp(escala, 1.0, 1.8) : 1.0;
    }
}
