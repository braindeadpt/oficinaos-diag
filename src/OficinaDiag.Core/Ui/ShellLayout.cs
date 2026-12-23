namespace OficinaDiag.Ui;

/// <summary>
/// Como o ecrã se reparte conforme a largura útil da janela, em unidades WPF.
/// Fica no Core para as medidas terem testes sem abrir janelas.
/// </summary>
public static class ShellLayout
{
    /// <summary>
    /// Largura interior a partir da qual o assistente cabe sempre ao lado do
    /// conteúdo. Uma janela de 1280 tem cerca de 1264 por dentro.
    /// </summary>
    public const double AssistantDockedFrom = 1240;

    public static bool AssistantDocked(double width) => width >= AssistantDockedFrom;

    /// <summary>Largura do assistente, fixo ao lado ou aberto por cima do conteúdo.</summary>
    public static double AssistantWidth(double width) => width switch
    {
        >= 2300 => 480,
        >= 1700 => 420,
        >= AssistantDockedFrom => 344,
        _ => Math.Min(384, Math.Max(280, width - 56)),
    };

    /// <summary>Largura da lista de áreas, medida sobre o ecrã do diagnóstico sem o assistente.</summary>
    public static double AreasWidth(double width) => width switch
    {
        >= 1800 => 300,
        >= 1200 => 268,
        >= 760 => 236,
        _ => 196,
    };

    /// <summary>Quantas medições cabem lado a lado sem apertar o texto.</summary>
    public static int MeasureColumns(double width, int count) =>
        count <= 0 ? 1 : Math.Clamp((int)(width / 260), 1, Math.Min(4, count));
}
