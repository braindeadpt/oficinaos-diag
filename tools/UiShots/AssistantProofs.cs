using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Reflection;
using OficinaDiag;
using OficinaDiag.Components;
using OficinaDiag.Presentation;
using OficinaDiag.Profiles;

namespace UiShots;

internal static partial class Program
{
    private static void CapturarProvasAssistente(string destino, string tema)
    {
        foreach (var (nome, largura, altura) in new[]
        {
            ("assistente-progresso-min", 700.0, 480.0),
            ("assistente-progresso-960", 960.0, 640.0),
        })
            Capturar(() => ComRelatorio(new MainWindow(), RelatorioCompleto()),
                System.IO.Path.Combine(destino, $"{nome}-{tema}.png"), largura, altura,
                fundoDoTema: false, areaEcra: new OficinaDiag.Ui.AreaEcra(0, 0, 1920, 1080),
                ajustar: w =>
                {
                    Respirar();
                    AbrirAssistente((MainWindow)w);
                    var painel = (AssistantPanel)w.FindName("AssistantScreen");
                    painel.BeginAgent();
                    painel.AgentSaid("Vou descarregar o sistema oficial para este computador.");
                    painel.ShowProgress(L10n.F("agent.system.progress", 43), 43);
                    Respirar();
                });

        Capturar(() => ComRelatorio(new MainWindow(), RelatorioCompleto()),
            System.IO.Path.Combine(destino, $"assistente-retoma-min-{tema}.png"), 700, 480,
            fundoDoTema: false, areaEcra: new OficinaDiag.Ui.AreaEcra(0, 0, 1920, 1080), ajustar: w =>
            {
                Respirar();
                AbrirAssistente((MainWindow)w);
                var painel = (AssistantPanel)w.FindName("AssistantScreen");
                painel.Listening = true;
                painel.PersonSaid("Como posso resolver o aquecimento?");
                painel.AgentNotice("agent.err.network", canResume: true);
                Respirar();
            });

        Capturar(() =>
            {
                var w = ComRelatorio(new MainWindow(), RelatorioCompleto());
                Definir(w, "_profile", UserProfile.Balcao);
                ((AppHeader)w.FindName("RedesignHeader")).CurrentProfile = UserProfile.Balcao;
                return w;
            }, System.IO.Path.Combine(destino, $"assistente-conversa-bancada-1366-{tema}.png"), 1366, 768,
            // Tal como em bancada-conversa, o painel opaco cobre o fundo da janela.
            fundoDoTema: false, areaEcra: new OficinaDiag.Ui.AreaEcra(0, 0, 1920, 1080), ajustar: w =>
            {
                Respirar();
                var painel = (AssistantPanel)w.FindName("AssistantScreen");
                painel.BeginAgent(onPhone: false);
                painel.PersonSaid("O que explica o aquecimento?");
                painel.AgentSaid("A temperatura registada está acima do normal. Convém verificar o aparelho depois de arrefecer.");
                painel.EndAgent();
                typeof(MainWindow).GetMethod("ShowWorkbench", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(w, [false]);
                Respirar();
            });
    }

    private static void ProvarProgressoAssistente()
    {
        Console.WriteLine("== progresso e entrada do Assistente ==");
        ThemeManager.Apply(ThemeManager.Claro);
        L10n.Set("pt");
        var janela = ComRelatorio(new MainWindow(), RelatorioCompleto());
        typeof(MainWindow).GetProperty("GerirCaixaDaJanela", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(janela, false);
        janela.WindowStartupLocation = WindowStartupLocation.Manual;
        janela.Width = 700;
        janela.Height = 480;
        Abrir(janela);
        try
        {
            Respirar();
            AbrirAssistente(janela);
            var painel = (AssistantPanel)janela.FindName("AssistantScreen");
            var conversa = (Panel)painel.FindName("Conversation");
            var caixa = (TextBox)painel.FindName("QuestionBox");
            var enviar = (Button)painel.FindName("SendButton");
            var scroll = (ScrollViewer)painel.FindName("ConversationScroll");
            bool Cabe(FrameworkElement elemento)
            {
                if (!elemento.IsVisible) return false;
                var r = elemento.TransformToAncestor(scroll).TransformBounds(
                    new Rect(0, 0, elemento.ActualWidth, elemento.ActualHeight));
                return r.Top >= -0.5 && r.Bottom <= scroll.ActualHeight + 0.5
                    && r.Left >= -0.5 && r.Right <= scroll.ActualWidth + 0.5;
            }
            bool Sugestao() => Descendentes<Button>(conversa).Any(b =>
                Enum.GetValues<AssistantTopic>().Any(t =>
                    AutomationProperties.GetName(b) == AssistantGuide.TopicText(t, false)));

            Verificar("assistente: há sugestões antes da operação", Sugestao());
            caixa.Text = "";
            Verificar("assistente: não se envia texto vazio", !enviar.IsEnabled);
            caixa.Text = "Qual é o estado da bateria?";
            Verificar("assistente: uma pergunta permite enviar", enviar.IsEnabled);
            caixa.Clear();
            painel.BeginAgent();
            painel.AgentSaid("Vou verificar o aparelho.");
            painel.ShowProgress(L10n.F("agent.system.progress", 43), 43);
            Respirar();
            Verificar("assistente: durante a operação não há sugestões iniciais", !Sugestao());
            var barra = Descendentes<ProgressBar>(conversa).Single();
            var parar = Descendentes<Button>(conversa).FirstOrDefault(b => b.Content as string == L10n.T("agent.stop"));
            Verificar("assistente: barra e Parar cabem na janela mínima", parar is not null && Cabe(barra) && Cabe(parar));
            var texto = Descendentes<TextBox>(conversa).First(t => t.Text == "Vou verificar o aparelho.");
            texto.Select(4, 9);
            painel.ShowProgress(L10n.T("agent.system.checking"));
            Respirar();
            Verificar("assistente: progresso sem medida mantém a barra e a seleção",
                ReferenceEquals(barra, Descendentes<ProgressBar>(conversa).Single()) && barra.IsIndeterminate
                && texto.SelectedText == "verificar");
            painel.ShowProgress(L10n.F("agent.system.progress", 67), 67);
            Verificar("assistente: progresso medido conserva a seleção",
                !barra.IsIndeterminate && barra.Value == 67 && texto.SelectedText == "verificar");
            painel.CanStop = false;
            Respirar();
            Verificar("assistente: não se pode parar durante a gravação",
                !Descendentes<Button>(conversa).Any(b => b.Content as string == L10n.T("agent.stop")));
            painel.CanStop = true;
            painel.Waiting = true;
            Respirar();
            Verificar("assistente: ao esperar pode parar",
                Descendentes<Button>(conversa).Any(b => b.IsVisible && b.Content as string == L10n.T("agent.stop.waiting")));
            painel.Waiting = false;
            painel.ShowProgress(null);
            Respirar();
            Verificar("assistente: terminar o passo retira a barra", !Descendentes<ProgressBar>(conversa).Any());

            var confirmacao = painel.ConfirmAsync(L10n.T("agent.confirm.owner"), CancellationToken.None);
            Respirar();
            var titulo = Descendentes<TextBlock>(conversa).FirstOrDefault(t => t.Text == L10n.T("agent.confirm.title"));
            var sim = Descendentes<Button>(conversa).FirstOrDefault(b => b.Content as string == L10n.T("agent.confirm.yes"));
            Verificar("assistente: título e Sim cabem na confirmação mínima sem deslocação manual",
                titulo is not null && sim is not null && Cabe(titulo) && Cabe(sim));
            painel.EndAgent();
            Respirar();
            Verificar("assistente: no fim regressam as sugestões e a entrada vazia fica desativada",
                !painel.AgentActive && Sugestao() && caixa.IsEnabled && !enviar.IsEnabled);
            Verificar("assistente: terminar não aceita a confirmação", confirmacao.IsCanceled);
            painel.BeginAgent();
            var apagar = painel.ConfirmAsync(L10n.F("agent.system.erase.ask", "Android 15"), CancellationToken.None);
            Respirar();
            var aviso = Descendentes<TextBlock>(conversa).First(t => t.Text == L10n.T("agent.confirm.title"));
            Verificar("assistente: o aviso de apagar começa à vista e espera a decisão", Cabe(aviso) && !apagar.IsCompleted);
            scroll.ScrollToEnd();
            Respirar();
            var nao = Descendentes<Button>(conversa).First(b => b.Content as string == L10n.T("agent.confirm.no"));
            Verificar("assistente: é possível chegar à recusa do aviso longo", Cabe(nao));
            Clicar(nao);
            Respirar();
            Verificar("assistente: a recusa de apagar chega à operação", apagar.IsCompletedSuccessfully && !apagar.Result);
            painel.EndAgent();
            Button? Retomar() => Descendentes<Button>(conversa).FirstOrDefault(b =>
                b.Content as string == L10n.T("assistant.resume"));
            painel.Listening = true;
            painel.AgentNotice("agent.err.network", canResume: true);
            Respirar();
            var retomar = Retomar();
            Verificar("assistente: a falha recuperável permite retomar à vista", retomar is not null && Cabe(retomar));
            painel.Listening = false;
            Verificar("assistente: a sessão terminada já não permite retomar", Retomar() is null);
            painel.BeginAgent();
            painel.AgentNotice("agent.err.busy", canResume: true);
            var mensagem = painel.NextMessageAsync([], CancellationToken.None);
            Respirar();
            if (Retomar() is { } acao) Clicar(acao);
            Respirar();
            Verificar("assistente: na instalação retomar envia só uma mensagem e o botão desaparece",
                mensagem.IsCompletedSuccessfully && mensagem.Result == L10n.T("assistant.resume.message") && Retomar() is null);
            painel.EndAgent();
            painel.AgentNotice("agent.err.network", canResume: true);
            painel.Listening = false;
            painel.Listening = true;
            Verificar("assistente: uma sessão nova não reativa um aviso antigo", Retomar() is null);
            painel.AgentNotice("agent.err.busy", canResume: true);
            painel.SetContext(null, null, false, false, false);
            Verificar("assistente: desligar o telemóvel invalida a retoma", Retomar() is null);
        }
        finally { Fechar(janela); }
    }
}
