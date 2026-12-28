using System.IO;
using System.Windows;
using System.Windows.Controls;
using OficinaDiag;
using OficinaDiag.Cloud;
using OficinaDiag.Presentation;
using OficinaDiag.Profiles;
using OficinaDiag.Ui;

namespace UiShots;

internal static partial class Program
{
    /// <summary>Área útil dos monitores habituais, já sem a barra de tarefas e com a escala do Windows.</summary>
    private static readonly (string Nome, double Largura, double Altura)[] Monitores =
    [
        ("2560x1440 a 100%", 2560, 1400), ("1920x1080 a 100%", 1920, 1040), ("1920x1080 a 125%", 1536, 824),
        ("1920x1080 a 150%", 1280, 680), ("1366x768 a 100%", 1366, 728),
    ];

    /// <summary>
    /// `--medidas`: quanto fica fora do ecrã em cada página, em quatro línguas, com a janela no
    /// tamanho em que o programa abre. Grava o resumo de cada caso e corre a prova.
    /// </summary>
    private static int SoMedidas(string destino)
    {
        ThemeManager.Apply(ThemeManager.Claro);
        foreach (var lingua in new[] { "pt", "en", "es", "fr" })
            foreach (var perfil in new[] { "balcao", "tecnico" })
                foreach (var monitor in Monitores)
                    foreach (var (pagina, fora) in MedirPaginas(perfil, monitor.Largura, monitor.Altura, lingua,
                                 lingua == "en" ? null : destino))
                        if (fora > 0.5) Console.WriteLine($"{lingua} | {perfil} | {monitor.Nome} | {pagina}: +{fora:0}");
        ProvarSemScroll(destino);
        return _falhas == 0 ? 0 : 1;
    }

    /// <summary>O essencial de um diagnóstico vê-se sem rolar nos monitores habituais.</summary>
    private static void ProvarSemScroll(string destino)
    {
        ThemeManager.Apply(ThemeManager.Claro);
        foreach (var perfil in new[] { "balcao", "tecnico" })
            foreach (var monitor in Monitores)
            {
                var fora = MedirPaginas(perfil, monitor.Largura, monitor.Altura, "pt").Where(p => p.Fora > 0.5)
                    .Select(p => $"{p.Pagina} +{p.Fora:0}").ToList();
                Verificar($"medidas ({perfil}, {monitor.Nome}): resumo, áreas e reparação cabem sem scroll", fora.Count == 0);
                if (fora.Count > 0) Console.WriteLine($"    {string.Join(", ", fora)}");
            }
        SemearPerfilBalcao(destino);
    }

    private static List<(string Pagina, double Fora)> MedirPaginas(string perfil, double largura, double altura,
        string lingua, string? imagens = null)
    {
        L10n.Set(lingua);
        var cfg = new DiagConfig { Profile = perfil, ReportProblems = false };
        TechnicianConsent.Accept(cfg);
        var caixa = WindowFit.TamanhoInicial(new AreaEcra(0, 0, largura, altura));
        var janela = AbrirPalco(ComRelatorio(new MainWindow(), RelatorioCompleto()));
        var medidas = new List<(string, double)>();
        try
        {
            janela.Width = caixa.Width;
            janela.Height = caixa.Height;
            Medir("resumo", () => { });
            Medir("bateria", () => AbrirArea(janela, DeviceArea.Battery));
            Medir("temperatura", () => AbrirArea(janela, DeviceArea.Thermal));
            Medir("reparar", () => typeof(MainWindow).GetMethod("ShowResolver",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(janela, null));
        }
        finally
        {
            janela.Close();
            L10n.Set("pt");
        }
        return medidas;

        void Medir(string pagina, Action abrir)
        {
            abrir();
            janela.UpdateLayout();
            Respirar();
            janela.UpdateLayout();
            if (imagens is not null) GravarInstante(janela, Path.Combine(imagens, $"{pagina}-{lingua}-{perfil}-{caixa.Width:0}.png"));
            // A conversa do assistente cresce sempre; a caixa para escrever fica fora do scroll.
            foreach (var zona in Descendentes<ScrollViewer>(janela).Where(s => s.IsVisible && s.Name is not ("PART_ContentHost" or "ConversationScroll")))
                medidas.Add(($"{pagina}{(zona.Content is OficinaDiag.Components.AreaList ? " (lista)" : "")}", zona.ScrollableHeight));
        }
    }
}
