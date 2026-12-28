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
        // Um pedido de confirmação precisa de espaço para ler a explicação
        // e decidir mesmo na altura mínima. A margem mantém a página à vista.
        _ => Math.Min(496, Math.Max(280, width - 56)),
    };

    /// <summary>Largura da lista de áreas, medida sobre o ecrã do diagnóstico sem o assistente.</summary>
    public static double AreasWidth(double width) => width switch
    {
        >= 1800 => 300,
        >= 1200 => 268,
        >= 760 => 236,
        _ => 196,
    };

    /// <summary>Quantas medições cabem lado a lado sem apertar o texto. Resumidas são uma linha e uma barra.</summary>
    public static int MeasureColumns(double width, int count, bool brief = false) =>
        count <= 0 ? 1 : Math.Clamp((int)(width / (brief ? 190 : 260)), 1, Math.Min(4, count));

    /// <summary>
    /// Altura útil abaixo da qual as doze áreas deixam de caber com folga e o diagnóstico aperta
    /// espaços e letras. Um portátil de
    /// 1366x768, ou 1920x1080 a 125 %, fica abaixo; 1920x1080 a 100 % fica acima.
    /// </summary>
    public static bool Low(double height) => height < 725;

    /// <summary>Só com esta altura cabem os gráficos inteiros sem empurrar o resumo para fora do ecrã.</summary>
    public static bool Tall(double height) => height >= 860;
}
