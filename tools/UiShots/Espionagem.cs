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
        ServicoEspionagem(destino, tema, espia);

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

    /// <summary>
    /// O serviço com a pessoa ao lado: a entrada, o consentimento e as três escolhas, e a prova de
    /// que «Fechar já» não deixa nada no ecrã. Nenhum passo aqui chega a falar com a Cloud.
    /// </summary>
    private static void ServicoEspionagem(string destino, string tema, WatchApp espia)
    {
        OficinaDiag.Agent.WatchService.Override = true;
        try
        {
            Passo("oferta", 1280, (_, _, _) => { });
            Passo("a-sos", 1280, (_, _, comecar) => comecar());
            Passo("a-sos", 960, (_, _, comecar) => comecar());
            Passo("consentimento", 1280, (_, painel, comecar) =>
            {
                comecar();
                Carregar(painel, "watch.service.alone.yes");
            });
            Passo("escolhas", 1280, (_, painel, _) =>
            {
                painel.BeginAgent();
                painel.BeginPrivate();
                _ = painel.ChooseAsync(L10n.T("watch.service.decide"), [L10n.T("watch.service.decide.leave"),
                    L10n.T("watch.service.decide.help"), L10n.T("watch.service.decide.clean")], default);
                Respirar();
                Verificar($"espionagem-escolhas-{tema}: nenhuma escolha se destaca",
                    Descendentes<Button>((DependencyObject)painel.FindName("Conversation")).Where(b => b.IsVisible).All(b => !Equals(b.Tag, "ativo")));
            });
            foreach (var (nome, chave) in new[] { ("apagar", "watch.service.clean.erase"), ("desligar", "watch.service.clean.off") })
                Passo(nome, 1280, (_, painel, _) =>
                {
                    painel.BeginAgent();
                    painel.BeginPrivate();
                    _ = painel.ChooseAsync(L10n.F(chave, $"{espia.Family} ({espia.Package})"),
                        [L10n.T("watch.service.clean.yes"), L10n.T("watch.service.clean.no")], default);
                    Respirar();
                });
            Passo("relatorio", 1280, (_, painel, _) =>
            {
                painel.BeginAgent();
                painel.BeginPrivate();
                _ = painel.ChooseAsync(L10n.F("watch.report.ask", $"Este telemóvel tinha a app {espia.Family} ({espia.Package}), "
                        + "que mostra a outra pessoa as mensagens e a localização. A pessoa quis tirá-la e ela saiu."),
                    [L10n.T("watch.report.save"), L10n.T("watch.report.facts"), L10n.T("watch.report.no")], default);
                Respirar();
            });
            // No ecrã estreito o «Fechar» do cabeçalho tem de fazer o mesmo que «Fechar já».
            foreach (var (botao, largura) in new[] { ("watch.service.hide", 1280), ("watch.service.alone.no", 1280), ("Fechar", 960) })
                Passo(botao == "watch.service.hide" ? "fechado" : null, largura, (janela, painel, comecar) =>
                {
                    painel.PersonSaid("Conversa de antes");
                    comecar();
                    Verificar($"espionagem-{tema}: a conversa privada não se copia nem se guarda",
                        !((FrameworkElement)painel.FindName("TranscriptActions")).IsVisible);
                    painel.AgentSaid("Mais uma mensagem privada");
                    Respirar();
                    var privadas = Descendentes<TextBox>((DependencyObject)painel.FindName("Conversation")).ToList();
                    painel.StartSelection(privadas[0], new Point(1, 1));
                    Verificar($"espionagem-{tema}: o rato não marca várias mensagens da conversa privada",
                        privadas.Count > 1 && !painel.ExtendSelection(new Point(1, 5000)) && painel.SelectedTalk() == "");
                    if (botao == "Fechar")
                    {
                        Clicar((Button)painel.FindName("CloseButton"));
                        Respirar();
                        Respirar();
                    }
                    else Carregar(painel, botao);
                    var estado = (StateView)janela.FindName("StateScreen");
                    var conversa = painel.Transcript();
                    Verificar($"espionagem-{tema}: {botao} apaga tudo e não diz porquê",
                        !((WatchView)estado.FindName("WatchPanel")).IsVisible
                        && !Equals(((Button)estado.FindName("WatchButton")).Tag, "ativo")
                        && !Descendentes<TextBox>(painel).Any(t => t.Text == L10n.T("watch.service.alone"))
                        && conversa.Contains(L10n.T("watch.service.later")) && conversa.Contains("Conversa de antes")
                        && !painel.AgentActive);
                });
        }
        finally { OficinaDiag.Agent.WatchService.Override = null; }

        static void Carregar(OficinaDiag.Components.AssistantPanel painel, string chave)
        {
            Clicar(Descendentes<Button>(painel).First(b => b.IsVisible
                && System.Windows.Automation.AutomationProperties.GetName(b) == L10n.T(chave)));
            Respirar();
            Respirar();
        }

        void Passo(string? nome, double largura, Action<Window, OficinaDiag.Components.AssistantPanel, Action> passo)
        {
            var relatorio = RelatorioAtual();
            relatorio.WatchApps = [espia];
            relatorio.ScreenReaders = [];
            relatorio.UnverifiedApps = [];
            var ficheiro = Path.Combine(destino, $"espionagem-servico-{nome ?? "sem-imagem"}-{tema}-{largura:0}.png");
            Capturar(() =>
            {
                var w = ComRelatorio(new MainWindow(), relatorio);
                Definir(w, "_reportDeviceId", "SERIAL-BANCADA");
                Definir(w, "_current", new DetectedDevice(DeviceKind.Android, "SERIAL-BANCADA", "Samsung Galaxy S21 (Android)", "ready"));
                // Só em memória: nunca se grava nem se usa, porque a prova acaba antes de falar com a Cloud.
                ((OficinaDiag.Cloud.DiagConfig)typeof(MainWindow).GetField("_config", System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Instance)!.GetValue(w)!).SetShopToken("prova", "diag");
                return w;
            }, ficheiro, largura, 800, fundoDoTema: largura > 1000, areaEcra: new OficinaDiag.Ui.AreaEcra(0, 0, largura, 800), ajustar: w =>
            {
                var estado = (StateView)w.FindName("StateScreen");
                estado.IsHitTestVisible = false;
                Clicar((Button)estado.FindName("WatchButton"));
                w.UpdateLayout();
                var pagina = (WatchView)estado.FindName("WatchPanel");
                passo(w, (OficinaDiag.Components.AssistantPanel)w.FindName("AssistantScreen"), () =>
                {
                    Clicar((Button)pagina.FindName("ServiceButton"));
                    Respirar();
                });
                Respirar();
            });
            if (nome is null) File.Delete(ficheiro);
        }
    }
}
