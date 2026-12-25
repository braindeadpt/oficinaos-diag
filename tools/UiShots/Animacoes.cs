using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OficinaDiag;
using OficinaDiag.Components;
using OficinaDiag.Devices;
using OficinaDiag.History;
using OficinaDiag.Presentation;
using OficinaDiag.Ui;
using OficinaDiag.Views;

namespace UiShots;

internal static partial class Program
{
    /// <summary>
    /// `--filme`: grava cada animação em vários instantes, para se ver o movimento sem
    /// abrir o programa. Depende do relógio, por isso não entra nas imagens de referência.
    /// </summary>
    private static int Filmar(string destino)
    {
        L10n.Set("pt");
        SemearPerfilBalcao(destino);
        foreach (var tema in ThemeManager.All)
        {
            ThemeManager.Apply(tema);
            foreach (var (nome, criar, agir, instantes) in Cenas())
            {
                Motion.Override = false;
                var janela = AbrirPalco(criar(), nome.EndsWith("largo") ? 1760 : 1280);
                Motion.Override = true;
                try
                {
                    agir(janela);
                    var relogio = Stopwatch.StartNew();
                    foreach (var instante in instantes)
                    {
                        EsperarAte(relogio, instante);
                        GravarInstante(janela, Path.Combine(destino, $"{nome}-{tema}-{instante:0000}.png"));
                    }
                }
                finally { janela.Close(); }
            }
        }
        Motion.Override = false;
        return 0;
    }

    /// <summary>`--movimento`: só as provas das animações, sem as capturas todas.</summary>
    private static int SoMovimento(string destino)
    {
        ThemeManager.Apply(ThemeManager.Claro);
        ProvarAnimacoes(destino);
        return _falhas == 0 ? 0 : 1;
    }

    private static IEnumerable<(string Nome, Func<MainWindow> Criar, Action<MainWindow> Agir, int[] Instantes)> Cenas()
    {
        yield return ("1-ligar", () => new MainWindow(),
            w => Inicio(w).SetDevice("Samsung Galaxy S21", true), [40, 150, 330, 480, 700, 1400]);
        yield return ("2-ler", () => new MainWindow(), w =>
        {
            Inicio(w).ShowScanProgress(Leitura(20));
            Passar(900);
            Inicio(w).UpdateScanProgress(Leitura(83));
        }, [40, 250, 450, 900]);
        yield return ("3-problemas", () => ALer(100), Terminar, [40, 150, 300, 480, 700, 900, 1200, 2200]);
        yield return ("4-bateria", () => ComRelatorio(new MainWindow(), RelatorioCompleto()),
            w => AbrirArea(w, DeviceArea.Battery), [40, 200, 420, 700, 1300]);
        yield return ("4-temperatura", () => ComRelatorio(new MainWindow(), RelatorioCompleto()),
            w => AbrirArea(w, DeviceArea.Thermal), [40, 300, 700, 1300]);
        yield return ("5-reparado", ParaEntregar, w => MostrarRedesign(w, "ShowDelivery", "filme"),
            [40, 520, 640, 800, 1000, 2000]);
        yield return ("5-reparado-largo", ParaEntregar, w => MostrarRedesign(w, "ShowDelivery", "filme"),
            [40, 640, 800, 1000, 1400, 2400]);
    }

    private static HomeView Inicio(MainWindow w) => (HomeView)w.FindName("HomeScreen");

    private static ScanProgressSnapshot Leitura(double percent, bool parada = false, bool erro = false) =>
        ScanProgressoCenario(erro) with { DeviceName = "Samsung Galaxy S21", Percent = percent, StillWorking = parada };

    private static MainWindow ALer(double percent)
    {
        var w = new MainWindow();
        Inicio(w).SetDevice("Samsung Galaxy S21", true);
        Inicio(w).ShowScanProgress(Leitura(percent));
        return w;
    }

