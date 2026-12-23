using System.IO;
using System.Windows;
using System.Windows.Controls;
using OficinaDiag;
using OficinaDiag.Cloud;
using OficinaDiag.Components;
using OficinaDiag.Ui;
using OficinaDiag.Views;

namespace UiShots;

internal static partial class Program
{
    /// <summary>`--primeira`: só a janela da primeira utilização, capturas e provas.</summary>
    private static int SoPrimeiraUtilizacao(string destino)
    {
        L10n.Set("pt");
        foreach (var tema in ThemeManager.All)
        {
            ThemeManager.Apply(tema);
            CapturarPrimeiraUtilizacao(destino, tema);
        }
        ProvarPrimeiraJanela(destino);
        return _falhas == 0 ? 0 : 1;
    }

    /// <summary>Cada opção e cada tamanho em que a disposição muda. Deixa o config sem perfil.</summary>
    private static void CapturarPrimeiraUtilizacao(string destino, string tema)
    {
        if (File.Exists(ConfigFile(destino))) File.Delete(ConfigFile(destino));
        foreach (var (nome, largura, altura, opcao, lingua) in new[]
                 {
                     ("", 940.0, 600.0, "CardPersonal", "pt"),
                     ("-loja", 940, 600, "CardShop", "pt"),
                     ("-tecnico", 940, 600, "CardTech", "pt"),
                     ("-rato", 940, 600, "CardPersonal", "pt"),
                     ("-fr", 940, 600, "CardShop", "fr"),
                     ("-grande", 1920, 1040, "CardPersonal", "pt"),
                     ("-911", 911, 440, "CardShop", "pt"),
                     ("-min", 700, 480, "CardShop", "pt"),
                 })
        {
            L10n.Set(lingua);
            Capturar(() => new MainWindow(), Path.Combine(destino, $"firstrun-{tema}{nome}.png"), largura, altura,
                areaEcra: new AreaEcra(0, 0, 1920, 1080),
                ajustar: w =>
                {
                    var ecra = (FirstRunView)w.FindName("FirstRunScreen");
                    ((RadioButton)ecra.FindName(opcao)).IsChecked = true;
                    // O rato do computador que corre as capturas não conta; o de «-rato» é posto à mão.
                    ecra.IsHitTestVisible = false;
                    if (nome == "-rato")
                        ((RadioButton)ecra.FindName("CardShop")).SetValue((DependencyPropertyKey)typeof(UIElement).GetField(
                            "IsMouseOverPropertyKey", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!, true);
                    Verificar($"firstrun-{tema}{nome}: ecrã de primeira utilização visível", ecra.IsVisible);
                });
        }
        L10n.Set("pt");
    }

    private static void ProvarPrimeiraJanela(string destino)
    {
        ThemeManager.Apply(ThemeManager.Claro);
        if (File.Exists(ConfigFile(destino))) File.Delete(ConfigFile(destino));
        var area = new AreaEcra(0, 0, 1920, 1040);
        WindowFit.AreaForcada = area;
        try
        {
            // Fechar sem escolher: volta a perguntar, com o mesmo tamanho.
            var desistiu = AbrirEntrada();
            Verificar($"entrada: a primeira janela é pequena ({desistiu.ActualWidth:0}x{desistiu.ActualHeight:0})",
                Math.Abs(desistiu.ActualWidth - FirstRunView.WindowWidth) < 1 && Math.Abs(desistiu.ActualHeight - FirstRunView.WindowHeight) < 1);
            Fechar(desistiu);
            Verificar("entrada: fechar sem escolher não guarda o tamanho pequeno", DiagConfig.Load().WindowWidth is null);

            var janela = AbrirEntrada();
            try
            {
                var ecra = (FirstRunView)janela.FindName("FirstRunScreen");
                var telemovel = (PhoneMap)ecra.FindName("Phone");
                var opcoes = Descendentes<RadioButton>(ecra).ToList();
                Verificar("entrada: há três opções e só uma escolhida", opcoes.Count == 3 && opcoes.Count(o => o.IsChecked == true) == 1);
                Clicar((RadioButton)ecra.FindName("CardTech"));
                Verificar("entrada: a opção técnica mostra o interior, sem valores inventados",
                    ((UIElement)telemovel.FindName("InsideDetails")).IsVisible
                    && !((UIElement)telemovel.FindName("CellText")).IsVisible
                    && !((UIElement)telemovel.FindName("ProcessorTag")).IsVisible);
                Clicar((RadioButton)ecra.FindName("CardShop"));
                Verificar("entrada: a opção de loja mostra os problemas numerados",
                    ((Canvas)telemovel.FindName("MarkerLayer")).Children.Count == 2
                    && !((UIElement)telemovel.FindName("InsideDetails")).IsVisible);
                Clicar((Button)ecra.FindName("ContinueButton"));
                Respirar();
                var normal = WindowFit.TamanhoInicial(area);
                Verificar($"entrada: depois de escolher a janela cresce ({janela.ActualWidth:0}x{janela.ActualHeight:0})",
                    Math.Abs(janela.ActualWidth - normal.Width) < 1 && Math.Abs(janela.ActualHeight - normal.Height) < 1
                    && !ecra.IsVisible);
                Verificar("entrada: a janela que cresceu fica centrada no ecrã",
                    Math.Abs(janela.Left - (area.Width - janela.ActualWidth) / 2) < 1
                    && Math.Abs(janela.Top - (area.Height - janela.ActualHeight) / 2) < 1);
            }
            finally { Fechar(janela); }

            var pequeno = new AreaEcra(0, 0, 911, 440);
            WindowFit.AreaForcada = pequeno;
            if (File.Exists(ConfigFile(destino))) File.Delete(ConfigFile(destino));
            var portatil = AbrirEntrada();
            Verificar("entrada: num ecrã pequeno a primeira janela cabe inteira",
                portatil.ActualWidth <= pequeno.Width + 0.5 && portatil.ActualHeight <= pequeno.Height + 0.5);
            Fechar(portatil);
        }
        finally
        {
            WindowFit.AreaForcada = null;
            SemearPerfilBalcao(destino);
        }
    }

    private static MainWindow AbrirEntrada()
    {
        var janela = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false };
        janela.Show();
        Respirar();
        return janela;
    }
}
