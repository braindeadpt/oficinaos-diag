using System.IO;
using System.Windows;
using System.Windows.Controls;
using OficinaDiag;
using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using OficinaDiag.Views;

namespace UiShots;

internal static partial class Program
{
    /// <summary>«Verificar espionagem»: cada resultado, e o botão que chama a atenção sem dizer porquê.</summary>
    private static void CapturasEspionagem(string destino, string tema)
    {
        WatchApp espia = new("com.ispyoo", "TheTruthSpy", WatchAppKind.Spyware);
        WatchApp controlo = new("app.trackview", "TrackView", WatchAppKind.Control);

        Caso("espia", 1280, 800, [espia, controlo], true);
        Caso("espia", 960, 640, [espia], true);
        Caso("controlo", 1280, 800, [controlo], true);
        Caso("nome-trocado", 1280, 800, [new("com.exemplo.notas", "TheTruthSpy", WatchAppKind.Spyware, BySigner: true)], true);
        Caso("nada", 1280, 800, [], true);
        Caso("parcial", 1280, 800, [], true, ["com.exemplo.notas"]);
        Caso("por-verificar", 1280, 800, null, true);
        Caso("resumo", 1280, 800, [espia], false);

        void Caso(string nome, double largura, double altura, IReadOnlyList<WatchApp>? apps, bool abrir,
            IReadOnlyList<string>? porVerificar = null)
        {
            var caso = $"espionagem-{nome}-{tema}-{largura:0}";
            var relatorio = RelatorioAtual();
            relatorio.WatchApps = apps;
            relatorio.ScreenReaders = apps is null ? null : [];
            relatorio.UnverifiedApps = porVerificar ?? [];
            Capturar(() => ComRelatorio(new MainWindow(), relatorio), Path.Combine(destino, caso + ".png"), largura, altura,
                areaEcra: new OficinaDiag.Ui.AreaEcra(0, 0, largura, altura), ajustar: w =>
                {
                    var estado = (StateView)w.FindName("StateScreen");
                    // O rato da máquina não pode realçar botões nas imagens.
                    estado.IsHitTestVisible = false;
                    var botao = (Button)estado.FindName("WatchButton");
                    var pagina = (WatchView)estado.FindName("WatchPanel");
                    Verificar($"{caso}: o botão não diz o que se encontrou", botao.Content is string texto
                        && (texto == L10n.T("watch.title") || texto == L10n.T("watch.title.short")));
                    Verificar($"{caso}: o botão chama a atenção só quando há algo", Equals(botao.Tag, "ativo") == (apps?.Count > 0));
                    if (abrir)
                    {
                        botao.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        w.UpdateLayout();
                        Verificar($"{caso}: página aberta com o resultado certo", pagina.IsVisible
                            && ((TextBlock)pagina.FindName("ResultTitle")).Text == WatchPresenter.Build(relatorio).Title);
                    }
                    Verificar($"{caso}: o resumo não mostra a app", pagina.IsVisible == abrir);
                });
        }
    }
}