    private static void Terminar(MainWindow w)
    {
        var origem = Inicio(w).PhoneBounds(w);
        Definir(w, "_report", RelatorioCompleto());
        typeof(MainWindow).GetMethod("RefreshResults",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(w, null);
        ((StateView)w.FindName("StateScreen")).PlayReveal(origem, w);
    }

    private static MainWindow ParaEntregar()
    {
        var historico = new ScanHistory(Path.Combine(Path.GetTempPath(), $"oficinadiag-uishots-anim-{Environment.ProcessId}.jsonl"));
        if (historico.ForSerial("3B1F0A2C9D").Count == 0) historico.Add(RelatorioEntradaDgux3());
        return ComRelatorio(ComHistorico(historico), RelatorioEntregaAtual());
    }

    private static MainWindow AbrirPalco(MainWindow janela, double largura = 1280)
    {
        WindowFit.AreaForcada = new AreaEcra(0, 0, 1920, 1080);
        typeof(MainWindow).GetProperty("GerirCaixaDaJanela",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(janela, false);
        janela.WindowStartupLocation = WindowStartupLocation.Manual;
        janela.ShowInTaskbar = false;
        janela.Left = janela.Top = -20_000;
        janela.Width = largura;
        janela.Height = 800;
        janela.Show();
        janela.UpdateLayout();
        Respirar();
        WindowFit.AreaForcada = null;
        return janela;
    }

    private static void EsperarAte(Stopwatch relogio, int instante)
    {
        while (relogio.ElapsedMilliseconds < instante)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(Math.Clamp(instante - relogio.ElapsedMilliseconds, 1, 15)),
            };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
    }

    private static void Passar(int milissegundos) => EsperarAte(Stopwatch.StartNew(), milissegundos);

    private static void GravarInstante(Window janela, string ficheiro)
    {
        var raiz = (FrameworkElement)VisualTreeHelper.GetChild(janela, 0);
        var bmp = new RenderTargetBitmap((int)raiz.ActualWidth, (int)raiz.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(raiz);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(ficheiro);
        enc.Save(fs);
    }

    /// <summary>As regras do movimento: acaba sempre no estado certo, para com a leitura e pode desligar-se.</summary>
    private static void ProvarAnimacoes(string destino)
    {
        L10n.Set("pt");
        SemearPerfilBalcao(destino);
        T Peca<T>(FrameworkElement dono, string nome) where T : class => (T)dono.FindName(nome)!;

        foreach (var ligadas in new[] { true, false })
        {
            Motion.Override = ligadas;
            var modo = ligadas ? "com movimento" : "sem movimento";
            var janela = AbrirPalco(new MainWindow());
            try
            {
                var inicio = Inicio(janela);
                var telemovel = Peca<PhoneMap>(inicio, "PreviewPhone");
                var cabo = Peca<UsbCable>(inicio, "Cable");
                var apagado = Peca<UIElement>(telemovel, "Sleep");
                var luzes = Peca<UIElement>(cabo, "Lights");
                var ficha = Peca<TranslateTransform>(cabo, "PlugOffset");

                Verificar($"animação ({modo}): sem telemóvel o ecrã está apagado", apagado.IsVisible);
                inicio.SetDevice("Samsung Galaxy S21", true);
                Verificar($"animação ({modo}): ligar só anima quando o Windows deixa", ficha.HasAnimatedProperties == ligadas);
                Passar(ligadas ? 1300 : 60);
                Verificar($"animação ({modo}): depois de ligar o ecrã fica aceso e a ficha encaixada",
                    !apagado.IsVisible && ficha.Y < 1);
                inicio.SetDevice(null, false);
                Verificar($"animação ({modo}): ao desligar o ecrã apaga-se", apagado.IsVisible && ficha.Y > 20);

                inicio.SetDevice("Samsung Galaxy S21", true);
                Passar(ligadas ? 500 : 60);
                inicio.SetDevice(null, false);
                Verificar($"animação ({modo}): tirar o cabo a meio apaga logo o ecrã",
                    apagado.IsVisible && apagado.Opacity == 1 && !apagado.HasAnimatedProperties
                    && Peca<UIElement>(telemovel, "Glass").Opacity < 0.4);

                inicio.ShowScanProgress(Leitura(20));
                Passar(60);
                Verificar($"animação ({modo}): a luz corre no cabo durante a leitura", luzes.IsVisible == ligadas);
                inicio.UpdateScanProgress(Leitura(20, parada: true));
                Verificar($"animação ({modo}): a luz para quando a leitura deixa de responder", !luzes.IsVisible);
                inicio.UpdateScanProgress(Leitura(20));
                inicio.UpdateScanProgress(Leitura(20, erro: true));
                Verificar($"animação ({modo}): a luz para quando a leitura falha", !luzes.IsVisible);

                inicio.UpdateScanProgress(Leitura(50));
                Passar(100);
                inicio.UpdateScanProgress(Leitura(90));
                // 500 ms não chegavam numa máquina de CI carregada.
                Passar(ligadas ? 1300 : 60);
                Verificar($"animação ({modo}): duas percentagens seguidas não prendem a onda",
                    Peca<TranslateTransform>(telemovel, "Level").Y < 395 - 3.35 * 70);

                inicio.ShowScanProgress(Leitura(100));
                Terminar(janela);
                janela.UpdateLayout();
                var resumo = Peca<StateView>(janela, "StateScreen");
                var linhas = Descendentes<StatusRow>(resumo).Where(l => l.IsVisible).ToList();
                var marcas = Peca<Canvas>(Peca<PhoneMap>(resumo, "Map"), "MarkerLayer");
                Verificar($"animação ({modo}): os problemas acendem no fim da leitura",
                    linhas.Count > 0 && linhas.All(l => l.HasAnimatedProperties) == ligadas);
                Passar(ligadas ? 2600 : 60);
                Verificar($"animação ({modo}): problemas e marcadores ficam todos à vista",
                    linhas.All(l => l.Opacity == 1) && marcas.Children.Count > 0
                    && marcas.Children.OfType<Grid>().All(m => m.Opacity == 1) && marcas.Children.OfType<Grid>().Count() == marcas.Children.Count);

                resumo.ShowArea(DeviceArea.Battery);
                Passar(ligadas ? 1200 : 60);
                var pagina = Peca<AreaPage>(resumo, "AreaDetail");
                var interior = Peca<PhoneMap>(pagina, "InsidePhone");
                Verificar($"animação ({modo}): o raio-X mostra a carga medida",
                    Peca<UIElement>(interior, "InsideDetails").IsVisible && Peca<TextBlock>(interior, "CellValue").Text.StartsWith("82")
                    && Math.Abs(Peca<TranslateTransform>(interior, "ChargeLevel").Y - (360 - 184 * 0.82)) < 0.01);
                interior.PlayInside();
                Passar(120);
                interior.ShowInside(null);
                var frente = Peca<UIElement>(interior, "FrontDetails");
                Verificar($"animação ({modo}): sair do raio-X a meio devolve logo a frente",
                    frente.Opacity == 1 && !frente.HasAnimatedProperties);
            }
            finally { janela.Close(); }

            var entrega = AbrirPalco(ParaEntregar());
            try
            {
                var metodo = typeof(MainWindow).GetMethod("ShowDelivery",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                metodo.Invoke(entrega, null);
                var pagina = Peca<DeliveryView>(entrega, "DeliveryScreen");
                var linhas = Peca<StackPanel>(pagina, "RowsPanel");
                int Textos() => Descendentes<TextBlock>(linhas).Count();
                bool Animado() => Descendentes<TextBlock>(linhas).Any(t => t.HasAnimatedProperties);
                Verificar($"animação ({modo}): a reparação confirmada mostra antes e depois", Animado() == ligadas);
                var durante = Textos();
                Passar(ligadas ? 2200 : 60);
                Verificar($"animação ({modo}): o valor antigo sai do ecrã", Descendentes<TextBlock>(linhas).All(t => t.Opacity == 1) && (Textos() < durante) == ligadas);
                metodo.Invoke(entrega, null);
                Verificar($"animação ({modo}): voltar à entrega não repete", !Animado());
            }
            finally { entrega.Close(); }
        }
        Motion.Override = false;
        try { File.Delete(Path.Combine(Path.GetTempPath(), $"oficinadiag-uishots-anim-{Environment.ProcessId}.jsonl")); } catch { }
    }
}
