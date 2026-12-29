using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);

    /// <summary>
    /// A seleção com o rato e o teclado do Windows, e o que se vê no ecrã. Ler só o texto marcado
    /// não chegava: as mensagens ficavam marcadas e nada aparecia pintado.
    /// </summary>
    private static void ProvarSelecaoComRato()
    {
        Console.WriteLine("== seleção da conversa com o rato ==");
        const uint premir = 0x0002, largar = 0x0004;
        const byte control = 0x11;
        ThemeManager.Apply(ThemeManager.Claro);
        L10n.Set("pt");
        var janela = ComRelatorio(new MainWindow(), RelatorioCompleto());
        typeof(MainWindow).GetProperty("GerirCaixaDaJanela", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(janela, false);
        janela.WindowStartupLocation = WindowStartupLocation.Manual;
        janela.Width = 1366;
        janela.Height = 768;
        janela.Left = janela.Top = 40;
        janela.Topmost = true;
        try
        {
            janela.Show();
            SetForegroundWindow(new WindowInteropHelper(janela).Handle);
            janela.Activate();
            Respirar();
            AbrirAssistente(janela);
            var painel = (AssistantPanel)janela.FindName("AssistantScreen");
            painel.BeginAgent(onPhone: false);
            painel.PersonSaid("primeira mensagem da pessoa");
            painel.AgentSaid("segunda mensagem, da IA");
            painel.PersonSaid("terceira mensagem da pessoa");
            painel.EndAgent();
            Respirar();
            var conversa = (FrameworkElement)painel.FindName("Conversation");
            var mensagens = Descendentes<TextBox>(conversa).ToList();
            mensagens[^1].BringIntoView();
            Esperar();

            void Esperar()
            {
                Thread.Sleep(40);
                Respirar();
            }
            void Rato(TextBox mensagem, int letra)
            {
                var sitio = mensagem.GetRectFromCharacterIndex(letra);
                var ecra = mensagem.PointToScreen(new Point(sitio.X + 1, sitio.Y + sitio.Height / 2));
                SetCursorPos((int)ecra.X, (int)ecra.Y);
                Esperar();
            }
            void Botao(uint estado)
            {
                mouse_event(estado, 0, 0, 0, UIntPtr.Zero);
                Esperar();
            }
            void Ctrl(byte tecla)
            {
                keybd_event(control, 0, 0, UIntPtr.Zero);
                keybd_event(tecla, 0, 0, UIntPtr.Zero);
                keybd_event(tecla, 0, KeyUp, UIntPtr.Zero);
                keybd_event(control, 0, KeyUp, UIntPtr.Zero);
                Esperar();
            }
            byte[] Foto(TextBox mensagem)
            {
                int w = (int)mensagem.ActualWidth, h = (int)mensagem.ActualHeight;
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                    dc.DrawRectangle(new VisualBrush(mensagem) { Stretch = Stretch.None }, null, new Rect(0, 0, w, h));
                var imagem = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                imagem.Render(visual);
                var pontos = new byte[w * h * 4];
                imagem.CopyPixels(pontos, w * 4, 0);
                return pontos;
            }
            var limpas = mensagens.Select(Foto).ToList();
            // O texto marcado pinta o fundo: muda muito mais do que um cursor a piscar.
            int Cor(int i) => Foto(mensagens[i]).Chunk(4).Zip(limpas[i].Chunk(4)).Count(p => !p.First.SequenceEqual(p.Second));
            bool Pintada(int i) => Cor(i) > mensagens[i].Text.Length * 20;
            string Estado() => string.Join(" | ", mensagens.Select((m, i) => $"«{m.SelectedText}» {(Pintada(i) ? "pintada" : "sem cor")}"));

            // Sem a janela à frente, o rato e as teclas iam para outra: a falha fica com a razão à vista.
            Verificar("assistente: a janela da prova do rato está à frente", janela.IsActive);
            Rato(mensagens[0], 9);
            Botao(premir);
            Rato(mensagens[0], 14);
            Rato(mensagens[1], 4);
            var parte = Cor(1);
            Rato(mensagens[2], 8);
            Botao(largar);
            Console.WriteLine($"  alargar: {parte} -> {Cor(1)} pontos");
            Verificar("assistente: a cor acompanha o rato quando a seleção de uma mensagem cresce", parte > 0 && Cor(1) > parte * 3);
            Console.WriteLine($"  arrastar: {Estado()}");
            Verificar("assistente: com o rato do Windows, arrastar marca as três mensagens",
                mensagens.Count == 3 && mensagens[0].SelectedText == "mensagem da pessoa"
                && mensagens[1].SelectedText == mensagens[1].Text && mensagens[2].SelectedText == "terceira");
            Verificar("assistente: todas as mensagens marcadas com o rato se veem marcadas", mensagens.Select((_, i) => Pintada(i)).All(p => p));

            Clipboard.Clear();
            Ctrl((byte)'C');
            Verificar("assistente: Ctrl+C no teclado copia o que se marcou com o rato",
                Clipboard.GetText() == painel.SelectedTalk() && Clipboard.GetText().Contains("segunda mensagem, da IA"));

            Rato(mensagens[1], 2);
            Botao(premir);
            Botao(largar);
            Console.WriteLine($"  carregar: {Estado()}");
            Verificar("assistente: carregar outra vez tira a cor a todas as mensagens",
                mensagens.All(m => m.SelectionLength == 0) && !mensagens.Select((_, i) => Pintada(i)).Any(p => p));

            Ctrl((byte)'A');
            Console.WriteLine($"  Ctrl+A: {Estado()}");
            Verificar("assistente: Ctrl+A no teclado marca a conversa toda e vê-se", mensagens.Select((_, i) => Pintada(i)).All(p => p));
        }
        finally
        {
            mouse_event(largar, 0, 0, 0, UIntPtr.Zero);
            Fechar(janela);
        }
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
