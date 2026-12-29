using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OficinaDiag;
using OficinaDiag.Cloud;
using OficinaDiag.Components;
using OficinaDiag.Devices;
using OficinaDiag.History;
using OficinaDiag.Presentation;
using OficinaDiag.Profiles;
using OficinaDiag.Views;
using OficinaDiag.Zones;
using OficinaDiag.Log;
using QRCoder;

namespace UiShots;

/// <summary>
/// Tira capturas das janelas reais em cada tema, para a verificação visual
/// deixar de depender de alguém com um Windows à frente.
///
/// Corre no CI (windows-2022) e grava PNGs que são publicados como artefacto
/// do run. Renderiza o conteúdo da janela com RenderTargetBitmap: não precisa
/// de desktop interactivo nem de ecrã, e o que sai é o layout a sério — os
/// templates, os DynamicResource e as fontes do tema.
///
/// O foco do teclado só aparece se a janela conseguir receber foco; numa
/// sessão sem desktop isso pode não acontecer, e nesse caso o log diz
/// "foco: não" e o PNG não serve para julgar esse ponto.
/// </summary>
internal static partial class Program
{
    private static int _falhas;

    // Onde este run deixa o registo das verificações que correu, uma por
    // linha. O `tools/proofs-check.mjs` compara-o com as declaradas no
    // código: um `[OK]` que não aparece é uma prova saltada, e essa é a
    // forma que as três provas falsas desta série tiveram.
    private static string? _provas;

    // O fecho do harness é o `Terminar` de produção, chamado no fim do
    // `Corpo`. O vigia só dispara se ele não fechar nada (mutante) — é isso
    // que distingue «fechou o `Shutdown`» de «o harness fechou-se sozinho».
    private static volatile bool _terminouPorProducao;
    private static volatile bool _fimForcado;

    // O instante em que esta corrida arrancou — metade do critério de posse
    // do servidor adb no fecho (a outra metade é o caminho): um servidor
    // mais velho que a corrida não é desta corrida, mesmo que o binário
    // seja o mesmo (resto de um run anterior morto a meio, por exemplo).
    private static readonly DateTime _inicioDaCorrida = DateTime.Now;

    private static readonly MethodInfo OnClickDeBotao =
        typeof(ButtonBase).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance)!;

    // Onde está o harness agora. Um run pendurado não diz nada no log — com um
    // vigia, o vigia diz exatamente onde e fecha o processo, em vez de deixar o
    // job a arder até ao limite do GitHub.
    private static volatile string _marcador = "(arranque)";

    private static void Marcar(string onde)
    {
        _marcador = onde;
        Console.WriteLine($"  - {onde}");
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder nome, int max);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    private static readonly uint MeuPid = (uint)Environment.ProcessId;

    /// <summary>
    /// O `#32770` do **nosso** processo. Um `FindWindow("#32770", null)` apanha
    /// o primeiro diálogo do sistema que apareça no runner — aconteceu com um
    /// «Windows created a temporary paging file…»: o responder respondeu a esse
    /// e o `MessageBox` da app ficou aberto a bloquear a thread da UI até ao
    /// vigia. Filtrar pelo PID é o que torna isto determinístico.
    /// </summary>
    private static IntPtr DialogoDaApp() => DialogosDaApp().FirstOrDefault();

    /// <summary>Todos os `#32770` visíveis do nosso PID — contar é a prova da pilha de prompts.</summary>
    private static List<IntPtr> DialogosDaApp()
    {
        var encontrados = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            var nome = new StringBuilder(16);
            GetClassName(hwnd, nome, nome.Capacity);
            if (nome.ToString() != "#32770") return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != MeuPid) return true;
            encontrados.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return encontrados;
    }

    private const uint KeyUp = 0x0002;
    private const byte VkMenu = 0x12; // Alt
    private const uint WmCommand = 0x0111;
    private const uint WmClose = 0x0010;
    private const int IdYes = 6;
    private const int IdNo = 7;
    private const int IdOk = 1;

    [STAThread]
    private static int Main(string[] args)
    {
        var destino = args.Length > 0 && !args[0].StartsWith("--") ? args[0] : "out-store/ui-shots";
        // `--baselines <dir>`: compara cada PNG gravado com o da pasta e falha
        // quando a imagem se afasta do que estava aprovado (baselines visuais).
        string? baselines = null;
        for (var i = 0; i < args.Length - 1; i++)
            if (args[i] == "--baselines") baselines = args[i + 1];
        var filme = args.Contains("--filme");
        var soMovimento = args.Contains("--movimento");
        // As capturas são do estado final: o movimento tem provas próprias.
        OficinaDiag.Components.Motion.Override = false;
        // A oferta de Natal tem capturas próprias; as outras não podem mudar
        // sozinhas no dia em que ela acaba.
        OficinaDiag.Cloud.ChristmasOffer.Override = false;
        Directory.CreateDirectory(destino);
        // O servidor adb é um singleton na porta 5037 que qualquer comando
        // arranca sozinho — e fica vivo depois de a app fechar (foi o adb
        // órfão que o dono apanhou de madrugada). A sonda do arranque é só
        // informativa: a posse decide-se no fecho, pelo caminho completo do
        // executável e pelo nascimento do processo — porque um servidor
        // pré-existente pode morrer a meio do run e o cliente do harness
        // faz nascer outro a partir do binário desta pasta, e esse sim é
        // nosso (foi o órfão das 16:01: a sonda binária escondia-o).
        // O fecho regista-se no ProcessExit e não depois do app.Run(): o
        // vigia mata um harness pendurado com Environment.Exit, que salta
        // por cima de qualquer código do Main — e é exatamente o run
        // pendurado que não pode deixar o daemon órfão para trás.
        switch (ServidorAdbVivo())
        {
            case true:
                Console.WriteLine("  - sonda: existia um servidor adb na 5037 no arranque (informativo — a posse decide-se no fecho)");
                break;
            case false:
                Console.WriteLine("  - sonda: não existia servidor adb na 5037 no arranque (informativo — a posse decide-se no fecho)");
                break;
            default:
                Console.WriteLine("  - sonda: não foi possível saber se existia servidor adb na 5037 (informativo — a posse decide-se no fecho)");
                break;
        }
        AppDomain.CurrentDomain.ProcessExit += (_, _) => FecharServidorAdbProprio();
        _provas = Path.Combine(destino, "provas.txt");
        try { File.Delete(_provas); } catch { }
        File.WriteAllText(_provas, "");

        // O config do harness vive na pasta de saída: o GUARDAR das Opções
        // grava-o, e o config de quem corre isto não pode ser o alvo.
        DiagConfig.RedirectTo(Path.Combine(destino, "config"));

        // O log da rede vai para o artefacto antes de o `App` escrever a
        // primeira linha (`log.appstart`, no `OnStartup`).
        var logUi = Path.Combine(destino, "diag.log");
        AppLog.RedirectTo(logUi);

        // O `App` a sério, e não uma `Application` paralela. O handler global
        // (`DispatcherUnhandledException` → `RegistarFalha` → `Falhou`) é o
        // caminho que escondeu o checklist morto durante dois lotes; com uma
        // `Application` própria, o harness provava o efeito do `Falhou` mas
        // nunca quem lá chega. As três vias (UI, background, fatal) passam a
        // ser as do `App`, e o `MainWindow` que ele abre no `OnStartup` é a
        // janela onde o handler cai — é nela que corre a prova de produção.
        // O `App.xaml` não traz recursos nem `StartupUri` (os temas entram pelo
        // `ThemeManager`), por isso basta instanciá-lo: o `OnStartup` dele é que
        // faz o resto, incluindo abrir a `MainWindow`.
        // Sem rede de actualização: o botão ATUALIZAR aparecia a meio das
        // capturas conforme o GitHub respondia, e os baselines ficavam ao sabor
        // do minuto do run. As provas de update injetam `_update` à mão.
        UpdateChecker.VerificarAtualizacao = false;
        // Os aparelhos sintéticos das provas são «ready»: sem isto o scan
        // automático do Início disparava dentro do harness e o consentimento
        // do bugreport pendurava o run — foi o que o
        // vigia apanhou em «dois telemóveis no seletor». Em produção a flag
        // fica sempre ligada; aqui o scan continua a ser clicado à mão.
        typeof(MainWindow).GetField("_autoScanAoLigar", BindingFlags.NonPublic | BindingFlags.Static)!
            .SetValue(null, false);
        var app = new OficinaDiag.App();
        // O `App` deixa o WPF fechar quando a última janela sai; aqui há janelas
        // a abrir e a fechar todo o tempo e o fim é explícito.
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        // Um clique real chega dentro de uma operação do dispatcher, onde o
        // SynchronizationContext é o do WPF. Este `Main` corre fora do loop, e
        // sem isto as continuações dos handlers async caíam no thread pool:
        // o `Start_Click` da bancada escrevia num TextBlock de outra thread e
        // rebentava o processo — bug que só existia no harness.
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        new Thread(() =>
        {
            // O harness já leva mais de três minutos numa máquina local com
            // disco/antivírus lento: o vigia é para deadlock, não para impor
            // uma duração total que as próprias capturas novas ultrapassam.
            Thread.Sleep(TimeSpan.FromSeconds(300));
            Console.WriteLine($"[FALHA] harness pendurado em: {_marcador}");
            Console.Out.Flush();
            Environment.Exit(4);
        }) { IsBackground = true }.Start();
        // `Application.Run` e não um `Main` a empurrar frames: é o modelo em
        // que a app real corre e o que faz uma janela contar como diálogo.
        // Sem loop, o `DialogResult` do APLICAR/GUARDAR/OK rebentava, e por isso
        // o lado que escreve dados nunca tinha prova nenhuma. O corpo entra na
        // fila antes de o loop arrancar — a fila só é servida dentro do `Run`,
        // por isso não há corrida entre os dois.
        var codigo = 1;
        app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            try { codigo = filme ? Filmar(destino) : soMovimento ? SoMovimento(destino)
                : args.Contains("--medidas") ? SoMedidas(destino)
                : args.Contains("--primeira") ? SoPrimeiraUtilizacao(destino) : Corpo(destino, logUi, baselines); }
            catch (Exception ex)
            {
                // Um corpo que rebenta saía com exit 1 e **nenhuma** linha
                // `[FALHA]` — ficava um vermelho sem dono, e um mutante que só
                // mata o harness não se distinguia de um verde. Diz-se o que
                // rebentou e corre-se a verificação que disto é dona.
                Anotar("UI", ex);
                Console.WriteLine($"  [FALHA] o corpo do harness rebentou: {ex.GetType().Name}: {ex.Message}");
                try { VerificarUiSemExcecoes(logUi); } catch { }
                codigo = 1;
            }
            // Se o `Terminar` de produção chegou a correr, quem fecha é ele —
            // ou o vigia, que marca `_fimForcado`. Fechar aqui escondia o
            // defeito que a prova procura: um `Terminar` inerte nunca chegava
            // a fazer disparar o vigia, e a app fechava-se por fora com todos
            // os sinais a dizer «fechou bem». Aqui só se fecha o que ficou
            // aberto por o corpo ter rebentado antes do último passo.
            finally
            {
                if (!_terminouPorProducao && !app.Dispatcher.HasShutdownStarted) app.Shutdown();
            }
        }));
        app.Run();
        // Só se o `Terminar` de produção chegou a correr: se o corpo rebentou
        // antes, isto não diz nada e não vale uma falha a mais.
        if (_terminouPorProducao)
            Verificar("produção: o Terminar por omissão fechou a aplicação (sem vigia)",
                !_fimForcado && app.Dispatcher.HasShutdownStarted);
        if (_falhas > 0) Console.WriteLine($"FALHAS: {_falhas}");
        return _falhas == 0 ? codigo : 1;
    }

    /// <summary>
    /// Sonda passiva da porta do servidor adb na tabela TCP do sistema —
    /// sem ligação nem espera. Um connect descartado à pressa (a versão
    /// anterior) deixava a tarefa do ConnectAsync falhar sem observador
    /// quando o Wait expirava: a exceção ressurgia no finalizador como
    /// «I/O operation aborted» e reprovava a verificação do log. Ler a
    /// tabela de listeners não cria tarefa nenhuma e não arranca daemon,
    /// ao contrário de qualquer comando adb. O resultado é tri-estado:
    /// «existia», «não existia» e «não foi possível saber» (a consulta
    /// falhou) — o log do arranque distingue os três em vez de afirmar
    /// o que não sabe. Como a sonda é só informativa, a direção da dúvida
    /// já não decide nada: a posse é sempre do fecho.
    /// </summary>
    private static bool? ServidorAdbVivo()
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties()
                .GetActiveTcpListeners()
                .Any(listener => listener.Port == 5037);
        }
        catch { return null; }
    }

    /// <summary>
    /// Mata só os adb.exe que são desta corrida — dois testes, nunca o nome
    /// sozinho: o caminho completo do executável tem de ser o platform-tools
    /// desta pasta (nem o adb do Android Studio/scrcpy/OficinaDiag instalado
    /// nem o de outro build) e o processo tem de ter nascido depois de a
    /// corrida arrancar. O nascimento é o que distingue corridas que
    /// partilham a mesma pasta: um servidor mais velho que esta corrida —
    /// resto de um run anterior morto a meio, ou um que estivesse a servir
    /// outra corrida já ativa — fica intacto, e um renascido a meio desta
    /// corrida (o órfão das 16:01) nasce depois e é fechado. Limite aceite
    /// com o dono: com duas corridas concorrentes da mesma pasta, a mais
    /// antiga pode fechar um servidor que tenha nascido na mais recente —
    /// o nascimento não atribui a corrida, só a compara com o arranque.
    /// Aceite porque corridas concorrentes não são suportadas (já
    /// interferem pelo config partilhado, pelas provas de foco e pelos
    /// baselines) e o estrago é benigno: o servidor é sem estado e
    /// renasce transparentemente no comando seguinte. É essa mesma
    /// ausência de estado que torna o abate direto suficiente — e ele
    /// não pode pendurar à espera de um daemon catatónico.
    /// </summary>
    private static void FecharServidorAdbProprio()
    {
        string? nosso = null;
        try
        {
            nosso = Path.GetFullPath(
                Path.Combine(AppContext.BaseDirectory, PackagePaths.AdbRelativePath));
        }
        catch { }
        if (nosso is null || !File.Exists(nosso)) return;
        var fechado = false;
        foreach (var p in Process.GetProcessesByName("adb"))
        {
            try
            {
                var path = p.MainModule?.FileName;
                if (path is null
                    || !string.Equals(Path.GetFullPath(path), nosso, StringComparison.OrdinalIgnoreCase))
                    continue;
                // Um nascimento ilegível lança e cai no catch — na dúvida
                // não se mata nada, como no critério do caminho.
                if (p.StartTime > _inicioDaCorrida)
                {
                    p.Kill(entireProcessTree: true);
                    fechado = true;
                }
            }
            catch { /* o processo saiu entre a enumeração e a leitura — ignora */ }
            finally { p.Dispose(); }
        }
        if (fechado) Console.WriteLine("  - servidor adb arrancado pelo harness: fechado");
    }

    /// <summary>
    /// O corpo do harness — capturas e provas — já dentro do loop do
    /// `Application.Run`, para os modais poderem ser dirigidos de dentro.
    /// </summary>
    private static int Corpo(string destino, string logUi, string? baselines)
    {
        L10n.Set("pt");

        var relatorio = RelatorioAtual();
        var anterior = RelatorioAnterior();
        var entregaAtual = RelatorioEntregaAtual();
        // Histórico emprestado para o antes/agora do Entregar — nunca o ficheiro
        // real de quem corre o harness e nunca dentro da pasta das capturas.
        var historicoDgux3Path = Path.Combine(Path.GetTempPath(),
            $"oficinadiag-uishots-dgux3-{Environment.ProcessId}.jsonl");
        try { File.Delete(historicoDgux3Path); } catch { }
        var historicoDgux3 = new ScanHistory(historicoDgux3Path);
        historicoDgux3.Add(RelatorioEntradaDgux3());

        foreach (var tema in ThemeManager.All)
        {
            ThemeManager.Apply(tema);
            Console.WriteLine($"== tema {tema} ==");

            // A área injectada simula um monitor de 1280×800 mesmo num runner
            // mais pequeno: a captura pedida é determinística e não depende da
            // resolução física do agente do CI.
            var areaPrincipal = new OficinaDiag.Ui.AreaEcra(0, 0, 1280, 800);
            // DG-UX4: primeira utilização — sem perfil no config o overlay cobre
            // o shell. Captura-se primeiro e semeia-se o perfil logo a seguir,
            // para as restantes capturas verem a app já em uso.
            CapturarPrimeiraUtilizacao(destino, tema);
            SemearPerfilBalcao(destino);
            Capturar(() => new MainWindow(), Path.Combine(destino, $"main-{tema}.png"), 1280, 800,
                areaEcra: areaPrincipal);
            // 700x480 é o MinWidth/MinHeight: é onde o header estoura, se estourar.
            Capturar(() => new MainWindow(), Path.Combine(destino, $"main-{tema}-min.png"), 700, 480,
                areaEcra: areaPrincipal);
            Capturar(() => ComRelatorio(new MainWindow(), relatorio),
                Path.Combine(destino, $"estado-{tema}.png"), 1280, 800,
                areaEcra: areaPrincipal);
            Capturar(() => ComRelatorio(new MainWindow(), relatorio),
                Path.Combine(destino, $"estado-{tema}-960.png"), 960, 640,
                areaEcra: areaPrincipal);
            // Largura mínima: a coluna do mapa passa para cima em vez de
            // empurrar o conteúdo para fora — o wrap das maquetas.
            Capturar(() => ComRelatorio(new MainWindow(), relatorio),
                Path.Combine(destino, $"estado-{tema}-min.png"), 700, 480,
                areaEcra: areaPrincipal);
            // Diagnóstico por áreas e Assistente IA, nos tamanhos em que a
            // disposição muda: 911×440 é um portátil de 1366×768 a 150 %.
            foreach (var (nome, largura, altura, perfil, preparar) in new (string, double, double, UserProfile, Action<MainWindow>?)[]
            {
                ("diagnostico-resumo-1920", 1920, 1040, UserProfile.Balcao, null),
                ("diagnostico-resumo-1440", 1440, 860, UserProfile.Balcao, null),
                ("diagnostico-resumo-911", 911, 440, UserProfile.Balcao, null),
                ("diagnostico-particular", 1280, 800, UserProfile.Particular, null),
                ("diagnostico-bateria", 1280, 800, UserProfile.Balcao, w => AbrirArea(w, DeviceArea.Battery)),
                ("diagnostico-temperatura-tecnico", 1440, 860, UserProfile.Tecnico, w => AbrirArea(w, DeviceArea.Thermal)),
                ("diagnostico-sistema", 1280, 800, UserProfile.Balcao, w => AbrirArea(w, DeviceArea.System)),
                ("diagnostico-seguranca-min", 700, 480, UserProfile.Tecnico, w => AbrirArea(w, DeviceArea.Security)),
                ("assistente-resposta", 1440, 860, UserProfile.Balcao, w => Perguntar(w, AssistantTopic.Hot)),
                ("assistente-aberto-960", 960, 640, UserProfile.Balcao, w => { AbrirAssistente(w); Perguntar(w, AssistantTopic.Slow); }),
                ("assistente-aberto-min", 700, 480, UserProfile.Particular, AbrirAssistente),
                ("assistente-agente", 1440, 860, UserProfile.Balcao, w => MostrarAgente(w)),
                ("assistente-aberto-agente-min", 700, 480, UserProfile.Particular, w => { AbrirAssistente(w); MostrarAgente(w); }),
            })
                Capturar(() =>
                    {
                        var w = ComRelatorio(new MainWindow(), RelatorioCompleto());
                        Definir(w, "_profile", perfil);
                        ((AppHeader)w.FindName("RedesignHeader")).CurrentProfile = perfil;
                        return w;
                    },
                    Path.Combine(destino, $"{nome}-{tema}.png"), largura, altura,
                    // Com o assistente por cima, o véu escurece o fundo do tema.
                    fundoDoTema: !nome.StartsWith("assistente-aberto", StringComparison.Ordinal),
                    areaEcra: new OficinaDiag.Ui.AreaEcra(0, 0, 1920, 1080),
                    ajustar: w => { Respirar(); preparar?.Invoke((MainWindow)w); });
            OficinaDiag.Cloud.ChristmasOffer.Override = true;
            foreach (var (nome, largura, altura) in new[]
            {
                ("assistente-oferta", 1440.0, 860.0),
                ("assistente-oferta-min", 700.0, 480.0),
            })
                Capturar(() =>
                    {
                        var w = ComRelatorio(new MainWindow(), RelatorioCompleto());
                        Definir(w, "_profile", UserProfile.Balcao);
                        ((AppHeader)w.FindName("RedesignHeader")).CurrentProfile = UserProfile.Balcao;
                        return w;
                    },
                    Path.Combine(destino, $"{nome}-{tema}.png"), largura, altura,
                    fundoDoTema: largura > 1000,
                    areaEcra: new OficinaDiag.Ui.AreaEcra(0, 0, 1920, 1080),
                    ajustar: w =>
                    {
                        Respirar();
                        if (largura < 1000) AbrirAssistente((MainWindow)w);
                        ((w.FindName("AssistantScreen") as AssistantPanel)?.FindName("ConversationScroll")
                            as ScrollViewer)?.ScrollToEnd();
                        Respirar();
                    });
            OficinaDiag.Cloud.ChristmasOffer.Override = false;
            CapturarProvasAssistente(destino, tema);
            CapturarRepararEntregar(destino, tema, areaPrincipal, relatorio);
            // DG-UX3: os três ecrãs novos dentro da janela real, não como
            // controlos soltos — assim a captura inclui header/nav/estado.
            Capturar(() => ComRelatorio(ComHistorico(historicoDgux3), relatorio),
                Path.Combine(destino, $"checklist-zonas-{tema}.png"), 1280, 800,
                areaEcra: areaPrincipal,
                ajustar: w => MostrarRedesign(w, "ShowZoneChecklist", $"checklist-zonas-{tema}"));
            Capturar(() => ComRelatorio(ComHistorico(historicoDgux3), relatorio),
                Path.Combine(destino, $"resolver-{tema}.png"), 1280, 800,
                areaEcra: areaPrincipal,
                ajustar: w => MostrarRedesign(w, "ShowResolver", $"resolver-{tema}"));
            Capturar(() => ComRelatorio(ComHistorico(historicoDgux3), entregaAtual),
                Path.Combine(destino, $"entregar-{tema}.png"), 1280, 800,
                areaEcra: areaPrincipal,
                ajustar: w => MostrarRedesign(w, "ShowDelivery", $"entregar-{tema}"));
            Capturar(() => ComRelatorio(ComHistorico(historicoDgux3), entregaAtual),
                Path.Combine(destino, $"entregar-{tema}-min.png"), 700, 480,
                areaEcra: areaPrincipal,
                ajustar: w => MostrarRedesign(w, "ShowDelivery", $"entregar-{tema}-min"));
            // Largura mínima nos outros dois ecrãs novos: foi aqui que o
            // título do Entregar apareceu cortado — o StackPanel horizontal
            // media o texto com largura infinita e o Wrap nunca chegava a
            // quebrar.
            Capturar(() => ComRelatorio(ComHistorico(historicoDgux3), relatorio),
                Path.Combine(destino, $"resolver-{tema}-min.png"), 700, 480,
                areaEcra: areaPrincipal,
                ajustar: w => MostrarRedesign(w, "ShowResolver", $"resolver-{tema}-min"));
            // Uma peça do sistema que falha sem parar, e um telemóvel sem nada a resolver.
            var semProblemas = RelatorioComFalhas();
            semProblemas.Remove("logs.crashes");
            semProblemas.Remove("battery.cycles");
            foreach (var (nome, origem) in new[] { ("resolver-nfc", RelatorioComFalhas()), ("resolver-limpo", semProblemas) })
            {
                Capturar(() => ComRelatorio(ComHistorico(historicoDgux3), origem),
                    Path.Combine(destino, $"{nome}-{tema}.png"), 1280, 800,
                    areaEcra: areaPrincipal,
                    ajustar: w => MostrarRedesign(w, "ShowResolver", $"{nome}-{tema}"));
                Capturar(() => ComRelatorio(ComHistorico(historicoDgux3), origem),
                    Path.Combine(destino, $"{nome}-{tema}-min.png"), 700, 480,
                    areaEcra: areaPrincipal,
                    ajustar: w => MostrarRedesign(w, "ShowResolver", $"{nome}-{tema}-min"));
            }
            Capturar(() => ComRelatorio(ComHistorico(historicoDgux3), relatorio),
                Path.Combine(destino, $"checklist-zonas-{tema}-min.png"), 700, 480,
                areaEcra: areaPrincipal,
                ajustar: w => MostrarRedesign(w, "ShowZoneChecklist", $"checklist-zonas-{tema}-min"));
            // DG-UX4: separador Instalar — Coruja e TV Bela dentro da janela real.
            Capturar(() => ComRelatorio(ComHistorico(historicoDgux3), relatorio),
                Path.Combine(destino, $"instalar-{tema}.png"), 1280, 800,
                areaEcra: areaPrincipal,
                ajustar: w => MostrarRedesign(w, "ShowInstall", $"instalar-{tema}"));
            Capturar(() => ComRelatorio(ComHistorico(historicoDgux3), relatorio),
                Path.Combine(destino, $"instalar-{tema}-min.png"), 700, 480,
                areaEcra: areaPrincipal,
                ajustar: w => MostrarRedesign(w, "ShowInstall", $"instalar-{tema}-min"));
            // Android velho de gaveta — o caso principal da Coruja: o aviso de
            // «precisa de Android 9» aparece e o botão fica desligado.
            Capturar(() => ComRelatorio(ComHistorico(historicoDgux3), RelatorioAndroidVelho()),
                Path.Combine(destino, $"instalar-tooold-{tema}.png"), 1280, 800,
                areaEcra: areaPrincipal,
                ajustar: w =>
                {
                    MostrarRedesign(w, "ShowInstall", $"instalar-tooold-{tema}");
                    var botao = (w.FindName("InstallScreen") as OficinaDiag.Views.InstallView)
                        ?.FindName("InstallButton") as Button;
                    Verificar($"instalar-tooold-{tema}: botão instalar desligado com Android velho",
                        botao?.IsEnabled == false);
                });
            // DG-6b: a linha de compatibilidade do cartão Coruja com dados
            // fictícios injetados — o harness não tem Cloud, por isso cada
            // estado é escrito à mão como a MainWindow o compõe.
            foreach (var (estado, linha) in new (string, string)[]
            {
                ("confirmado", L10n.F("install.compat.confirmado", 3)),
                ("instalado", L10n.F("install.compat.instalado", 1)),
                ("problemas", L10n.F("install.compat.instalado", 2) + " "
                    + L10n.F("install.compat.problems",
                        L10n.T("coruja.try.motive.chamada_nao_saiu") + "; " + L10n.T("coruja.try.motive.nao_tocou"))),
                ("semdados", L10n.T("install.compat.semdados")),
            })
            {
                Capturar(() => ComRelatorio(ComHistorico(historicoDgux3), relatorio),
                    Path.Combine(destino, $"instalar-compat-{estado}-{tema}.png"), 1280, 800,
                    areaEcra: areaPrincipal,
                    ajustar: w =>
                    {
                        MostrarRedesign(w, "ShowInstall", $"instalar-compat-{estado}-{tema}");
                        (w.FindName("InstallScreen") as OficinaDiag.Views.InstallView)?.ShowCompatLine(linha);
                        var view = (w.FindName("InstallScreen") as OficinaDiag.Views.InstallView)
                            ?.FindName("CompatCloudLine") as FrameworkElement;
                        Verificar($"instalar-compat-{estado}-{tema}: linha de compatibilidade visível",
                            view?.Visibility == Visibility.Visible);
                    });
            }
            // consentimento do modo técnico — diálogo próprio, nunca MessageBox
            Capturar(() => new TechnicianConsentDialog(),
                Path.Combine(destino, $"tecnico-consentimento-{tema}.png"), 640, 640,
                ajustar: w => Verificar($"tecnico-consentimento-{tema}: entrar desativado sem a caixa marcada",
                    (w.FindName("EnterButton") as Button)?.IsEnabled == false));
            // DG-FIX: os estados novos da leitura e o consentimento sem
            // MessageBox ficam com referência visual própria.
            Capturar(() => new ScanConsentDialog(),
                Path.Combine(destino, $"scan-consentimento-{tema}.png"), 560, 360);
            Capturar(() => new ScanConsentDialog("reports.ask"),
                Path.Combine(destino, $"relatos-pergunta-{tema}.png"), 560, 360);
            Capturar(() => new FeedbackDialog(_ => Task.FromResult(FeedbackResult.Sent)),
                Path.Combine(destino, $"relatos-problema-{tema}.png"), 540, 440);
            Capturar(() => ComScanProgress(new MainWindow(), ScanProgressoCenario(erro: false)),
                Path.Combine(destino, $"scan-progresso-{tema}.png"), 1280, 800,
                areaEcra: areaPrincipal);
            Capturar(() => ComScanProgress(new MainWindow(), ScanProgressoCenario(erro: true)),
                Path.Combine(destino, $"scan-erro-{tema}.png"), 1280, 800,
                areaEcra: areaPrincipal,
                ajustar: w => Verificar($"scan-erro-{tema}: ações de erro visíveis",
                    ((w.FindName("HomeScreen") as HomeView)?.FindName("ScanRetryButton") as Button)?.IsVisible == true));
            // Um componente a falhar, muitos ciclos e verificações ainda por fazer.
            Capturar(() => ComRelatorio(new MainWindow(), RelatorioComFalhas()),
                Path.Combine(destino, $"estado-falhas-{tema}.png"), 1280, 800,
                areaEcra: areaPrincipal);
            Capturar(() => JanelaCliente(RelatorioComFalhas()),
                Path.Combine(destino, $"cliente-falhas-{tema}.png"), 1280, 800,
                ajustar: w =>
                {
                    w.WindowState = WindowState.Normal;
                    w.Width = 1280;
                    w.Height = 800;
                });
            Capturar(() => JanelaCliente(relatorio),
                Path.Combine(destino, $"cliente-{tema}.png"), 1280, 800,
                ajustar: w =>
                {
                    w.WindowState = WindowState.Normal;
                    w.Width = 1280;
                    w.Height = 800;
                });
            Capturar(() => new SettingsDialog(DiagConfig.Load()),
                Path.Combine(destino, $"opcoes-{tema}.png"), 420, 640);
            Capturar(() => new SettingsDialog(DiagConfig.Load()),
                Path.Combine(destino, $"opcoes-avancado-{tema}.png"), 420, 640, janela =>
                {
                    ((Expander)janela.FindName("AdvancedSection")).IsExpanded = true;
                    janela.UpdateLayout();
                    ((ScrollViewer)janela.FindName("SettingsScroll")).ScrollToBottom();
                    janela.UpdateLayout();
                }, workArea: 640);
            Capturar(() => new ChecklistDialog(relatorio),
                Path.Combine(destino, $"checklist-{tema}.png"), 560, 620);
            // janela apertada: os itens têm de rolar e os botões continuar visíveis
            Capturar(() => new ChecklistDialog(relatorio),
                Path.Combine(destino, $"checklist-{tema}-baixa.png"), 560, 480);
            // 1366×768 a 125% = 614 DIP úteis: as ações têm de caber inteiras
            Capturar(() => new ChecklistDialog(relatorio),
                Path.Combine(destino, $"checklist-{tema}-614.png"), 560, 620,
                workArea: 614, acoes: ["ApplyBtn", "CancelBtn", "PhotoBtn"]);
            Capturar(() => new SettingsDialog(DiagConfig.Load()),
                Path.Combine(destino, $"opcoes-{tema}-614.png"), 420, 640,
                workArea: 614, acoes: ["SaveBtn", "CancelBtn"]);
            // A 614 as Opções ainda cabem inteiras; com o scroll forçado é que se
            // prova que os botões não vão com os campos.
            Capturar(() => new SettingsDialog(DiagConfig.Load()),
                Path.Combine(destino, $"opcoes-{tema}-614-curta.png"), 420, 640,
                LimitarScrollA(200), workArea: 614, acoes: ["SaveBtn", "CancelBtn"]);
            // Abaixo do MinHeight do checklist (480): aqui vê-se se o MinHeight
            // ganha ao limite da work area — se ganhar, as ações voltam a sair.
            Capturar(() => new ChecklistDialog(relatorio),
                Path.Combine(destino, $"checklist-{tema}-400.png"), 560, 620,
                workArea: 400, acoes: ["ApplyBtn", "CancelBtn", "PhotoBtn"]);
            Capturar(() => new SettingsDialog(DiagConfig.Load()),
                Path.Combine(destino, $"opcoes-{tema}-400.png"), 420, 640,
                workArea: 400, acoes: ["SaveBtn", "CancelBtn"]);

            // Os três diálogos que só eram capturados num tema: abrir em cada
            // tema — a remoção dos temas antigos não pode deixar diálogos sem captura.
            Capturar(() => new InsuranceDialog(DiagConfig.Load()),
                Path.Combine(destino, $"seguradora-{tema}.png"), 480, 640);
            Capturar(() => new SendDialog(null, "Samsung Galaxy S21, R5CT1234567"),
                Path.Combine(destino, $"envio-{tema}.png"), 420, 560);
            // divergência aparelho/relatório: aviso + caixa de confirmação, Enviar desligado
            Capturar(() => new SendDialog(null, "Samsung Galaxy S21, R5CT1234567", mismatch: true),
                Path.Combine(destino, $"envio-mismatch-{tema}.png"), 420, 560);
            // área útil curta: a rolagem do formulário tem de aparecer e o
            // Enviar continua alcançável — a regressão do botão fora do ecrã
            Capturar(() => new SendDialog(null, "Samsung Galaxy S21, R5CT1234567", mismatch: true),
                Path.Combine(destino, $"envio-scroll-{tema}.png"), 420, 560, workArea: 380,
                ajustar: w =>
                {
                    // rolar até ao fim prova que o Enviar se alcança com área
                    // curta — a imagem final mostra o botão, não o topo.
                    // E a rolagem tem mesmo de existir: ScrollToEnd "funciona"
                    // igualmente com conteúdo que cabe todo, por isso mede-se
                    // a extensão contra o viewport.
                    w.UpdateLayout();
                    var sv = w.FindName("Scroller") as ScrollViewer;
                    Verificar($"envio-scroll-{tema}: ScrollViewer 'Scroller' existe", sv is not null);
                    if (sv is null) return;
                    Verificar($"envio-scroll-{tema}: conteúdo excede a janela útil " +
                              $"(extensão {sv.ExtentHeight:0} vs viewport {sv.ViewportHeight:0})",
                        sv.ExtentHeight > sv.ViewportHeight + 1);
                    sv.ScrollToEnd();
                },
                acoes: ["SendBtn", "CancelBtn"]);
            // erro de validação em ecrã baixo: a mensagem fica no topo do
            // formulário e a rolagem tem de voltar a ela mesmo com o foco
            // num campo fundo (email) — a regressão do erro escondido
            Capturar(() => new SendDialog(null, "Samsung Galaxy S21, R5CT1234567"),
                Path.Combine(destino, $"envio-erro-{tema}.png"), 420, 560, workArea: 380,
                ajustar: w =>
                {
                    w.UpdateLayout();
                    (w.FindName("ShopCodeBox") as TextBox)!.Text = "ABC123";
                    (w.FindName("NameBox") as TextBox)!.Text = "João Silva";
                    (w.FindName("PhoneBox") as TextBox)!.Text = "912345678";
                    (w.FindName("EmailBox") as TextBox)!.Text = "isto-nao-e-email";
                    var consentimento = w.FindName("PrivacyConsentBox") as CheckBox;
                    Verificar($"envio-erro-{tema}: consentimento ativo com código preenchido",
                        consentimento?.IsEnabled == true);
                    if (consentimento?.IsEnabled == true) Clicar(consentimento);
                    var sv = w.FindName("Scroller") as ScrollViewer;
                    sv?.ScrollToEnd();
                    if (w.FindName("SendBtn") is Button enviar) Clicar(enviar);
                    // a rolagem para o erro corre adiada em ContextIdle —
                    // a mesma prioridade a que a frame do Respirar fecha,
                    // por isso bombeia-se duas vezes antes de medir
                    Respirar();
                    Respirar();
                    w.UpdateLayout();
                    var erro = w.FindName("ErrorText") as TextBlock;
                    Verificar($"envio-erro-{tema}: erro de validação visível",
                        erro?.Visibility == Visibility.Visible && erro.Text.Length > 0);
                    // com o foco no campo do email (fundo do formulário), a
                    // rolagem só está no topo se a validação a levou à mensagem
                    Verificar($"envio-erro-{tema}: rolagem volta ao erro no topo " +
                              $"(offset {sv?.VerticalOffset:0})",
                        sv is not null && sv.VerticalOffset < 5);
                });
            Capturar(() => new TokenDialog(), Path.Combine(destino, $"token-{tema}.png"), 380, 320);
            // a janela de execução de receitas nos cinco estados (DG-2b)
            CapturasReceitas(destino, tema);
            CapturasCorujaInstall(destino, tema);
            CapturasUx6(destino, tema, relatorio, historicoDgux3, entregaAtual);
            CapturasNaoLiga(destino, tema);
            CapturasEspionagem(destino, tema);
            // ecrã curto: força o scroll das Opções (o que o SizeToContent escondia)
            Capturar(() => new SettingsDialog(DiagConfig.Load()),
                Path.Combine(destino, $"opcoes-{tema}-curta.png"), 420, 560, LimitarScroll);
            Capturar(() => PainelEmJanela(new BenchPanel("Pixel 8 (Android)",
                    () => Task.FromResult<LiveTelemetry?>(null))),
                Path.Combine(destino, $"bench-{tema}.png"), 920, 620);
            CapturasBancada(destino, tema, relatorio);
            CapturasComponentes(destino, tema);
            CapturasEcrasXx(destino, tema, relatorio, entregaAtual, areaPrincipal, historicoDgux3);
        }

        historicoDgux3.ClearAll();
        try { File.Delete(historicoDgux3Path); } catch { }

        LimparPastasReceitas();

        // O dropdown é um Popup — outra janela, fora do visual tree — por isso
        // nunca apareceu nas capturas. Aqui abre-se e dirige-se por teclado.
        foreach (var tema in new[] { ThemeManager.Claro, ThemeManager.Escuro })
        {
            ThemeManager.Apply(tema);
            Console.WriteLine($"== combo por teclado ({tema}) ==");
            ProvarCombo(destino, tema);
        }

        // Troca de tema com as janelas já abertas: antes só se provava abrir
        // já no tema; o T-06 pede a troca a quente.
        ProvarTrocaTema(destino, relatorio);
        ThemeManager.Apply(ThemeManager.Claro);
        L10n.Set("pt");
        Marcar("vale de sessão da instalação");
        ProvarValeDeSessaoInstalar();

        ThemeManager.Apply(ThemeManager.Claro);
        Marcar("ScopeView sem Pen por frame");
        ProvarPensDoScope(destino);
        Marcar("fecho a meio do pairing");
        ProvarFechoAPairar();
        Marcar("aviso da bancada");
        ProvarAvisoDaBancada();
        Marcar("cliques nos diálogos");
        ProvarCliques();
        Marcar("sem scroll");
        ProvarSemScroll(destino);
        Marcar("primeira janela");
        ProvarPrimeiraJanela(destino);
        Marcar("animações");
        ProvarAnimacoes(destino);
        Marcar("commits dos diálogos");
        ProvarCommits();
        Marcar("aviso de reinício da atualização");
        CapturarAvisoDeAtualizacao(destino);
        ProvarAvisoDeAtualizacao();
        Marcar("botões da barra de acções");
        ProvarBotoes(destino);
        ProvarDpi();
        Marcar("dois telemóveis no seletor");
        ProvarDoisTelemoveis();
        Marcar("fim de sessão");
        ProvarFimDeSessao();
        Marcar("primeira utilização sem scan escondido");
        ProvarPrimeiraUtilizacaoSemScanEscondido(destino);
        Marcar("ligação USB visível no redesenho");
        ProvarLigacaoDoRedesenho();
        Marcar("bancada técnica acessível no redesenho");
        ProvarBancadaTecnica();
        ProvarNavegacao();
        ProvarRepararEEntregar();
        ProvarDiagnosticoEAssistente();
        ProvarProgressoAssistente();
        ProvarSelecaoComRato();
        Marcar("consentimento único na corrida do scan");
        ProvarConsentimentoUnicoDeScan();
        Marcar("consentimento único no modo técnico");
        ProvarConsentimentoUnicoDeTecnico(destino);
        Marcar("falha repetida na mesma ação");
        ProvarFalhaRepetida(destino);
        Marcar("falha repetida pelo handler do App");
        ProvarFalhaPeloHandlerDeProducao(destino);
        Marcar("diálogos e capturas finais");

        ThemeManager.Apply(ThemeManager.Claro);
        Console.WriteLine("== diálogos (tema claro) ==");
        // envio/token/seguro são capturados dentro do ciclo dos temas.
        Capturar(() => new InsuranceDialog(DiagConfig.Load()),
            Path.Combine(destino, "seguradora-614.png"), 480, 640,
            workArea: 614, acoes: ["GenerateBtn", "CancelBtn"]);
        Capturar(() => new InsuranceDialog(DiagConfig.Load()),
            Path.Combine(destino, "seguradora-400.png"), 480, 640,
            workArea: 400, acoes: ["GenerateBtn", "CancelBtn"]);
        Capturar(() => PainelEmJanela(new ComparePanel(relatorio, [anterior])),
            Path.Combine(destino, "comparar.png"), 780, 560);
        using (var gen = new QRCodeGenerator())
        {
            var qr = gen.CreateQrCode("http://192.168.1.50:8099/test", QRCodeGenerator.ECCLevel.M);
            // O cartão do QR é branco e cobre a janela toda: o fundo do tema
            // não aparece, de propósito — a captura continua a exigir tamanho,
            // cores e variância.
            Capturar(() => new QrWindow(qr), Path.Combine(destino, "qr.png"), 340, 420,
                fundoDoTema: false);
        }

        VerificarUiSemExcecoes(logUi);
        Console.WriteLine($"capturas em {Path.GetFullPath(destino)}");

        Marcar("instalação da atualização contra o loopback");
        ProvarInstalacaoDaAtualizacao(destino);
        Marcar("os defeitos por omissão da atualização");
        ProvarDefeitoDaAtualizacao(destino);
        ProvarAplicacaoDoStaging(destino);

        // Comparação com a versão anterior: corre no fim de todas as capturas
        // (as `troca-*`, `combo-*` e `scrollbar-*` também entram), porque o que
        // interessa é a imagem final no destino — não importa quem a gravou.
        if (baselines is not null)
        {
            Marcar("baselines visuais");
            CompararBaselines(destino, baselines);
        }

        Marcar("limpezas apontadas na revisão");
        ProvarLimpezasDaRevisao();

        // O último passo do harness não é uma prova: é o `Terminar` de
        // produção a correr a sério, a fechar a app como faria na bancada. Não
        // há nada depois dele — quando volta, o `Run` já está a acabar, e o
        // `Main` confirma que foi ele (e não o vigia) a fechar.
        Marcar("Terminar de produção (fecho do harness)");
        ProvarTerminarDeProducao();
        return _falhas == 0 ? 0 : 1;
    }

    /// <summary>
    /// `ScopeView` guarda as quatro `Pen` em cache por tema: entre frames do
    /// mesmo tema não pode alocar nenhuma. Mede-se a diferença entre um frame
    /// redesenhado e um frame sem `InvalidateVisual` (o que isola o custo do
    /// `OnRender` do custo do `RenderTargetBitmap`) e compara-se com o custo
    /// real de uma `Pen` medido no próprio runtime — sem limiar mágico.
    /// </summary>
    private static void ProvarPensDoScope(string destino)
    {
        Console.WriteLine("== ScopeView: nenhuma Pen por frame ==");
        ThemeManager.Apply(ThemeManager.Claro);

        var scope = new ScopeView();
        for (var i = 0; i < 40; i++)
            scope.AddSample(new PowerSample(i * 0.5, 1, 500 + i * 7, 4.0 + i * 0.01, 31.5, 80, true, null));
        scope.Width = 400;
        scope.Height = 200;
        scope.Measure(new Size(400, 200));
        scope.Arrange(new Rect(0, 0, 400, 200));

        Gravar(scope, Path.Combine(destino, "scope.png"));
        Console.WriteLine("  scope.png");

        var bmp = new RenderTargetBitmap(400, 200, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(scope); // aquece: OnRender corre e preenche a cache

        var antes = PensDoScope();
        Verificar("ScopeView: as quatro Pen ficaram em cache", antes.All(p => p is not null));

        scope.InvalidateVisual();
        bmp.Render(scope);
        var depois = PensDoScope();
        Verificar("ScopeView: o frame seguinte reutiliza as mesmas Pen",
            antes.Length == depois.Length && antes.Zip(depois).All(p => ReferenceEquals(p.First, p.Second)));

        // Calibração: quanto custa UMA Pen congelada neste runtime.
        var c0 = GC.GetAllocatedBytesForCurrentThread();
        var calibra = new Pen(Brushes.Gray, 1);
        var custoPen = GC.GetAllocatedBytesForCurrentThread() - c0;
        GC.KeepAlive(calibra);

        var a1 = GC.GetAllocatedBytesForCurrentThread();
        bmp.Render(scope); // sem InvalidateVisual: o OnRender não corre
        var semRedesenho = GC.GetAllocatedBytesForCurrentThread() - a1;

        scope.InvalidateVisual();
        var a2 = GC.GetAllocatedBytesForCurrentThread();
        bmp.Render(scope); // com redesenho: inclui o OnRender
        var comRedesenho = GC.GetAllocatedBytesForCurrentThread() - a2;

        var onRender = comRedesenho - semRedesenho;
        Verificar($"ScopeView: OnRender aloca {onRender} B por frame (uma Pen custa {custoPen} B)",
            onRender < custoPen);
    }

    /// <summary>As quatro Pen em cache no `ScopeView` (campos estáticos privados).</summary>
    private static Pen?[] PensDoScope()
    {
        var flags = BindingFlags.NonPublic | BindingFlags.Static;
        return new[] { "_gridPen", "_ampPen", "_voltPen", "_tempPen" }
            .Select(n => typeof(ScopeView).GetField(n, flags)?.GetValue(null) as Pen)
            .ToArray();
    }

    /// <summary>
    /// Fechar as Opções a meio de um pedido de emparelhamento: o `await` tem de
    /// retomar sem rebentar (o handler é `async void` — uma exceção não apanhada
    /// derrubava a app) e sem tocar em `_config`. O servidor é falso e nunca
    /// responde, que é a única forma de o pedido estar mesmo a meio.
    /// </summary>
    private static void ProvarFechoAPairar()
    {
        Console.WriteLine("== fechar as Opções a meio do pairing ==");
        ThemeManager.Apply(ThemeManager.Claro);

        var servidor = new ServidorPendurado();
        var config = DiagConfig.Load();
        var urlAntes = config.CloudUrl;
        var tokenAntes = config.ShopTokenProtected;

        var janela = new SettingsDialog(config)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20_000,
            Top = -20_000,
            ShowInTaskbar = false,
        };
        janela.Show();
        Respirar();
        try
        {
            (janela.FindName("CloudBox") as TextBox)!.Text = servidor.Url;
            (janela.FindName("TokenBox") as PasswordBox)!.Password = "ABCD-1234";
            (janela.FindName("SaveBtn") as Button)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Verificar("pairing: o pedido chegou ao servidor falso",
                Esperar(() => servidor.Pedidos > 0, 5000));

            Verificar("pairing: o pedido está a meio (_saving ligado)",
                SavingDaJanela(janela) == true);

            janela.Close(); // a meio do pedido
            Verificar("pairing: a janela fechou a meio do pedido",
                Esperar(() => !janela.IsLoaded, 2000));

            // Espera pelo estado, não por um sleep: o `finally` do handler só
            // corre quando o await retoma (cancelamento). Se nunca retomar, o
            // teste falha — que é o que se quer saber. E se o await rebentar,
            // o processo morre e o job fica vermelho.
            Verificar("pairing: o await retomou e saiu do finally",
                Esperar(() => SavingDaJanela(janela) == false, 5000));

            Verificar("pairing: fechar a meio não grava a URL", config.CloudUrl == urlAntes);
            Verificar("pairing: fechar a meio não grava token",
                config.ShopTokenProtected == tokenAntes);
        }
        finally
        {
            try { janela.Close(); } catch { }
            servidor.Dispose();
        }
    }

    /// <summary>O `_saving` do `SettingsDialog` — prova que o pedido está a meio / já saiu.</summary>
    private static bool? SavingDaJanela(Window janela) =>
        typeof(SettingsDialog).GetField("_saving", BindingFlags.NonPublic | BindingFlags.Instance)
            ?.GetValue(janela) as bool?;

    /// <summary>Texto sem espaços, para comparar com o que a MessageBox parte em linhas.</summary>
    private static string SemEspacos(string s) => new(s.Where(c => !char.IsWhiteSpace(c)).ToArray());

    /// <summary>
    /// Encontra o `MessageBox` da app por UIAutomation, lê o corpo e responde.
    /// Corre numa thread de fundo: o `MessageBox.Show` bloqueia a thread da UI
    /// com o diálogo aberto, logo ninguém a pode ler de lá.
    /// </summary>
    // Sem `await`: a prova chama isto da thread da UI e fica presa no
    // `GetResult()` — um `await` ali captura o dispatcher e a continuação
    // nunca corre (o run 43931052129 pendurou aqui 180 s).
    private static Task<string?> ResponderMessageBox(string resposta, int timeoutMs = 15_000)
        => ResponderMessageBoxDetalhado(resposta, timeoutMs)
            .ContinueWith(t => t.Result.Corpo, TaskScheduler.Default);

    /// <summary>
    /// Janelas WPF do consentimento do scan. A prova corre dentro do processo:
    /// procurar por título Win32/UIA só media o windowing do Windows, não a
    /// janela que a app abriu — e num runner sem desktop esse caminho falhava.
    /// </summary>
    private static List<ScanConsentDialog> ConsentimentosDeScan()
    {
        var app = Application.Current;
        if (app is null) return [];
        List<ScanConsentDialog> Ler() => app.Windows.OfType<MainWindow>()
            .Select(w => typeof(MainWindow).GetField("_scanConsentPanel",
                BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(w))
            .OfType<ScanConsentDialog>().ToList();
        return app.Dispatcher.CheckAccess() ? Ler() : app.Dispatcher.Invoke(Ler);
    }

    /// <summary>Clica «Agora não» no diálogo real, na thread da UI.</summary>
    private static bool RecusarConsentimentoDeScan(ScanConsentDialog dialogo)
    {
        var app = Application.Current;
        if (app is null) return false;
        return app.Dispatcher.Invoke(() =>
        {
            if (!ConsentimentosDeScan().Contains(dialogo)) return false;
            return dialogo.FindName("NoButton") is Button botao && Clicar(botao);
        });
    }

    private static bool ConsentimentoFechado(ScanConsentDialog dialogo, int timeoutMs)
    {
        var fim = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < fim)
        {
            if (!ConsentimentosDeScan().Contains(dialogo)) return true;
            Thread.Sleep(30);
        }
        return !ConsentimentosDeScan().Contains(dialogo);
    }
    /// <summary>
    /// Responde «Não» a prompts de scan enquanto conta quantos chegam a estar
    /// abertos ao mesmo tempo. Se houver dois empilhados, fecha-os para a prova
    /// falhar pela contagem — nunca por um harness pendurado.
    /// </summary>
    private static Task<(int MaximoSimultaneos, int Respondidos)> ResponderConsentimentosDeScanNaoContando(
        int observarMs = 1000) => Task.Run(() =>
    {
        var fim = Environment.TickCount64 + 15_000;
        while (ConsentimentosDeScan().Count == 0 && Environment.TickCount64 < fim)
            Thread.Sleep(50);
        if (ConsentimentosDeScan().Count == 0) return (0, 0);

        var maximo = 0;
        var fimObservacao = Environment.TickCount64 + observarMs;
        while (Environment.TickCount64 < fimObservacao)
        {
            maximo = Math.Max(maximo, ConsentimentosDeScan().Count);
            Thread.Sleep(50);
        }

        var respondidos = 0;
        for (var tentativas = 0; tentativas < 6; tentativas++)
        {
            var dialogo = ConsentimentosDeScan().FirstOrDefault();
            if (dialogo is null) break;
            var clicou = RecusarConsentimentoDeScan(dialogo);
            var fechou = ConsentimentoFechado(dialogo, 1500);
            if (!fechou)
            {
                // Fallback de limpeza: o clique falhar já regista a exceção no
                // log da prova; aqui só se evita um modal órfão a prender o run.
                Application.Current?.Dispatcher.Invoke(() => (dialogo.FindName("NoButton") as Button)?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                fechou = ConsentimentoFechado(dialogo, 1000);
            }
            if (clicou && fechou) respondidos++;

            // Um segundo prompt ilegítimo pode nascer logo depois da resposta:
            // conta-se antes de sair, senão a corrida passava por pressa da prova.
            var fimVigia = Environment.TickCount64 + 600;
            while (Environment.TickCount64 < fimVigia)
            {
                maximo = Math.Max(maximo, ConsentimentosDeScan().Count);
                Thread.Sleep(50);
            }
        }
        return (maximo, respondidos);
    });

    private static Task<(int MaximoSimultaneos, int Respondidos)> ResponderDialogosNaoContando(
        int observarMs = 1000) => Task.Run(() =>
    {
        var fim = Environment.TickCount64 + 15_000;
        while (DialogosDaApp().Count == 0 && Environment.TickCount64 < fim)
            Thread.Sleep(50);
        if (DialogosDaApp().Count == 0) return (0, 0);

        var maximo = 0;
        var fimObservacao = Environment.TickCount64 + observarMs;
        while (Environment.TickCount64 < fimObservacao)
        {
            maximo = Math.Max(maximo, DialogosDaApp().Count);
            Thread.Sleep(50);
        }

        var respondidos = 0;
        for (var tentativas = 0; tentativas < 6; tentativas++)
        {
            var hwnd = DialogoDaApp();
            if (hwnd == IntPtr.Zero) break;
            PostMessage(hwnd, WmCommand, new IntPtr(IdNo), IntPtr.Zero);
            respondidos++;
            if (!Sumiu(hwnd, 1500))
                PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
            Thread.Sleep(120);
            maximo = Math.Max(maximo, DialogosDaApp().Count);
        }
        return (maximo, respondidos);
    });

    /// <summary>
    /// Igual, mas diz **porquê** quando não há corpo. O run `43929190520` deu
    /// três falhas mudas (`o aviso apareceu`, `o texto é o do L10n ('')`,
    /// `seguro avisou … em vez de seguir`) e não se sabia se o diálogo não
    /// apareceu ou se apareceu sem texto legível.
    /// </summary>
    private static Task<(string? Corpo, string Porque)> ResponderMessageBoxDetalhado(
        string resposta, int timeoutMs = 15_000) => Task.Run(() =>
    {
        var fim = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < fim)
        {
            // FindWindow, não UIAutomation: a árvore de automação pode bloquear
            // e, como a thread da UI está dentro do Show, quem fica preso é o
            // run inteiro. Aqui encontrar é Win32 puro.
            var hwnd = DialogoDaApp();
            if (hwnd == IntPtr.Zero)
            {
                Thread.Sleep(100);
                continue;
            }

            // Ler o texto por UIA, mas com prazo: se a automação não responder,
            // fecha-se na mesma e o teste diz que não leu o corpo.
            var leitura = Task.Run(() => TextoDoDialogo(hwnd));
            var corpo = leitura.Wait(4000) ? leitura.Result : null;
            var porque = corpo is null ? "o diálogo apareceu mas o texto não veio em 4 s" : "";

            // WM_COMMAND com IDYES/IDNO é o caminho nativo do MessageBox.
            PostMessage(hwnd, WmCommand,
                new IntPtr(resposta switch { "sim" => IdYes, "ok" => IdOk, _ => IdNo }),
                IntPtr.Zero);
            if (!Sumiu(hwnd, 3000))
                PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);

            return (corpo, porque);
        }
        return (null, $"nenhum diálogo em {timeoutMs} ms");
    });

    /// <summary>
    /// Rede de segurança contra um run pendurado: se o `Close()` ficar preso
    /// dentro de um diálogo que ninguém respondeu, isto liberta-o. Cancela-se
    /// quando a resposta normal chegou, para não fechar um diálogo alheio.
    /// </summary>
    private static Task VigiaDoMessageBox(CancellationToken token, int depoisDeMs = 20_000) => Task.Run(async () =>
    {
        try { await Task.Delay(depoisDeMs, token); }
        catch (OperationCanceledException) { return; }
        var fim = Environment.TickCount64 + 10_000;
        while (Environment.TickCount64 < fim)
        {
            var hwnd = DialogoDaApp();
            if (hwnd == IntPtr.Zero) return;
            PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
            Thread.Sleep(250);
        }
    });

    /// <summary>Texto do corpo do diálogo por UIAutomation (null se não der).</summary>
    private static string? TextoDoDialogo(IntPtr hwnd)
    {
        try
        {
            var dialogo = AutomationElement.FromHandle(hwnd);
            return string.Join(" ", dialogo
                .FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text))
                .Cast<AutomationElement>()
                .Select(e => e.Current.Name)
                .Where(n => !string.IsNullOrWhiteSpace(n)));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>O diálogo já desapareceu? (poling curto, sem sleep fixo)</summary>
    private static bool Sumiu(IntPtr hwnd, int timeoutMs)
    {
        var fim = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < fim)
        {
            if (!IsWindow(hwnd)) return true;
            Thread.Sleep(50);
        }
        return !IsWindow(hwnd);
    }

    /// <summary>
    /// Clica um botão a sério e, se o handler rebentar, regista a mesma linha
    /// «! UI: …» que o `App` real escreve — em vez de deixar a exceção matar o
    /// processo sem dizer qual foi. Devolve `false` quando houve exceção.
    /// </summary>
    private static bool Clicar(ButtonBase botao)
    {
        try
        {
            // `OnClick` e não `RaiseEvent(ClickEvent)`: num RadioButton é o
            // `OnClick` que alterna o `IsChecked` (e só depois dispara o Click).
            // Com RaiseEvent o rádio nunca ficava marcado e o handler de
            // idioma/tema não corria — duas verificações a vermelho por um
            // clique que não era um clique.
            OnClickDeBotao.Invoke(botao, null);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Exception("UI", ex);
            Console.WriteLine($"  ! UI: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Põe a janela fora do ecrã e fora da barra de tarefas, como as capturas:
    /// num runner sem desktop interactivo isto impede que as janelas se roubem
    /// o foco umas às outras.
    /// </summary>
    /// <summary>
    /// Painel da etapa embrulhado numa janela vazia — só para a captura
    /// medir o conteúdo como antes. Na app real os painéis vivem dentro
    /// do MainWindow, nunca em janelas soltas.
    /// </summary>
    /// <summary>Estado visual determinístico da leitura — sem adb nem minutos de espera.</summary>
    private static ScanProgressSnapshot ScanProgressoCenario(bool erro)
    {
        var rows = new[]
        {
            new ScanProgressStep("identity", "scan.step.identity", ScanStepVisualState.Done),
            new ScanProgressStep("security", "scan.step.security", ScanStepVisualState.Done),
            new ScanProgressStep("battery", "scan.step.battery", ScanStepVisualState.Done),
            new ScanProgressStep("hardware", "scan.step.hardware", ScanStepVisualState.Done),
            new ScanProgressStep("logs", "ux6.logs", ScanStepVisualState.Done),
            new ScanProgressStep("bugreport", "scan.step.bugreport.simple",
                erro ? ScanStepVisualState.Error : ScanStepVisualState.Running),
        };
        return new ScanProgressSnapshot(
            "Samsung Galaxy A10",
            rows,
            "bugreport",
            erro ? null : "receiving",
            erro ? null : 12L * 1024 * 1024,
            erro ? null : 24L * 1024 * 1024,
            TimeSpan.FromSeconds(74),
            TimeSpan.FromMinutes(3.5),
            StillWorking: false,
            ExceededEstimate: false,
            erro ? "timeout" : null,
            5 * 100.0 / rows.Length);
    }

    private static Window ComScanProgress(MainWindow janela, ScanProgressSnapshot snapshot)
    {
        if (janela.FindName("HomeScreen") is HomeView home) home.ShowScanProgress(snapshot);
        return janela;
    }

    private static Window PainelEmJanela(UIElement painel) => new()
    {
        Content = painel,
        Background = (Brush)Application.Current.FindResource("BgBrush"),
    };

    /// <summary>
    /// Componente DG-UX1 num palco com margem do fundo do tema. Sem este palco
    /// o controlo estica sobre a janela toda e o PanelBrush/HeaderBrush tapa o
    /// BgBrush — a captura media o cartão, mas não a integração no tema.
    /// </summary>
    private static Window ComponenteEmJanela(FrameworkElement componente)
    {
        componente.VerticalAlignment = VerticalAlignment.Top;
        return new Window
        {
            Content = new Border
            {
                Background = (Brush)Application.Current.FindResource("BgBrush"),
                Padding = new Thickness(16),
                Child = componente,
            },
            Background = (Brush)Application.Current.FindResource("BgBrush"),
        };
    }

    /// <summary>
    /// Cenas dos componentes DG-UX1, em cada tema e com dados fictícios. São
    /// componentes isolados de propósito: o redesenho dos ecrãs entra nas
    /// fases seguintes, mas a fundação visual já fica coberta por baseline.
    /// </summary>
    private static void VerificarResumoCompacto()
    {
        var estado = L10n.T("status.skipped");
        foreach (var separador in new[] { ", ", "; ", " — ", " – ", " - ", ": ", " " })
        {
            var original = estado + separador + "gaveta SIM";
            var grelha = new StatusGrid
            {
                ItemsSource = new[] { new StatusRowData("skipped", "SIM", original) },
            };
            grelha.Measure(new Size(900, 600));
            grelha.Arrange(new Rect(0, 0, 900, 600));
            var linhas = (Grid)grelha.FindName("CompactGrid");
            // Ler os dois Run que compõem a linha visível (estado e complemento).
            var detalhe = Descendentes<TextBlock>(linhas)
                .Select(t => string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text)))
                .ToArray();
            Verificar($"Resumo visível sem repetir o estado ({separador}): {string.Join(" / ", detalhe)}",
                detalhe.Contains(estado + ", gaveta SIM"));
            Verificar($"Resumo original acessível ({separador})",
                Descendentes<Grid>(linhas).Any(g => AutomationProperties.GetName(g) == "SIM: " + original));
        }

        var frasePendente = L10n.T("state.item.screentest.summary");
        var grelhaPendente = new StatusGrid
        {
            ItemsSource = new[] { new StatusRowData("skipped", "Ecrã", frasePendente) },
        };
        grelhaPendente.Measure(new Size(900, 600));
        grelhaPendente.Arrange(new Rect(0, 0, 900, 600));
        var detalhePendente = Descendentes<TextBlock>((Grid)grelhaPendente.FindName("CompactGrid"))
            .Select(t => string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text)))
            .ToArray();
        Verificar($"Resumo pendente não repete o estado: {string.Join(" / ", detalhePendente)}",
            detalhePendente.Contains(frasePendente)
            && !detalhePendente.Any(t => t.StartsWith(estado + ",", StringComparison.OrdinalIgnoreCase)));
    }

    private static void CapturasComponentes(string destino, string tema)
    {
        VerificarResumoCompacto();
        Capturar(() => ComponenteEmJanela(new PhoneMap
            {
                Markers = new PhoneMapMarker[]
                {
                    new(DeviceZone.Screen, 1, "Ecrã, canto inferior direito", X: 0.86, Y: 0.91),
                    new(DeviceZone.Interior, 2, "Processador (interior)"),
                },
            }), Path.Combine(destino, $"componente-phonemap-{tema}.png"), 290, 650);

        foreach (var familia in new[] { "notch", "iphone" })
        {
            Capturar(() => ComponenteEmJanela(new PhoneMap
                {
                    DeviceFamily = familia,
                    Markers = new PhoneMapMarker[]
                    {
                        new(DeviceZone.Screen, 1, "Ecrã, canto inferior direito", X: 0.86, Y: 0.91),
                    },
                }), Path.Combine(destino, $"componente-phonemap-{familia}-{tema}.png"), 290, 650);
        }

        Capturar(() => ComponenteEmJanela(new PhoneMap
            {
                ShowBack = true,
                DeviceFamily = "notch",
                Markers = new PhoneMapMarker[]
                {
                    new(DeviceZone.Cameras, 1, "Lente traseira riscada"),
                    new(DeviceZone.Back, 2, "Capa traseira com defeito"),
                },
            }), Path.Combine(destino, $"componente-phonemap-traseira-{tema}.png"), 290, 650);

        Capturar(() => ComponenteEmJanela(new VerdictHeader
            {
                FunctionalGrade = "B",
                FunctionalProvisional = true,
                AspectGrade = "—",
                AspectProvisional = true,
                Headline = L10n.F("state.summary.warnMany", 2),
                Subtitle = L10n.F("state.subtitle.tests", 14, 15) + " " + L10n.T("state.summary.remainingOne"),
            }), Path.Combine(destino, $"componente-verdictheader-{tema}.png"), 700, 220);

        Capturar(() => ComponenteEmJanela(new StatusRow
            {
                Status = "warn",
                Title = "Bateria gasta",
                Summary = "A carga real está em 74% do original.",
                Detail = "A carga aguenta menos tempo do que quando era nova. Se chegar ao fim do dia sem problemas, pode continuar a usar; se desligar cedo ou inchar, substitua.",
                MarkerNumber = 1,
                IsExpanded = true,
            }), Path.Combine(destino, $"componente-statusrow-{tema}.png"), 650, 220);

        Capturar(() => ComponenteEmJanela(new StatusGrid
            {
                ItemsSource = new StatusRowData[]
                {
                    new("fail", "Ecrã", "2 pontos que não acendem, no canto inferior direito. Não afetam o uso; notam-se em fundo branco.",
                        "Teste de píxeis feito a 10:43 em 5 cores. Píxeis afetados: 2 (x 1012–1013, y 2240). Recomendado: mostrar ao cliente e anotar na ficha. Troca de ecrã só se o cliente o pedir.", MarkerNumber: 1),
                    new("warn", "Temperatura", "Está a aquecer mais do que o normal parado (41 °C; o habitual é até 38 °C). Pode ser uma aplicação a trabalhar em segundo plano.", MarkerNumber: 2),
                    new("pass", "Bateria a 94 %", "Aguenta quase como nova"),
                    new("pass", "Carregamento", "Porta e cabo a funcionar"),
                    new("pass", "Toque", "Todo o ecrã responde"),
                    new("pass", "Câmaras e som", "Frente, traseira, altifalante"),
                    new("pass", "Espaço livre", "74 de 128 GB livres"),
                    new("skipped", "Gaveta do SIM", "", ShowTestAction: true),
                },
            }), Path.Combine(destino, $"componente-statusgrid-{tema}.png"), 920, 640);

        Capturar(() => ComponenteEmJanela(new TechDetails
            {
                DetailsText = "test.touch = fail — 2 zonas sem resposta" + Environment.NewLine +
                    "battery.capacity = 74%" + Environment.NewLine + "scan.duration = 41 s",
                IsOpen = true,
            }), Path.Combine(destino, $"componente-techdetails-{tema}.png"), 560, 190);

        Capturar(() => ComponenteEmJanela(new Border
            {
                Background = (Brush)Application.Current.FindResource("PanelBrush"),
                BorderBrush = (Brush)Application.Current.FindResource("LineBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 10, 14, 10),
                Child = new ReversibleChip(),
            }), Path.Combine(destino, $"componente-reversiblechip-{tema}.png"), 340, 160);

        Capturar(() => ComponenteEmJanela(new OfferCard
            {
                Title = "Porque está a aquecer?",
                Description = "A análise com IA vê o que está a correr no telemóvel e explica a causa em linguagem simples.",
                PriceText = "Grátis durante a promoção",
                IsPromotionalPrice = true,
                ActionText = "Analisar com IA",
            }), Path.Combine(destino, $"componente-offercard-{tema}.png"), 780, 180);

        Capturar(() => ComponenteEmJanela(new AppHeader
            {
                CurrentProfile = UserProfile.Balcao,
            }), Path.Combine(destino, $"componente-appheader-{tema}.png"), 860, 170);

        Capturar(() => ComponenteEmJanela(new DeviceNav
            {
                DeviceName = "Galaxy S21",
                DeviceStatus = "ligado há 6 min",
                CurrentTab = "estado",
            }), Path.Combine(destino, $"componente-devicenav-{tema}.png"), 860, 170);

        // O pseudo-locale estica as strings ~35% e é capturado também — é a
        // prova visual de clipping/overflow sem fingir ser uma língua real.
        var idioma = L10n.Current;
        try
        {
            L10n.Set("xx");
            Capturar(() => ComponenteEmJanela(new AppHeader
                {
                    CurrentProfile = UserProfile.Tecnico,
                }), Path.Combine(destino, $"componente-appheader-xx-{tema}.png"), 860, 170);
            Capturar(() => ComponenteEmJanela(new StatusRow
                {
                    Status = "skipped",
                    Title = "Câmara frontal",
                    Summary = "Ainda não foi testada.",
                    ShowTestAction = true,
                }), Path.Combine(destino, $"componente-statusrow-xx-{tema}.png"), 560, 170);
            Capturar(() => ComponenteEmJanela(new VerdictHeader
                {
                    FunctionalGrade = "B",
                    FunctionalProvisional = true,
                    AspectGrade = "—",
                    AspectProvisional = true,
                    Headline = L10n.F("state.summary.warnMany", 2),
                    Subtitle = L10n.F("state.subtitle.tests", 14, 15) + " " + L10n.T("state.summary.remainingOne"),
                }), Path.Combine(destino, $"componente-verdictheader-xx-{tema}.png"), 700, 310);
            Capturar(() => ComponenteEmJanela(new StatusGrid
                {
                    ItemsSource = new StatusRowData[]
                    {
                        new("warn", "Temperatura", "Está a aquecer mais do que o normal parado.", MarkerNumber: 1),
                        new("pass", "Bateria a 94 %", "Aguenta quase como nova"),
                        new("pass", "Carregamento", "Porta e cabo a funcionar"),
                        new("pass", "Toque", "Todo o ecrã responde"),
                        new("skipped", "Gaveta do SIM", "", ShowTestAction: true),
                    },
                }), Path.Combine(destino, $"componente-statusgrid-xx-{tema}.png"), 920, 430);
            Capturar(() => ComponenteEmJanela(new TechDetails
                {
                    DetailsText = "test.touch = fail — 2 zonas sem resposta",
                    IsOpen = true,
                }), Path.Combine(destino, $"componente-techdetails-xx-{tema}.png"), 560, 190);
            Capturar(() => ComponenteEmJanela(new Border
                {
                    Background = (Brush)Application.Current.FindResource("PanelBrush"),
                    BorderBrush = (Brush)Application.Current.FindResource("LineBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(14, 10, 14, 10),
                    Child = new ReversibleChip(),
                }), Path.Combine(destino, $"componente-reversiblechip-xx-{tema}.png"), 340, 160);
            Capturar(() => ComponenteEmJanela(new OfferCard
                {
                    Title = "Porque está a aquecer?",
                    Description = "A análise com IA vê o que está a correr no telemóvel e explica a causa em linguagem simples.",
                    PriceText = "Grátis durante a promoção",
                    IsPromotionalPrice = true,
                }), Path.Combine(destino, $"componente-offercard-xx-{tema}.png"), 780, 180);
            Capturar(() => ComponenteEmJanela(new DeviceNav
                {
                    DeviceName = "Galaxy S21",
                    DeviceStatus = "ligado há 6 min",
                    CurrentTab = "estado",
                }), Path.Combine(destino, $"componente-devicenav-xx-{tema}.png"), 860, 170);
        }
        finally { L10n.Set(idioma); }
    }

    /// <summary>
    /// A janela do cliente construída como na app: relatório → apresentação
    /// de loja → lista branca do cliente, com o nome fictício da loja das
    /// maquetas. Nasce maximizada por defeito; a captura repõe o tamanho
    /// pedido no `ajustar`.
    /// </summary>
    /// <summary>Entra num ecrã redesenhado pelo método real da MainWindow.</summary>
    private static void MostrarRedesign(Window janela, string metodo, string rotulo)
    {
        // A prova tem de aparecer no log em TODOS os runs — o proofs-check
        // do CI trata uma verificação declarada e ausente como prova saltada.
        var abriu = true;
        try
        {
            typeof(MainWindow).GetMethod(metodo, BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(janela, null);
        }
        catch (Exception ex)
        {
            Anotar("UI", ex);
            abriu = false;
        }
        Verificar($"{rotulo}: {metodo} abriu", abriu);
    }

    private static Window JanelaCliente(DeviceReport relatorio)
    {
        var estado = DeviceStatePresenter.Build(relatorio);
        var cliente = DeviceStatePresenter.BuildCustomer(estado, "Loja Centro");
        var janela = new CustomerWindow();
        janela.SetPresentation(cliente, "holepunch");
        return janela;
    }

    /// <summary>
    /// A Bancada com um telemóvel pronto (larga) e sem telemóvel (estreita).
    /// </summary>
    private static void CapturasBancada(string destino, string tema, DeviceReport relatorio)
    {
        MainWindow Tecnico(bool ligado, DeviceReport? outro = null)
        {
            var w = ComRelatorio(new MainWindow(), outro ?? relatorio);
            Definir(w, "_profile", UserProfile.Tecnico);
            ((AppHeader)w.FindName("RedesignHeader")).CurrentProfile = UserProfile.Tecnico;
            if (ligado)
            {
                Definir(w, "_reportDeviceId", "SERIAL-BANCADA");
                Definir(w, "_current", new DetectedDevice(DeviceKind.Android, "SERIAL-BANCADA", "Samsung Galaxy S21 (Android)", "ready"));
            }
            return w;
        }

        void Abrir(Window w, bool ligado)
        {
            if (ligado)
                foreach (var nome in new[] { "MaintenanceButton", "BenchButton", "PerfButton", "DeepButton", "CompareButton", "TestButton", "MirrorButton", "AppsButton" })
                    ((Button)w.FindName(nome)).IsEnabled = true;
            typeof(MainWindow).GetMethod("ShowWorkbench", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, [false]);
            typeof(MainWindow).GetMethod("StopTelemetry", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, null);
        }

        Capturar(() => Tecnico(true), Path.Combine(destino, $"bancada-{tema}.png"), 1280, 1100, ajustar: w => Abrir(w, true));
        Capturar(() => Tecnico(true), Path.Combine(destino, $"bancada-a-mao-{tema}.png"), 1280, 1100, ajustar: w =>
        {
            Abrir(w, true);
            Clicar((Button)w.FindName("ManualToolsButton"));
        });
        Capturar(() => Tecnico(true, RelatorioCompleto()), Path.Combine(destino, $"bancada-conversa-{tema}.png"), 1280, 800, fundoDoTema: false, ajustar: w =>
        {
            Abrir(w, true);
            var painel = (AssistantPanel)w.FindName("AssistantScreen");
            painel.BeginAgent();
            painel.PersonSaid(L10n.T("workbench.ask.restarts"));
            painel.AgentStep("agent.tool.ver_estado");
            painel.AgentSaid("Encontrei duas falhas de aplicações e o processador chegou aos 62 °C. Suspeito que o calor o faça reiniciar. Posso fechar aplicações, limpar ficheiros temporários e voltar a medir.");
            _ = painel.ConfirmAsync(L10n.T("agent.confirm.changes"), default);
            Respirar();
        });
        Capturar(() => Tecnico(false), Path.Combine(destino, $"bancada-sem-telemovel-{tema}.png"), 960, 640, ajustar: w => Abrir(w, false));
    }

    /// <summary>
    /// Pseudo-locale dos três ecrãs completos DG-UX2 — a prova de clipping
    /// com strings ~35% maiores nos ecrãs a sério, não só nos componentes.
    /// </summary>
    private static void CapturasEcrasXx(string destino, string tema, DeviceReport relatorio,
        DeviceReport entregaAtual, OficinaDiag.Ui.AreaEcra areaPrincipal, ScanHistory historico)
    {
        var idioma = L10n.Current;
        try
        {
            L10n.Set("xx");
            Capturar(() => new MainWindow(), Path.Combine(destino, $"inicio-xx-{tema}.png"), 1280, 800,
                areaEcra: areaPrincipal);
            Capturar(() => ComRelatorio(new MainWindow(), relatorio),
                Path.Combine(destino, $"estado-xx-{tema}.png"), 1280, 800,
                areaEcra: areaPrincipal);
            Capturar(() => ComRelatorio(ComHistorico(historico), relatorio),
                Path.Combine(destino, $"resolver-xx-{tema}.png"), 1280, 800,
                areaEcra: areaPrincipal,
                ajustar: w => MostrarRedesign(w, "ShowResolver", $"resolver-xx-{tema}"));
            Capturar(() => ComRelatorio(ComHistorico(historico), entregaAtual),
                Path.Combine(destino, $"entregar-xx-{tema}.png"), 1280, 800,
                areaEcra: areaPrincipal,
                ajustar: w => MostrarRedesign(w, "ShowDelivery", $"entregar-xx-{tema}"));
            Capturar(() => ComRelatorio(ComHistorico(historico), relatorio),
                Path.Combine(destino, $"instalar-xx-{tema}.png"), 1280, 800,
                areaEcra: areaPrincipal,
                ajustar: w => MostrarRedesign(w, "ShowInstall", $"instalar-xx-{tema}"));
            // primeira utilização em pseudo-locale: o título de 36 px esticado
            // ~35% é onde o clipping aparece primeiro
            if (File.Exists(ConfigFile(destino))) File.Delete(ConfigFile(destino));
            Capturar(() => new MainWindow(), Path.Combine(destino, $"firstrun-xx-{tema}.png"), 940, 600,
                areaEcra: areaPrincipal,
                ajustar: w =>
                {
                    var ecra = (FrameworkElement)w.FindName("FirstRunScreen");
                    ecra.IsHitTestVisible = false;
                    Verificar($"firstrun-xx-{tema}: ecrã de primeira utilização visível", ecra.IsVisible);
                });
            SemearPerfilBalcao(destino);
            Capturar(() => JanelaCliente(relatorio),
                Path.Combine(destino, $"cliente-xx-{tema}.png"), 1280, 800,
                ajustar: w =>
                {
                    w.WindowState = WindowState.Normal;
                    w.Width = 1280;
                    w.Height = 800;
                });
        }
        finally { L10n.Set(idioma); }
    }

    private static T ForaDoEcra<T>(T janela) where T : Window
    {
        janela.WindowStartupLocation = WindowStartupLocation.Manual;
        janela.Left = -20_000;
        janela.Top = -20_000;
        janela.ShowInTaskbar = false;
        return janela;
    }

    /// <summary>Abre um diálogo fora do ecrã, como as capturas.</summary>
    private static void Abrir(Window janela)
    {
        ForaDoEcra(janela);
        janela.Show();
        Respirar();
    }

    private static void Fechar(Window janela)
    {
        try { janela.Close(); } catch { }
    }

    /// <summary>
    /// Abre o diálogo **como modal** — o único sítio onde `DialogResult` é
    /// aceite — e interage lá dentro por um `DispatcherTimer` de disparo único,
    /// que corre no loop do `ShowDialog`. Interagir no `Loaded` não servia:
    /// nesse momento a janela ainda não conta como diálogo, e foi por isso que
    /// o APLICAR/GUARDAR ficaram dois lotes sem prova nenhuma.
    /// </summary>
    private static bool? AbrirModal(Window janela, Action<Window> interagir, string rotulo,
        int timeoutMs = 15_000)
    {
        ForaDoEcra(janela);

        var interagiu = false;
        var estourou = false;
        var acao = new DispatcherTimer(DispatcherPriority.Background, janela.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(250),
        };
        acao.Tick += (_, _) =>
        {
            acao.Stop();
            interagiu = true;
            try { interagir(janela); }
            catch (Exception ex) { Anotar("UI", ex); }
        };
        // Sem prazo, uma validação inesperada deixa o `ShowDialog` a bloquear e
        // o run só acaba no vigia de 180 s, sem dizer qual diálogo foi.
        var prazo = new DispatcherTimer(DispatcherPriority.Background, janela.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(timeoutMs),
        };
        prazo.Tick += (_, _) =>
        {
            prazo.Stop();
            estourou = true;
            if (janela.IsLoaded) janela.Close();
        };

        acao.Start();
        prazo.Start();
        var resultado = janela.ShowDialog();
        prazo.Stop();

        Verificar($"{rotulo}: a interação correu dentro do modal", interagiu);
        Verificar($"{rotulo}: fechou em menos de {timeoutMs / 1000} s", !estourou);
        return resultado;
    }

    private static void ProvarFimDeSessao()
    {
        Console.WriteLine("== terminar sessão com relatório fictício ==");
        var historico = new ScanHistory(Path.Combine(Path.GetTempPath(),
            $"ui-shots-sessao-{Guid.NewGuid():N}.jsonl"));
        var janela = ComHistorico(historico);
        Abrir(janela);
        try
        {
            var aparelho = new DetectedDevice(DeviceKind.Android, "SESSAO-TESTE", "Pixel de teste", "ready");
            ChamarMainWindow(janela, "AttachDevice", aparelho);
            Definir(janela, "_report", RelatorioAtual());
            Definir(janela, "_reportDeviceId", aparelho.Id);
            Definir(janela, "_reference", RelatorioAnterior());
            ((TextBox)janela.FindName("WorkbenchQuestion")).Text = "dados do cliente anterior";
            typeof(MainWindow).GetMethod("EndSession", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(janela, null);
            object? Ler(string campo) => typeof(MainWindow)
                .GetField(campo, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(janela);
            Verificar("sessão: terminar limpa o relatório visível", Ler("_report") is null);
            Verificar("sessão: terminar limpa a referência anterior", Ler("_reference") is null);
            Verificar("sessão: terminar limpa a associação do relatório", Ler("_reportDeviceId") is null);
            Verificar("sessão: terminar limpa a pergunta do cliente",
                ((TextBox)janela.FindName("WorkbenchQuestion")).Text.Length == 0);
            Verificar("sessão: terminar permite uma nova sessão no aparelho ligado", Ativo(janela)?.Id == aparelho.Id);

            // A resposta é local e síncrona. A mudança USB ocorre com o agente ocupado.
            Definir(janela, "_report", RelatorioAtual());
            Definir(janela, "_reportDeviceId", aparelho.Id);
            var outro = new DetectedDevice(DeviceKind.Android, "SESSAO-B", "Segundo aparelho", "ready");
            var scan = (Button)janela.FindName("ScanButton");
            Func<DeviceReport, CancellationToken, Task> trocar = (_, _) =>
            {
                ChamarMainWindow(janela, "DetachDevice", aparelho);
                ChamarMainWindow(janela, "AttachDevice", outro);
                Verificar("sessão: leitura suspensa durante a resposta do agente", !scan.IsEnabled);
                return Task.CompletedTask;
            };
            var resposta = (Task)typeof(MainWindow).GetMethod("RunAgentAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(janela, [false, trocar])!;
            resposta.GetAwaiter().GetResult();
            Verificar("sessão: após a resposta do agente o novo aparelho fica pronto para ler e testar",
                Ativo(janela)?.Id == outro.Id && scan.IsEnabled && ((Button)janela.FindName("TestButton")).IsEnabled);
        }
        finally { Fechar(janela); }
    }

    /// <summary>
    /// Dois telemóveis no seletor, **sem hardware**: `AttachDevice` e
    /// `DetachDevice` são exactamente o que o `DeviceDetector` chama quando um
    /// aparelho liga ou desliga — chamá-los daqui é a mesma ronda, com os mesmos
    /// dados e os mesmos handlers. Prova o que o `T-09` pedia: o seletor só
    /// aparece com mais de um, o segundo não rouba a bancada, escolher troca o
    /// activo, desligar o activo passa para o outro e um estado sem OS completo
    /// desliga as ações.
    /// </summary>
    private static void ProvarDoisTelemoveis()
    {
        Console.WriteLine("== dois telemóveis no seletor (sem hardware) ==");
        ThemeManager.Apply(ThemeManager.Claro);
        L10n.Set("pt");

        var primeiro = new DetectedDevice(DeviceKind.Android, "AAA111", "Pixel 8 (Android)", "ready");
        var segundo = new DetectedDevice(DeviceKind.Android, "BBB222", "Galaxy S23 (Android)", "ready");
        var porAutorizar = new DetectedDevice(DeviceKind.Ios, "CCC333", "iPhone 14 (iOS)", "unauthorized");

        var janela = new MainWindow();
        Abrir(janela);
        try
        {
            var seletor = janela.FindName("DeviceSelector") as ComboBox;
            var scan = janela.FindName("ScanButton") as Button;
            var teste = janela.FindName("TestButton") as Button;
            var bancada = janela.FindName("BenchButton") as Button;
            var estado = janela.FindName("StatusText") as TextBlock;
            var consola = janela.FindName("Console") as TextBox;
            if (seletor is null || scan is null || teste is null || bancada is null || estado is null)
            {
                Verificar("seletor: os controlos existem", false);
                return;
            }

            ChamarMainWindow(janela, "AttachDevice", primeiro);
            Verificar("seletor: um aparelho — escondido",
                seletor.Visibility == Visibility.Collapsed && Ativo(janela)?.Id == primeiro.Id);

            ChamarMainWindow(janela, "AttachDevice", segundo);
            Verificar("seletor: dois aparelhos — aparece",
                seletor.Visibility == Visibility.Visible && seletor.Items.Count == 2);
            Verificar("seletor: o 2º aparelho não rouba a bancada", Ativo(janela)?.Id == primeiro.Id);
            Verificar("seletor: mostra o aparelho ativo",
                (seletor.SelectedItem as DetectedDevice)?.Id == primeiro.Id);

            // Escolher no seletor é o gesto do utilizador: o caminho passa a ser
            // o handler `DeviceSelector_Changed`, não a chamada direta.
            seletor.SelectedItem = seletor.Items.OfType<DetectedDevice>().First(x => x.Id == segundo.Id);
            Respirar();
            Verificar("seletor: escolher troca o aparelho ativo", Ativo(janela)?.Id == segundo.Id);
            Verificar("seletor: a troca vai para a consola",
                consola is not null && consola.Text.Contains(L10n.F("log.devswitch", segundo.Label)));

            // Desligar o ativo não pode deixar a bancada morta.
            ChamarMainWindow(janela, "DetachDevice", segundo);
            Verificar("seletor: desligar o ativo passa para o outro",
                Ativo(janela)?.Id == primeiro.Id && seletor.Items.Count == 1);
            Verificar("seletor: volta a esconder com um só",
                seletor.Visibility == Visibility.Collapsed && scan.IsEnabled);

            // Estado sem OS completo: entra na lista mas desliga as ações.
            ChamarMainWindow(janela, "AttachDevice", porAutorizar);
            seletor.SelectedItem = seletor.Items.OfType<DetectedDevice>().First(x => x.Id == porAutorizar.Id);
            Respirar();
            Verificar("seletor: o aparelho por autorizar fica ativo", Ativo(janela)?.Id == porAutorizar.Id);
            Verificar("seletor: sem OS completo as ações desligam",
                !scan.IsEnabled && !teste.IsEnabled && !bancada.IsEnabled);
            Verificar("seletor: o estado diz o que fazer",
                estado.Text == L10n.F("status.unauthorized", porAutorizar.Label));

            ChamarMainWindow(janela, "DetachDevice", porAutorizar);
            Verificar("seletor: tirar o por autorizar devolve a bancada ao outro",
                Ativo(janela)?.Id == primeiro.Id && scan.IsEnabled && teste.IsEnabled);

            ChamarMainWindow(janela, "DetachDevice", primeiro);
            Verificar("seletor: sem aparelhos volta a «a vigiar»",
                Ativo(janela) is null && estado.Text == L10n.T("status.watching") && scan.IsEnabled);
        }
        finally { Fechar(janela); }
    }

    /// <summary>
    /// Regressão da bancada real: um telemóvel ligado durante a primeira
    /// utilização não pode disparar o scan nem o consentimento do bugreport
    /// por baixo do ecrã de boas-vindas. A prova usa um iOS sintético para
    /// não abrir consentimento nenhum quando o scan retomado arranca — o que se
    /// mede é a ordem da UI, não a recolha.
    /// </summary>
    private static void ProvarPrimeiraUtilizacaoSemScanEscondido(string destino)
    {
        Console.WriteLine("== primeira utilização não esconde o scan automático ==");
        ThemeManager.Apply(ThemeManager.Claro);
        L10n.Set("pt");
        if (File.Exists(ConfigFile(destino))) File.Delete(ConfigFile(destino));

        var campo = typeof(MainWindow).GetField("_autoScanAoLigar", BindingFlags.NonPublic | BindingFlags.Static)!;
        var anterior = (bool)campo.GetValue(null)!;
        campo.SetValue(null, true);
        var serial = $"IOS-FIRST-{Environment.ProcessId}";
        // Histórico temporário injetado: com `new MainWindow()` o scan
        // sintético gravava no histórico REAL do utilizador — e a gravação
        // purga entradas com mais de 90 dias (retenção predefinida do config
        // limpo), mesmo quando a oficina escolheu retenção sem limite.
        var historicoPath = Path.Combine(destino, $"firstrun-history-{Environment.ProcessId}.json");
        try { File.Delete(historicoPath); } catch { }
        try
        {
            var janela = ComHistorico(new ScanHistory(historicoPath));
            Abrir(janela);
            try
            {
                var primeiroEcrã = janela.FindName("FirstRunScreen") as FrameworkElement;
                var consola = janela.FindName("Console") as TextBox;
                Verificar("entrada: primeira utilização abre sem perfil guardado",
                    primeiroEcrã?.Visibility == Visibility.Visible);
                if (primeiroEcrã is null || consola is null) return;

                ChamarMainWindow(janela, "AttachDevice",
                    new DetectedDevice(DeviceKind.Ios, serial, "iPhone de teste (iOS)", "ready"));
                Respirar();
                Verificar("entrada: ligar o cabo durante a primeira utilização não arranca scan",
                    !consola.Text.Contains(L10n.T("log.scan.run"), StringComparison.Ordinal));

                var cartaoBalcao = Descendentes<RadioButton>(primeiroEcrã).FirstOrDefault(b => b.Name == "CardShop");
                var continuar = Descendentes<Button>(primeiroEcrã).FirstOrDefault(b => b.Name == "ContinueButton");
                Verificar("entrada: cartão de balcão e continuar existem",
                    cartaoBalcao is not null && continuar is not null);
                if (cartaoBalcao is null || continuar is null) return;

                Clicar(cartaoBalcao);
                Clicar(continuar);
                Respirar();
                Verificar("entrada: continuar fecha a primeira utilização",
                    primeiroEcrã.Visibility == Visibility.Collapsed);
                Verificar("entrada: a pergunta sobre os erros aparece antes do scan",
                    ConsentimentosDeScan().Count == 1
                    && !consola.Text.Contains(L10n.T("log.scan.run"), StringComparison.Ordinal));
                Verificar("entrada: sem resposta não fica nada decidido", DiagConfig.Load().ReportProblems is null);
                foreach (var pergunta in ConsentimentosDeScan()) RecusarConsentimentoDeScan(pergunta);
                Respirar();
                Verificar("entrada: responder «Não» fica gravado e não volta a perguntar",
                    DiagConfig.Load().ReportProblems == false && ConsentimentosDeScan().Count == 0);
                Verificar("entrada: o scan automático arranca depois da entrada fechar",
                    consola.Text.Contains(L10n.T("log.scan.run"), StringComparison.Ordinal));

                // Esperar que o scan termine antes de fechar/apagar: a
                // continuação assíncrona grava o histórico (agora o
                // temporário) e não pode ficar a correr depois do ficheiro
                // ir abaixo — nem o fecho da janela a pode cortar a meio.
                var espera = Environment.TickCount64;
                while (Environment.TickCount64 - espera < 30_000
                    && !consola.Text.Contains(L10n.T("log.scan.done"), StringComparison.Ordinal)
                    && !consola.Text.Contains("scan parcial", StringComparison.Ordinal)
                    && !File.Exists(historicoPath))
                    Respirar();
                // Mesmo sem linha de log, a gravação no ficheiro temporário é
                // a prova de que a continuação assentou.
                for (var i = 0; i < 100 && !File.Exists(historicoPath); i++) Respirar();
            }
            finally { Fechar(janela); }
        }
        finally
        {
            try { File.Delete(historicoPath); } catch { }
            campo.SetValue(null, anterior);
            SemearPerfilBalcao(destino);
        }
    }

    /// <summary>
    /// Regressão vista no Samsung A10 real: o separador continuava «ligado
    /// agora» depois de o adb deixar de enumerar o aparelho, e o Início não
    /// oferecia caminho de volta quando um scan falhava ou era cancelado.
    /// Usa iOS sintético para o clique não abrir o consentimento do bugreport;
    /// o scan é cancelado logo — mede-se a ligação da UI, não a recolha.
    /// </summary>
    private static void ProvarLigacaoDoRedesenho()
    {
        Console.WriteLine("== ligação USB visível no redesenho ==");
        ThemeManager.Apply(ThemeManager.Claro);
        L10n.Set("pt");

        var serial = $"IOS-LINK-{Environment.ProcessId}";
        var iphone = new DetectedDevice(DeviceKind.Ios, serial, "iPhone de bancada (iOS)", "ready");

        // Início sem relatório: o aparelho aparece no desenho e há um caminho
        // explícito para começar/repetir quando o automático já foi consumido.
        var janela = new MainWindow();
        Abrir(janela);
        try
        {
            var home = janela.FindName("HomeScreen") as HomeView;
            var scanHome = home?.FindName("ScanButton") as Button;
            var phone = (home?.FindName("PreviewPhone") as FrameworkElement)?.FindName("DisplayCaption") as TextBlock;
            var consola = janela.FindName("Console") as TextBox;
            Verificar("ligação: os controlos do Início existem",
                home is not null && scanHome is not null && phone is not null && consola is not null);
            if (home is null || scanHome is null || phone is null || consola is null) return;

            Verificar("ligação: sem aparelho o Início mostra o placeholder",
                phone.Text == L10n.T("home.phone.placeholder"));
            Verificar("ligação: sem aparelho não há botão de scan falso",
                scanHome.Visibility == Visibility.Collapsed);

            ChamarMainWindow(janela, "AttachDevice", iphone);
            Respirar();
            Verificar("ligação: o aparelho aparece no desenho do Início",
                phone.Text == iphone.Label);
            Verificar("ligação: aparelho pronto mostra começar diagnóstico",
                scanHome.Visibility == Visibility.Visible);

            // A nova tentativa é por ligação física com ausência real: sair
            // do USB marca a saída e só uma ausência longa rearma; um scan
            // concluído continua protegido pelo _reportDeviceId — não há ciclo.
            var tentativas = (HashSet<string>)typeof(MainWindow)
                .GetField("_autoScanAttempted", BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetValue(janela)!;
            tentativas.Add(serial);
            tentativas.Add(serial + "!");
            // A tentativa é por ligação FÍSICA, mas o rearme não é imediato:
            // o detach só marca a hora da saída e quem decide é o attach —
            // menos de ~8 s fora é reenumeração do adb/troca de transporte e
            // NÃO pode disparar scan nem consentimento sem cabo mexido.
            ChamarMainWindow(janela, "DetachDevice", iphone);
            Respirar();
            Verificar("ligação: desligar não rearma a tentativa de imediato",
                tentativas.Contains(serial) && tentativas.Contains(serial + "!"));
            Verificar("ligação: desligar repõe o placeholder do Início",
                phone.Text == L10n.T("home.phone.placeholder"));
            Verificar("ligação: desligar esconde o botão de scan",
                scanHome.Visibility == Visibility.Collapsed);

            // Ausência real: o marcador recuado além dos ~8 s simula um cabo
            // que esteve mesmo fora — o attach seguinte rearma a tentativa.
            var marcadores = (System.Collections.Generic.Dictionary<string, DateTimeOffset>)typeof(MainWindow)
                .GetField("_autoScanDetachedUtc", BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetValue(janela)!;
            var canonico = serial.TrimEnd('!');
            marcadores[canonico] = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(9);
            ChamarMainWindow(janela, "AttachDevice", iphone);
            Respirar();
            Verificar("ligação: ausência real rearma a tentativa automática",
                !tentativas.Contains(serial) && !tentativas.Contains(serial + "!"));
            // Rearmado: o automático arranca sozinho — cancela-se já para a
            // prova não depender da recolha e o clique manual mede-se depois.
            Verificar("ligação: o automático arranca depois do rearme",
                Esperar(() => (home.FindName("CancelOperationButton") as Button)?.Visibility == Visibility.Visible
                    || (janela.FindName("BusyCancelButton") as Button)?.Visibility == Visibility.Visible, 4000));
            Verificar("ligação: o scan automático cancela mesmo", CancelarOperacao(janela));

            consola.Clear();
            Verificar("ligação: o botão do Início aceita o clique", Clicar(scanHome));
            Verificar("ligação: o botão do Início arranca um scan real",
                consola.Text.Contains(L10n.T("log.scan.run"), StringComparison.Ordinal));
            var cancelarInicio = home.FindName("CancelOperationButton") as Button;
            Verificar("ligação: scan do Início mostra operação viva e cancelamento",
                cancelarInicio?.Visibility == Visibility.Visible);
            Verificar("ligação: scan do Início cancela mesmo",
                CancelarOperacao(janela));
        }
        finally { Fechar(janela); }

        // Separador do relatório: o estado acompanha attach/detach sem esperar
        // por uma mudança de separador, e «outro aparelho» não ressuscita o
        // aparelho do relatório.
        var relatorio = RelatorioAtual();
        var janelaRelatorio = ComRelatorio(new MainWindow(), relatorio);
        Definir(janelaRelatorio, "_reportDeviceId", serial);
        Abrir(janelaRelatorio);
        try
        {
            var nav = janelaRelatorio.FindName("RedesignNav") as DeviceNav;
            var estado = janelaRelatorio.FindName("StateScreen") as StateView;
            var repetir = estado?.FindName("RescanButton") as Button;
            var consola = janelaRelatorio.FindName("Console") as TextBox;
            Verificar("ligação: separador e repetir diagnóstico existem",
                nav is not null && repetir is not null && consola is not null);
            if (nav is null || repetir is null || consola is null) return;

            Verificar("ligação: relatório sem o aparelho diz desligado",
                nav.DeviceStatus == L10n.T("state.device.disconnected"));
            ChamarMainWindow(janelaRelatorio, "AttachDevice", iphone);
            Respirar();
            Verificar("ligação: voltar a ligar atualiza o separador",
                nav.DeviceStatus == L10n.T("state.connected.now"));
            ChamarMainWindow(janelaRelatorio, "DetachDevice", iphone);
            Respirar();
            Verificar("ligação: desligar atualiza o separador sem trocar de ecrã",
                nav.DeviceStatus == L10n.T("state.device.disconnected"));

            var outro = new DetectedDevice(DeviceKind.Ios, serial + "-OUTRO", "Outro iPhone (iOS)", "ready");
            ChamarMainWindow(janelaRelatorio, "AttachDevice", outro);
            Respirar();
            Verificar("ligação: outro aparelho não ressuscita o aparelho do relatório",
                nav.DeviceStatus == L10n.T("state.device.disconnected"));
            ChamarMainWindow(janelaRelatorio, "DetachDevice", outro);
            ChamarMainWindow(janelaRelatorio, "AttachDevice", iphone);
            Respirar();

            consola.Clear();
            Verificar("ligação: repetir diagnóstico aceita o clique", Clicar(repetir));
            Verificar("ligação: repetir diagnóstico arranca um scan real",
                consola.Text.Contains(L10n.T("log.scan.run"), StringComparison.Ordinal));
            var barraPartilhada = janelaRelatorio.FindName("BusyBar") as Border;
            var cancelarPartilhado = janelaRelatorio.FindName("BusyCancelButton") as Button;
            Verificar("ligação: repetir diagnóstico mostra operação viva fora do Início",
                barraPartilhada?.Visibility == Visibility.Visible
                && cancelarPartilhado?.Visibility == Visibility.Visible);
            Verificar("ligação: repetir diagnóstico cancela mesmo",
                CancelarOperacao(janelaRelatorio));
        }
        finally { Fechar(janelaRelatorio); }
    }

    /// <summary>
    /// A bancada técnica vive agora integrada no shell do redesenho (LegacyShell
    /// aposentada): em modo Balcão fica escondida; em modo Técnico o botão do
    /// Estado abre a Bancada dentro do mesmo shell com SCAN+, Perfil, Espelho,
    /// Apps, Serviços, Manutenção e Comparar, e o botão Voltar regressa ao Estado.
    /// </summary>
    private static void ProvarBancadaTecnica()
    {
        Console.WriteLine("== bancada técnica acessível no redesenho ==");
        ThemeManager.Apply(ThemeManager.Claro);
        L10n.Set("pt");

        var relatorio = RelatorioAtual();

        var balcao = ComRelatorio(new MainWindow(), relatorio);
        Abrir(balcao);
        try
        {
            var estado = balcao.FindName("StateScreen") as StateView;
            var botao = estado?.FindName("WorkbenchButton") as Button;
            Verificar("bancada: em balcão a entrada técnica fica escondida",
                botao?.Visibility == Visibility.Collapsed);
        }
        finally { Fechar(balcao); }

        var janela = ComRelatorio(new MainWindow(), relatorio);
        Definir(janela, "_profile", UserProfile.Tecnico);
        Abrir(janela);
        try
        {
            var estado = janela.FindName("StateScreen") as StateView;
            var botao = estado?.FindName("WorkbenchButton") as Button;
            var bancada = janela.FindName("WorkbenchScreen") as FrameworkElement;
            var redesign = janela.FindName("RedesignShell") as FrameworkElement;
            var comparar = janela.FindName("CompareCard") as FrameworkElement;
            var voltar = janela.FindName("WorkbenchBackButton") as Button;
            Verificar("bancada: controlos de entrada e navegação existem",
                botao is not null && bancada is not null && redesign is not null
                && comparar is not null && voltar is not null
                && janela.FindName("LegacyShell") is null);
            if (botao is null || bancada is null || redesign is null
                || comparar is null || voltar is null) return;

            Verificar("bancada: modo técnico mostra a entrada explícita",
                // Em janelas baixas o atalho sai da lista; o separador está sempre lá.
                (janela.FindName("RedesignNav") as FrameworkElement)?.FindName("BancadaButton") is Button { IsVisible: true });
            Verificar("bancada: a entrada aceita o clique", Clicar(botao));
            Respirar();
            Verificar("bancada: o clique abre a bancada técnica dentro do redesenho",
                bancada.Visibility == Visibility.Visible && redesign.Visibility == Visibility.Visible);
            Verificar("bancada: as ações técnicas da bancada existem",
                janela.FindName("TestButton") is Button
                && janela.FindName("BenchButton") is Button
                && janela.FindName("PerfButton") is Button
                && janela.FindName("DeepButton") is Button
                && janela.FindName("MirrorButton") is Button
                && janela.FindName("AppsButton") is Button
                && janela.FindName("ServiceButton") is Button
                && janela.FindName("MaintenanceButton") is Button
                && janela.FindName("CompareButton") is Button);
            var manuais = (FrameworkElement)janela.FindName("ManualTools");
            var trocar = (Button)janela.FindName("ManualToolsButton");
            Verificar("bancada: abre com a IA à frente e as ferramentas à mão fechadas",
                janela.FindName("WorkbenchAsk") is Border { IsVisible: true } && !manuais.IsVisible
                && janela.FindName("WorkbenchQuestion") is TextBox { IsEnabled: true }
                && janela.FindName("WorkbenchExamples") is WrapPanel { Children.Count: 3 });
            Clicar(trocar);
            Respirar();
            Verificar("bancada: as ferramentas à mão tomam o lugar da IA, e o botão diz como voltar",
                manuais.IsVisible && janela.FindName("WorkbenchAsk") is Border { IsVisible: false }
                && trocar.Content as string == L10n.T("workbench.ask.back"));
            var linhas = Descendentes<ToolRow>(bancada).ToList();
            Verificar($"bancada: cada ferramenta diz o nome e para que serve ({linhas.Count})",
                linhas.Count == 11 && linhas.All(l => l.Header is string { Length: > 0 } && l.Description is { Length: > 0 }
                    && l.Content is Button { Content: string { Length: > 0 } }));
            Verificar("bancada: sem telemóvel, o motivo aparece no lugar do botão",
                janela.FindName("BenchRow") is ToolRow potencia
                && Descendentes<TextBlock>(potencia).Any(x => x.IsVisible && x.Text == L10n.T("tools.why.phone"))
                && !Descendentes<Button>(potencia).Any(b => b.IsVisible));
            Verificar("bancada: a consola abre fechada", janela.FindName("TechnicalData") is Expander { IsExpanded: false });
            Clicar((Button)janela.FindName("PerfButton"));
            Respirar();
            Verificar("bancada: com a consola fechada, a resposta da ferramenta vê-se na barra de avisos",
                janela.FindName("SessionText") is TextBlock { IsVisible: true } resposta && resposta.Text == L10n.T("log.nodev.usb"));
            const BindingFlags interno = BindingFlags.Instance | BindingFlags.NonPublic;
            var aparelhoAntes = typeof(MainWindow).GetField("_current", interno)!.GetValue(janela);
            Definir(janela, "_current", new DetectedDevice(DeviceKind.Ios, "RECOVERY-BANCADA", "iPhone", "iosrecovery"));
            typeof(MainWindow).GetMethod("NotifyUser", interno)!.Invoke(janela, ["resposta de teste"]);
            Verificar("bancada: em modo de serviço, a resposta da ferramenta junta-se ao estado",
                janela.FindName("SessionText") is TextBlock { IsVisible: true } junta
                && junta.Text.EndsWith("\nresposta de teste", StringComparison.Ordinal) && junta.Text.Length > 20);
            Definir(janela, "_current", aparelhoAntes);
            typeof(MainWindow).GetMethod("UpdateSessionBar", interno)!.Invoke(janela, null);
            Verificar("bancada: secção de comparação fica visível na bancada",
                comparar.Visibility == Visibility.Visible);
            Verificar("bancada: botão de relatório IA geral existe e fica ativo com relatório",
                janela.FindName("AiButton") is Button aiBtn && aiBtn.Visibility == Visibility.Visible && aiBtn.IsEnabled);

            var assistente = (AssistantPanel)janela.FindName("AssistantScreen");
            OficinaDiag.Cloud.ChristmasOffer.Override = true;
            Clicar(trocar);
            Respirar();
            ((TextBox)janela.FindName("WorkbenchQuestion")).Text = "reinicia sozinho";
            Clicar((Button)janela.FindName("WorkbenchAskButton"));
            Respirar();
            Verificar("bancada: o pedido segue para a IA, que pede o sim antes de enviar",
                assistente.IsVisible && bancada.IsVisible
                && Descendentes<TextBox>(assistente).Any(t => t.Text == "reinicia sozinho")
                && Descendentes<TextBox>(assistente).Any(t => t.Text == L10n.T("agent.talk.consent")));
            Verificar("bancada: a conversa ocupa a página toda",
                assistente.Wide && Math.Abs(assistente.ActualWidth - ((FrameworkElement)janela.FindName("WorkArea")).ActualWidth) < 1);
            Verificar("bancada: com a IA a trabalhar, as ferramentas à mão esperam", !trocar.IsEnabled && !voltar.IsEnabled);
            if (Descendentes<Button>(assistente).FirstOrDefault(b => b.Content as string == L10n.T("agent.confirm.no")) is { } recusar)
                Clicar(recusar);
            Respirar();
            OficinaDiag.Cloud.ChristmasOffer.Override = false;
            Verificar("bancada: acabada a conversa, as ferramentas à mão voltam", trocar.IsEnabled && voltar.IsEnabled);
            Clicar(trocar);
            Respirar();
            var aMao = manuais.IsVisible && !assistente.IsVisible;
            Clicar(trocar);
            Respirar();
            Verificar("bancada: ir às ferramentas e voltar não perde a conversa",
                aMao && assistente.IsVisible && Descendentes<TextBox>(assistente).Any(t => t.Text == "reinicia sozinho"));

            Verificar("bancada: o botão voltar devolve o ecrã Estado", Clicar(voltar));
            Respirar();
            Verificar("bancada: o regresso mantém o redesenho e fecha a bancada",
                redesign.Visibility == Visibility.Visible && bancada.Visibility == Visibility.Collapsed
                && estado?.Visibility == Visibility.Visible);
            Verificar("bancada: fora dela, a conversa volta à coluna", !assistente.Wide);

            // Durante uma leitura, voltar, mudar de perfil ou abrir a bancada
            // não pode trocar o ecrã da leitura pelo resultado antigo.
            var inicio = janela.FindName("HomeScreen") as FrameworkElement;
            Definir(janela, "_scanReadingActive", true);
            foreach (var caminho in new[] { "ShowWorkbench", "ShowRedesign" })
            {
                var metodo = typeof(MainWindow).GetMethod(caminho, BindingFlags.Instance | BindingFlags.NonPublic)!;
                metodo.Invoke(janela, metodo.GetParameters().Length == 0 ? null : [false]);
                Respirar();
                Verificar($"bancada: a leitura a decorrer fica à vista ({caminho})",
                    bancada.Visibility == Visibility.Collapsed
                    && (caminho == "ShowWorkbench" || (inicio?.Visibility == Visibility.Visible
                        && estado?.Visibility == Visibility.Collapsed)));
            }
            Definir(janela, "_scanReadingActive", false);
        }
        finally { Fechar(janela); }

        // Regressão #135: aparelho limpo (sem avisos de bateria, temperatura ou armazenamento)
        // tem de expor o relatório IA geral tanto no Estado como na Bancada.
        var limpo = new DeviceReport
        {
            Platform = "android",
            Device = { Brand = "Google", Model = "Pixel 8", Serial = "CLEAN001", Os = "Android", OsVersion = "14" },
        };
        limpo.Set("battery.capacity", "pass", "96%", "saudável");
        limpo.Set("storage", "info", "32 GB / 128 GB", "livre");
        var janelaLimpa = ComRelatorio(new MainWindow(), limpo);
        Definir(janelaLimpa, "_profile", UserProfile.Tecnico);
        Abrir(janelaLimpa);
        try
        {
            var estadoLimpo = janelaLimpa.FindName("StateScreen") as StateView;
            var assistenteLimpo = janelaLimpa.FindName("AssistantScreen") as AssistantPanel;
            var ofertaIa = assistenteLimpo?.FindName("AiOffer") as FrameworkElement;
            Verificar("bancada: relatório IA geral visível no assistente sem avisos",
                ofertaIa is { Visibility: Visibility.Visible, IsEnabled: true });

            var entrar = estadoLimpo?.FindName("WorkbenchButton") as Button;
            if (entrar is not null) Clicar(entrar);
            Respirar();
            Verificar("bancada: relatório IA geral ativo na Bancada sem avisos",
                janelaLimpa.FindName("AiButton") is Button aiLimpo && aiLimpo.Visibility == Visibility.Visible && aiLimpo.IsEnabled);

            // Regressão #139 (_busy): durante um scan, oferta IA e botões IA ficam desativados
            // e voltam a ficar ativos quando o scan termina.
            var aiBotaoBusy = janelaLimpa.FindName("AiButton") as Button;
            var maintAiBotaoBusy = janelaLimpa.FindName("MaintenanceAiButton") as Button;
            typeof(MainWindow).GetMethod("BeginBusy", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(janelaLimpa, ["A recolher...", true]);
            Respirar();
            var desativadoAoEntrar =
                Equals(ofertaIa?.ReadLocalValue(UIElement.IsEnabledProperty), false)
                && ofertaIa?.IsEnabled == false
                && aiBotaoBusy?.IsEnabled == false
                && maintAiBotaoBusy?.IsEnabled == false;
            typeof(MainWindow).GetMethod("UpdateAiButtons", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(janelaLimpa, null);
            Respirar();
            Verificar("bancada: oferta IA e botões IA desativados durante o scan (_busy)",
                desativadoAoEntrar
                && Equals(ofertaIa?.ReadLocalValue(UIElement.IsEnabledProperty), false)
                && ofertaIa?.IsEnabled == false
                && aiBotaoBusy?.IsEnabled == false
                && maintAiBotaoBusy?.IsEnabled == false);

            typeof(MainWindow).GetMethod("EndBusy", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(janelaLimpa, null);
            Respirar();
            Verificar("bancada: oferta IA e botões IA ativos no fim do scan",
                Equals(ofertaIa?.ReadLocalValue(UIElement.IsEnabledProperty), true)
                && ofertaIa?.IsEnabled == true
                && aiBotaoBusy?.IsEnabled == true
                && maintAiBotaoBusy?.IsEnabled == true);
        }
        finally { Fechar(janelaLimpa); }
    }

    /// <summary>
    /// Corrida vista no Samsung A10 real: ligar o cabo arma o scan automático;
    /// um clique manual antes de ele despachar punha dois scans em fila. Aqui o
    /// automático fica armado, o manual ganha a corrida e só pode haver um arranque,
    /// sem pergunta nenhuma. A pergunta é só da análise profunda, e um «não» não lê nada.
    /// </summary>
    private static void ProvarConsentimentoUnicoDeScan()
    {
        Console.WriteLine("== consentimento único na corrida do scan ==");
        ThemeManager.Apply(ThemeManager.Claro);
        L10n.Set("pt");

        var campo = typeof(MainWindow).GetField("_autoScanAoLigar", BindingFlags.NonPublic | BindingFlags.Static)!;
        var anterior = (bool)campo.GetValue(null)!;
        campo.SetValue(null, true);
        try
        {
            var serial = $"AND-RACE-{Environment.ProcessId}";
            var android = new DetectedDevice(DeviceKind.Android, serial, "Samsung de corrida (Android)", "ready");
            var janela = new MainWindow();
            Abrir(janela);
            try
            {
                var home = janela.FindName("HomeScreen") as HomeView;
                var scanHome = home?.FindName("ScanButton") as Button;
                var consola = janela.FindName("Console") as TextBox;
                Verificar("consentimento: controlos da corrida existem",
                    home is not null && scanHome is not null && consola is not null);
                if (home is null || scanHome is null || consola is null) return;

                int Arranques() => consola.Text.Split(
                    new[] { L10n.T("log.scan.run") }, StringSplitOptions.None).Length - 1;

                // Nada de Respirar aqui: é essa ausência de bombeamento que
                // deixa o automático na fila até o clique manual arrancar.
                ChamarMainWindow(janela, "AttachDevice", android);
                Verificar("consentimento: a corrida manual/automática fica armada",
                    scanHome.Visibility == Visibility.Visible);
                Verificar("consentimento: o scan manual aceita o clique", Clicar(scanHome));
                Verificar("consentimento: a normal não faz perguntas", ConsentimentosDeScan().Count == 0);
                CancelarOperacao(janela);
                Pausa(400);
                Verificar("consentimento: só um scan arrancou", Arranques() == 1);
                Verificar("consentimento: não fica nenhuma pergunta à espreita", ConsentimentosDeScan().Count == 0);

                // A análise profunda pergunta uma vez, e um «não» não começa leitura nenhuma.
                Definir(janela, "_current", android);
                var respostas = ResponderConsentimentosDeScanNaoContando();
                var profunda = (Button)janela.FindName("DeepButton");
                profunda.IsEnabled = true;
                Clicar(profunda);
                while (!respostas.IsCompleted) Pausa(20);
                var contagem = respostas.GetAwaiter().GetResult();
                Pausa(400);
                Verificar("consentimento: a análise profunda pergunta uma só vez",
                    contagem.MaximoSimultaneos == 1 && contagem.Respondidos == 1);
                Verificar("consentimento: um «não» à análise profunda não começa leitura nenhuma", Arranques() == 1);

                // Uma pergunta feita na Bancada começa uma leitura. Se ela não acabar, o texto não se perde.
                Definir(janela, "_report", null);
                Definir(janela, "_reportDeviceId", null);
                ((Button)janela.FindName("ScanButton")).IsEnabled = true;
                void Selecionar(DetectedDevice? aparelho) => typeof(MainWindow)
                    .GetMethod("SelectDevice", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(janela, [aparelho, false]);
                ChamarMainWindow(janela, "AskFromWorkbench", "reinicia sozinho");
                Verificar("bancada: a pergunta começa uma leitura", Esperar(() => Arranques() == 2, 5_000));
                // Tirar o telemóvel a meio cancela a leitura que a pergunta começou.
                Selecionar(null);
                var caixa = (TextBox)janela.FindName("WorkbenchQuestion");
                var rascunhos = (Dictionary<string, string>)typeof(MainWindow)
                    .GetField("_questionDrafts", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(janela)!;
                Verificar("bancada: o pedido cancelado fica guardado para o dono",
                    Esperar(() => rascunhos.ContainsKey(serial), 5_000));
                Verificar("bancada: a pergunta não aparece sem o aparelho",
                    caixa.Text.Length == 0);
                var outro = new DetectedDevice(DeviceKind.Android, serial + "-B!", "Outro aparelho", "unauthorized");
                Selecionar(outro);
                Verificar("bancada: outro cliente não recebe a pergunta cancelada", caixa.Text.Length == 0);
                caixa.Text = "pergunta do outro cliente";
                Selecionar(android);
                Verificar("bancada: a pergunta volta ao aparelho original", caixa.Text == "reinicia sozinho");
                Selecionar(outro);
                Verificar("bancada: o outro cliente conserva o seu rascunho", caixa.Text == "pergunta do outro cliente");
            }
            finally { Fechar(janela); }
        }
        finally { campo.SetValue(null, anterior); }
    }


    private static List<TechnicianConsentDialog> ConsentimentosTecnicos()
    {
        var app = Application.Current;
        if (app is null) return [];
        List<TechnicianConsentDialog> Ler() => app.Windows.OfType<TechnicianConsentDialog>()
            .Where(w => w.IsLoaded && w.IsVisible).ToList();
        return app.Dispatcher.CheckAccess() ? Ler() : app.Dispatcher.Invoke(Ler);
    }

    /// <summary>
    /// Erro 31: sem guarda de reentrada em ShowTechnicianConsent, a fila
    /// Background do arranque ou um segundo disparo abre dois modais
    /// TechnicianConsentDialog sobrepostos. Esta prova dispara a corrida real e
    /// garante que só existe um diálogo de cada vez e que aceitar mantém o perfil Técnico.
    /// </summary>
    private static void ProvarConsentimentoUnicoDeTecnico(string destino)
    {
        Console.WriteLine("== consentimento único no modo técnico ==");
        ThemeManager.Apply(ThemeManager.Claro);
        L10n.Set("pt");

        Task<(int Maximo, int Respondidos)> ObservarEAceitar(MainWindow janela, Action dispararReentrada) => Task.Run(() =>
        {
            var prazo = Environment.TickCount64 + 10_000;
            while (ConsentimentosTecnicos().Count == 0 && Environment.TickCount64 < prazo)
                Thread.Sleep(30);
            if (ConsentimentosTecnicos().Count == 0) return (0, 0);

            janela.Dispatcher.InvokeAsync(dispararReentrada, DispatcherPriority.Send);

            var maximo = 0;
            var fimObs = Environment.TickCount64 + 700;
            while (Environment.TickCount64 < fimObs)
            {
                maximo = Math.Max(maximo, ConsentimentosTecnicos().Count);
                Thread.Sleep(40);
            }

            var respondidos = 0;
            for (var tentativa = 0; tentativa < 6; tentativa++)
            {
                var abertos = ConsentimentosTecnicos();
                if (abertos.Count == 0) break;
                var topo = abertos[^1];
                var aceitar = abertos.Count == 1;
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    if (!topo.IsVisible) return;
                    if (aceitar)
                    {
                        if (topo.FindName("ConsentCheck") is CheckBox chk) chk.IsChecked = true;
                        if (topo.FindName("EnterButton") is Button ent) Clicar(ent);
                    }
                    else
                    {
                        if (topo.FindName("StayButton") is Button ficar) Clicar(ficar);
                    }
                });
                respondidos++;
                var fimFecho = Environment.TickCount64 + 3_000;
                while (ConsentimentosTecnicos().Contains(topo) && Environment.TickCount64 < fimFecho)
                    Thread.Sleep(30);
            }
            return (maximo, respondidos);
        });

        try
        {
            // Cenário A: arranque com perfil técnico sem consentimento (fila Background)
            // + ApplyProfile(Tecnico) imediato e reentrante.
            var cfg = DiagConfig.Load();
            cfg.Profile = "tecnico";
            cfg.TechnicianConsentAt = null;
            cfg.TechnicianConsentVersion = null;
            cfg.Save();

            var janela = new MainWindow();
            // O observador arranca ANTES de Abrir(janela): Abrir chama Respirar(),
            // que despacha o callback Background do arranque e abre o 1.º modal.
            var obs = ObservarEAceitar(janela, () =>
                typeof(MainWindow).GetMethod("ApplyProfile", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(janela, [UserProfile.Tecnico, false]));
            Abrir(janela);
            try
            {
                while (!obs.IsCompleted) Pausa(20);
                var (maximo, respondidos) = obs.GetAwaiter().GetResult();
                Pausa(250);

                var perfilFinal = typeof(MainWindow).GetField("_profile",
                    BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(janela);
                var abertoFinal = (bool)(typeof(MainWindow).GetField("_technicianConsentOpen",
                    BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(janela) ?? true);

                Verificar("consentimento: modo técnico só abre um diálogo de cada vez", maximo == 1);
                Verificar("consentimento: modo técnico só pede resposta uma vez", respondidos == 1);
                Verificar("consentimento: modo técnico mantém perfil técnico após aceitar",
                    Equals(perfilFinal, UserProfile.Tecnico) && !abertoFinal
                    && ConsentimentosTecnicos().Count == 0);
            }
            finally { Fechar(janela); }

            // Cenário B: CompleteFirstRun(Tecnico) com duplo disparo reentrante.
            try { File.Delete(ConfigFile(destino)); } catch { }
            var janelaFr = new MainWindow();
            Abrir(janelaFr);
            try
            {
                var obsFr = ObservarEAceitar(janelaFr, () =>
                    ChamarMainWindow(janelaFr, "CompleteFirstRun", UserProfile.Tecnico));
                ChamarMainWindow(janelaFr, "CompleteFirstRun", UserProfile.Tecnico);
                while (!obsFr.IsCompleted) Pausa(20);
                var (maxFr, respFr) = obsFr.GetAwaiter().GetResult();
                Pausa(250);

                var perfilFr = typeof(MainWindow).GetField("_profile",
                    BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(janelaFr);
                Verificar("consentimento: primeira utilização só abre um diálogo técnico",
                    maxFr == 1 && respFr == 1 && Equals(perfilFr, UserProfile.Tecnico));
            }
            finally { Fechar(janelaFr); }
        }
        finally { SemearPerfilBalcao(destino); }
    }

    private static bool CancelarOperacao(MainWindow janela)
    {
        var cancelar = janela.FindName("BusyCancelButton") as Button;
        if (cancelar?.Visibility != Visibility.Visible
            && janela.FindName("HomeScreen") is HomeView home)
            cancelar = home.FindName("CancelOperationButton") as Button;
        var clicou = cancelar?.Visibility == Visibility.Visible && Clicar(cancelar);
        var saiu = Esperar(() => typeof(MainWindow)
            .GetField("_busy", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(janela) is false, 8_000);
        return clicou && saiu;
    }

    /// <summary>
    /// Três falhas na mesma ação: a app avisa o técnico e desliga o botão, e o
    /// log para de crescer. É a rede de quem está na bancada — a do CI não o
    /// protege. O log desta prova vai para um ficheiro à parte: as linhas
    /// «! UI:» são intencionais e a rede do harness reprova qualquer uma.
    /// </summary>
    private static void ProvarFalhaRepetida(string destino)
    {
        Console.WriteLine("== falha repetida na mesma ação ==");
        ThemeManager.Apply(ThemeManager.Claro);
        L10n.Set("pt");

        var logProva = Path.Combine(destino, "diag-falhas.log");
        try { File.Delete(logProva); } catch { }
        var anterior = AppLog.RedirectTo(logProva);

        var janela = new MainWindow();
        Abrir(janela);
        try
        {
            if (janela.FindName("ScanButton") is not Button botao)
            {
                Verificar("falha repetida: o botão existe", false);
                return;
            }
            var falhou = typeof(MainWindow).GetMethod("Falhou",
                BindingFlags.NonPublic | BindingFlags.Instance)!;

            falhou.Invoke(janela, ["ScanButton", new InvalidOperationException("falha 1")]);
            falhou.Invoke(janela, ["ScanButton", new InvalidOperationException("falha 2")]);
            Verificar("falha repetida: duas falhas ainda não desligam o botão", botao.IsEnabled);
            Verificar($"falha repetida: duas falhas escrevem duas linhas ({LinhasUi(logProva)})",
                LinhasUi(logProva) == 2);

            using var vigia = new CancellationTokenSource();
            var rede = VigiaDoMessageBox(vigia.Token);
            var resposta = ResponderMessageBox("ok");
            falhou.Invoke(janela, ["ScanButton", new InvalidOperationException("falha 3")]);
            var corpo = resposta.GetAwaiter().GetResult();
            vigia.Cancel();
            rede.Wait(500);

            Verificar("falha repetida: à terceira aparece o aviso", corpo is not null);
            var texto = SemEspacos(L10n.F("err.repeated", "SCAN"));
            Verificar("falha repetida: o aviso é o do L10n",
                corpo is not null && SemEspacos(corpo).Contains(texto[(texto.Length / 3)..]));
            Verificar("falha repetida: o botão ficou desligado", !botao.IsEnabled);

            var consola = SemEspacos((janela.FindName("Console") as TextBox)?.Text ?? "");
            var avisoLog = SemEspacos(L10n.F("log.err.disabled", "SCAN"));
            Verificar("falha repetida: a consola diz que o botão foi desligado",
                consola.Contains(avisoLog[(avisoLog.Length / 3)..]));

            var log3 = LinhasUi(logProva);
            falhou.Invoke(janela, ["ScanButton", new InvalidOperationException("falha 4")]);
            Pausa(300);
            Verificar($"falha repetida: a 3.ª falha escreve a 3.ª linha ({log3})", log3 == 3);
            Verificar($"falha repetida: a 4.ª não escreve mais nada (dedupe: {LinhasUi(logProva)})",
                LinhasUi(logProva) == log3);
            Verificar("falha repetida: a 4.ª não abre outro aviso", DialogoDaApp() == IntPtr.Zero);
        }
        finally
        {
            Fechar(janela);
            AppLog.RedirectTo(anterior);
        }
    }

    /// <summary>
    /// A mesma falha repetida, mas pelo caminho de produção: a exceção sobe do
    /// dispatcher, o `App` apanha-a no `DispatcherUnhandledException`, atribui-a
    /// à ação em curso e só então o `Falhou` conta, desliga e avisa. Era este
    /// percurso que escondia o checklist morto; o harness chamava o `Falhou`
    /// diretamente e provava o efeito, não quem lá chega.
    ///
    /// A janela é a do próprio `App` (`Application.Current.MainWindow`), porque
    /// é nela que o handler do `App` cai — não nas que o harness abre.
    /// </summary>
    private static void ProvarFalhaPeloHandlerDeProducao(string destino)
    {
        Console.WriteLine("== falha repetida pelo handler do App ==");
        ThemeManager.Apply(ThemeManager.Claro);
        L10n.Set("pt");

        if (Application.Current.MainWindow is not MainWindow janela)
        {
            Verificar("produção: o App arrancou a janela principal", false);
            return;
        }
        Verificar("produção: o App arrancou a janela principal", true);

        var log = Path.Combine(destino, "diag-producao.log");
        try { File.Delete(log); } catch { }
        var anterior = AppLog.RedirectTo(log);
        try
        {
            if (janela.FindName("ScanButton") is not Button botao)
            {
                Verificar("produção: o botão existe", false);
                return;
            }
            var rotulo = botao.Content?.ToString() ?? "SCAN";

            // O gesto: o handler global não recebe o remetente, por isso a
            // janela guarda a ação no preview. Um rato sintético não entrega
            // `OriginalSource` num runner sem desktop — levantar o evento dava
            // três linhas de log e nenhum botão desligado —, por isso chama-se
            // a atribuição (que é a mesma), não o `Falhou`.
            LembrarGesto(janela, botao);
            Verificar("produção: o gesto ficou atribuído ao botão",
                typeof(MainWindow).GetField("_acaoEmCurso",
                    BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(janela) as string
                == "ScanButton");

            using var vigia = new CancellationTokenSource();
            var rede = VigiaDoMessageBox(vigia.Token);
            var resposta = ResponderMessageBox("ok");

            // `BeginInvoke`, não `Invoke`: o `Invoke` devolve a exceção ao
            // chamador e o dispatcher nunca a vê. Três, como um técnico a
            // carregar no botão que não responde.
            for (var i = 1; i <= 3; i++)
            {
                var n = i;
                // Num clique real a exceção nasce dentro do próprio gesto.
                // Background podia ficar segundos atrás de scans/timer numa
                // máquina carregada e a janela de atribuição (5 s) expirava
                // antes da exceção correr — a prova media a fila, não a app.
                janela.Dispatcher.BeginInvoke(DispatcherPriority.Send,
                    new Action(() => throw new InvalidOperationException($"falha de produção {n}")));
            }

            // À terceira, o `Falhou` abre um `MessageBox` que prende esta
            // thread: a resposta vem de trás e a bombagem deixa os envois correr.
            string? corpo = null;
            for (var i = 0; i < 150 && corpo is null; i++)
            {
                Pausa(100);
                if (resposta.IsCompleted) corpo = resposta.Result;
            }
            vigia.Cancel();
            rede.Wait(500);

            Verificar("produção: o handler do App avisou à terceira", corpo is not null);
            var texto = SemEspacos(L10n.F("err.repeated", rotulo));
            Verificar($"produção: o aviso é o do L10n ('{texto[..Math.Min(40, texto.Length)]}…')",
                corpo is not null && SemEspacos(corpo).Contains(texto[(texto.Length / 3)..]));
            Verificar("produção: o botão da janela do App ficou desligado", !botao.IsEnabled);
            Verificar($"produção: as três falhas passaram pelo log ({LinhasUi(log)})",
                LinhasUi(log) == 3);
            Verificar("produção: a via «! UI:» aparece na consola da janela",
                ((TextBox)janela.FindName("Console")!).Text.Contains("! UI:"));
        }
        finally { AppLog.RedirectTo(anterior); }
    }

    /// <summary>Linhas de exceção engolida no log de uma prova.</summary>
    private static int LinhasUi(string log) =>
        File.Exists(log) ? LogFile.DecodeText(File.ReadAllText(log)).Split('\n').Count(l => l.Contains("! UI:")) : 0;

    /// <summary>Chama um método privado do `MainWindow` (o caminho que o detetor usa).</summary>
    private static void ChamarMainWindow(MainWindow janela, string metodo, object? arg) =>
        typeof(MainWindow).GetMethod(metodo, BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(janela, [arg]);

    /// <summary>Limpa só a memória geométrica, mantendo perfil/idioma do config do harness.</summary>
    private static void LimparCaixaGuardadaDaJanela()
    {
        var cfg = DiagConfig.Load();
        cfg.WindowWidth = null;
        cfg.WindowHeight = null;
        cfg.WindowLeft = null;
        cfg.WindowTop = null;
        cfg.WindowMaximized = false;
        cfg.Save();
    }

    /// <summary>
    /// A janela cabe na área útil a 100, 125 e 150% — sem mudar a escala do
    /// sistema. A área, já em DIP, é injectada **antes** de a janela abrir: quem
    /// tem de a aplicar é o arranque, não esta prova. A versão anterior chamava
    /// `AjustarAoEcra` à mão e ficava verde mesmo com o `OnLoaded` sem o fazer.
    /// </summary>
    private static void ProvarDpi()
    {
        Console.WriteLine("== a janela cabe na área útil a 100/125/150% ==");
        ThemeManager.Apply(ThemeManager.Claro);
        L10n.Set("pt");
        LimparCaixaGuardadaDaJanela();
        try
        {
            foreach (var escala in new double[] { 1.0, 1.25, 1.5 })
            {
                // 1920×1080 físicos: em DIP encolhem com a escala.
                var area = new OficinaDiag.Ui.AreaEcra(0, 0, 1920 / escala, 1080 / escala);
                OficinaDiag.Ui.WindowFit.AreaForcada = area;
                var pct = (int)Math.Round(escala * 100);
                var janela = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual };
                janela.Show();
                Respirar();
                try
                {
                    Verificar($"dpi: o arranque a {pct}% encaixa sem chamada manual " +
                        $"({janela.ActualWidth:0}x{janela.ActualHeight:0} em {area.Width:0}x{area.Height:0})",
                        Math.Abs(janela.MaxWidth - area.Width) < 0.5
                        && Math.Abs(janela.MaxHeight - area.Height) < 0.5
                        && janela.ActualWidth <= area.Width + 0.5
                        && janela.ActualHeight <= area.Height + 0.5);
                    Verificar($"dpi: a {pct}% fica dentro do ecrã (L{janela.Left:0} T{janela.Top:0})",
                        janela.Left >= area.Left - 0.5 && janela.Top >= area.Top - 0.5
                        && janela.Left + janela.ActualWidth <= area.Left + area.Width + 0.5
                        && janela.Top + janela.ActualHeight <= area.Top + area.Height + 0.5);
                    var inicial = OficinaDiag.Ui.WindowFit.TamanhoInicial(area);
                    Verificar($"dpi: o primeiro arranque a {pct}% usa ~85% " +
                        $"({janela.ActualWidth:0}x{janela.ActualHeight:0} de {inicial.Width:0}x{inicial.Height:0})",
                        Math.Abs(janela.ActualWidth - inicial.Width) < 1.0
                        && Math.Abs(janela.ActualHeight - inicial.Height) < 1.0);

                }
                finally
                {
                    Fechar(janela);
                    Respirar();
                    LimparCaixaGuardadaDaJanela();
                }
            }

            // Memória da janela: uma caixa válida fecha e volta; maximizado
            // também volta; uma posição num monitor que já não existe cai no
            // arranque inicial de 85%, em vez de abrir fora do ecrã.
            var areaMemoria = new OficinaDiag.Ui.AreaEcra(0, 0, 1280, 800);
            OficinaDiag.Ui.WindowFit.AreaForcada = areaMemoria;
            LimparCaixaGuardadaDaJanela();
            var primeira = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual };
            primeira.Show();
            Respirar();
            primeira.Width = 950;
            primeira.Height = 570;
            primeira.Left = 90;
            primeira.Top = 70;
            Respirar();
            Fechar(primeira);
            Respirar();
            var gravada = DiagConfig.Load();
            Verificar($"dpi: fechar guarda a caixa da janela ({gravada.WindowWidth:0}x{gravada.WindowHeight:0} em L{gravada.WindowLeft:0} T{gravada.WindowTop:0})",
                Math.Abs((gravada.WindowWidth ?? 0) - 950) < 1.0
                && Math.Abs((gravada.WindowHeight ?? 0) - 570) < 1.0
                && Math.Abs((gravada.WindowLeft ?? 0) - 90) < 1.0
                && Math.Abs((gravada.WindowTop ?? 0) - 70) < 1.0
                && !gravada.WindowMaximized);

            var reposta = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual };
            reposta.Show();
            Respirar();
            Verificar($"dpi: a caixa guardada é reposta no arranque seguinte ({reposta.ActualWidth:0}x{reposta.ActualHeight:0} em L{reposta.Left:0} T{reposta.Top:0})",
                Math.Abs(reposta.ActualWidth - 950) < 1.0
                && Math.Abs(reposta.ActualHeight - 570) < 1.0
                && Math.Abs(reposta.Left - 90) < 1.0
                && Math.Abs(reposta.Top - 70) < 1.0);
            reposta.WindowState = WindowState.Maximized;
            Respirar();
            Fechar(reposta);
            Respirar();

            var maximizada = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual };
            maximizada.Show();
            Respirar();
            Verificar("dpi: o estado maximizado é reposto no arranque seguinte",
                maximizada.WindowState == WindowState.Maximized);
            maximizada.WindowState = WindowState.Normal;
            Respirar();
            Verificar($"dpi: sair de maximizado volta à caixa guardada ({maximizada.ActualWidth:0}x{maximizada.ActualHeight:0})",
                Math.Abs(maximizada.ActualWidth - 950) < 2.0
                && Math.Abs(maximizada.ActualHeight - 570) < 2.0);
            Fechar(maximizada);
            Respirar();

            var cfgFora = DiagConfig.Load();
            cfgFora.WindowLeft = 5000;
            cfgFora.WindowTop = 3000;
            cfgFora.WindowMaximized = false;
            cfgFora.Save();
            var semMonitor = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual };
            semMonitor.Show();
            Respirar();
            var medidaInicial = OficinaDiag.Ui.WindowFit.TamanhoInicial(areaMemoria);
            Verificar($"dpi: posição num monitor desligado cai no arranque de 85% ({semMonitor.ActualWidth:0}x{semMonitor.ActualHeight:0})",
                Math.Abs(semMonitor.ActualWidth - medidaInicial.Width) < 1.0
                && Math.Abs(semMonitor.ActualHeight - medidaInicial.Height) < 1.0
                && semMonitor.Left < areaMemoria.Width);
            Fechar(semMonitor);
            Respirar();
            LimparCaixaGuardadaDaJanela();

            // O caso que a correcção existe para apanhar: portátil 1366×768 à
            // escala recomendada de 150% — 910×512 DIP, menos que a janela.
            var pequeno = new OficinaDiag.Ui.AreaEcra(0, 0, 1366 / 1.5, 768 / 1.5);
            OficinaDiag.Ui.WindowFit.AreaForcada = pequeno;
            var portatil = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual };
            portatil.Show();
            Respirar();
            try
            {
                Verificar($"dpi: a 150% num 1366×768 o arranque encolhe " +
                    $"({portatil.ActualWidth:0}x{portatil.ActualHeight:0} em {pequeno.Width:0}x{pequeno.Height:0})",
                    portatil.ActualWidth <= pequeno.Width + 0.5 && portatil.ActualHeight <= pequeno.Height + 0.5);

                // Mudar de monitor é o gesto de arrastar: não pode recentrar.
                portatil.Left = 60;
                portatil.Top = 40;
                Respirar();
                var maior = new OficinaDiag.Ui.AreaEcra(0, 0, 1000, 700);
                OficinaDiag.Ui.WindowFit.AreaForcada = maior;
                AjustarJanela(portatil, recentrar: false);
                Verificar($"dpi: mudar de ecrã não recentra a janela arrastada (L{portatil.Left:0} T{portatil.Top:0})",
                    Math.Abs(portatil.Left - 60) < 0.5 && Math.Abs(portatil.Top - 40) < 0.5);

                portatil.Left = 1500; // fora de um ecrã de 1000 DIP
                Respirar();
                AjustarJanela(portatil, recentrar: false);
                var encostada = maior.Width - portatil.ActualWidth;
                Verificar($"dpi: fora do ecrã encosta para dentro (L{portatil.Left:0}, esperado {encostada:0})",
                    Math.Abs(portatil.Left - encostada) < 1.0);

                // A assinatura do evento: o WPF não a deixa enumerar nem levantar
                // à mão, por isso a linha do `OnLoaded` guarda o delegado que
                // assinou. Sem esta prova, apagar essa linha ficava verde.
                Verificar("dpi: o DpiChanged está ligado ao reencaixe", LerBooleano(portatil, "DpiLigado"));

                // E o handler tem de fazer o trabalho — é o mesmo corpo que o
                // evento chama; aqui é invocado directamente.
                portatil.Left = 60;
                Respirar();
                InvocarMudancaDeEscala(portatil);
                Verificar($"dpi: o handler da mudança de escala reencaixa (L{portatil.Left:0})",
                    Math.Abs(portatil.Left - 60) < 0.5);
            }
            finally { Fechar(portatil); }
        }
        finally
        {
            OficinaDiag.Ui.WindowFit.AreaForcada = null;
            LimparCaixaGuardadaDaJanela();
        }
    }

    /// <summary>Lê uma propriedade `internal` da janela (as provas não têm IVT).</summary>
    private static bool LerBooleano(object alvo, string propriedade) =>
        alvo.GetType()
            .GetProperty(propriedade, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?.GetValue(alvo) is true;

    /// <summary>
    /// Chama o handler do `DpiChanged` como o WPF faria. O evento não se
    /// levanta à mão; o que se prova aqui é o corpo que ele chama.
    /// </summary>
    private static void InvocarMudancaDeEscala(MainWindow janela)
    {
        typeof(MainWindow).GetMethod("AoMudarEscala", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(janela, [null, null]);
        janela.UpdateLayout();
        Respirar();
    }

    private static void AjustarJanela(MainWindow janela, bool recentrar)
    {
        typeof(MainWindow).GetMethod("AjustarAoEcra", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(janela, [recentrar]);
        janela.UpdateLayout();
        Respirar();
    }

    /// <summary>O `_current` do `MainWindow`: quem manda na bancada agora.</summary>
    private static DetectedDevice? Ativo(MainWindow janela) =>
        typeof(MainWindow).GetField("_current", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(janela) as DetectedDevice;

    /// <summary>
    /// O lado que escreve: APLICAR, GUARDAR, OK, GERAR e ENVIAR a sério, com
    /// dados válidos, dentro do modal. Antes disto nenhum commit de diálogo
    /// alguma vez tinha corrido — a rede só via cliques que não gravam nada.
    /// </summary>
    private static void ProvarCommits()
    {
        Console.WriteLine("== commits dos diálogos (dentro do modal) ==");
        ThemeManager.Apply(ThemeManager.Claro);
        L10n.Set("pt");

        // 1. Checklist: marcar e APLICAR grava no relatório.
        var relatorio = RelatorioAtual();
        var checklist = new ChecklistDialog(relatorio);
        var aplicou = AbrirModal(checklist, janela =>
        {
            var itens = janela.FindName("ItemsPanel") as DependencyObject;
            var marcas = itens is null ? Array.Empty<Button>() : Descendentes<Button>(itens).ToArray();
            if (marcas.Length < 6) return;
            Clicar(marcas[0]); // moldura: ok
            Clicar(marcas[5]); // vidro traseiro: n/t
            if (janela.FindName("ApplyBtn") is Button aplicar) Clicar(aplicar);
        }, "commit: checklist APLICAR");
        Verificar("commit: checklist APLICAR devolveu OK", aplicou == true);
        Verificar("commit: o relatório ficou com `pass` na moldura",
            relatorio.Results.TryGetValue("checklist.frame", out var pass) && pass.Status == "pass");
        Verificar("commit: o relatório ficou com `skipped` no vidro traseiro",
            relatorio.Results.TryGetValue("checklist.backglass", out var pulou) && pulou.Status == "skipped");
        Verificar("commit: só os itens marcados foram gravados",
            !relatorio.Results.ContainsKey("checklist.buttons"));

        // 2. Opções GUARDAR: o preview passa a estado gravado.
        var config = DiagConfig.Load();
        var opcoes = new SettingsDialog(config);
        var guardou = AbrirModal(opcoes, janela =>
        {
            if (janela.FindName("LangBox") is ComboBox idiomas)
                idiomas.SelectedItem = idiomas.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(i => i.Tag?.ToString() == "en");
            if (janela.FindName("SaveBtn") is Button salvar) Clicar(salvar);
        }, "commit: opções GUARDAR");
        Verificar("commit: opções GUARDAR devolveu OK", guardou == true);
        Verificar("commit: o config ficou com o idioma do preview", config.Language == "en");
        Verificar("commit: o config ficou com o tema actual", config.Theme == ThemeManager.Current);
        Verificar("commit: a retenção foi lida do combo (90 por omissão)",
            config.HistoryRetentionDays == 90);
        L10n.Set("pt");
        ThemeManager.Apply(ThemeManager.Claro);

        // 3. Fechar sem guardar: o preview volta atrás e o config não muda.
        var config2 = DiagConfig.Load();
        var idiomaAntes = config2.Language;
        var opcoes2 = new SettingsDialog(config2);
        var fechou = AbrirModal(opcoes2, janela =>
        {
            if (janela.FindName("LangBox") is ComboBox idiomas)
                idiomas.SelectedItem = idiomas.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(i => i.Tag?.ToString() == "en");
            janela.Close(); // Esc/X: fecha sem guardar
        }, "commit: opções fechar sem guardar");
        Verificar("commit: fechar sem guardar não devolve OK", fechou != true);
        Verificar("commit: fechar sem guardar repõe o idioma de antes", L10n.Current == "pt");
        Verificar("commit: fechar sem guardar não escreve no config", config2.Language == idiomaAntes);

        // 4. Token OK: o código escrito é o que o diálogo devolve.
        var token = new TokenDialog();
        var leuToken = AbrirModal(token, janela =>
        {
            if (janela.FindName("TokenBox") is PasswordBox caixa) caixa.Password = "ABCD-1234";
            if (janela.FindName("OkBtn") is Button ok) Clicar(ok);
        }, "commit: token OK");
        Verificar("commit: token OK devolveu OK", leuToken == true);
        Verificar("commit: o token devolvido é o que foi escrito", token.Token == "ABCD-1234");
        // d1e6161: «guardar neste PC» vem marcado por omissão — um token
        // só-em-memória morria ao fechar e o código de uso único não o repunha.
        Verificar("commit: «lembrar» vem ligado por omissão", token.Remember);

        // 5. Seguro GERAR: com os três campos obrigatórios, produz formulário.
        var seguro = new InsuranceDialog(DiagConfig.Load());
        var gerou = AbrirModal(seguro, janela =>
        {
            (janela.FindName("InsuredNameBox") as TextBox)!.Text = "Ana Silva";
            (janela.FindName("DamageBox") as TextBox)!.Text = "Ecrã partido no canto inferior";
            (janela.FindName("ShopNameBox") as TextBox)!.Text = "Oficina Teste";
            if (janela.FindName("GenerateBtn") is Button gerar) Clicar(gerar);
        }, "commit: seguro GERAR");
        Verificar("commit: seguro GERAR devolveu OK", gerou == true);
        Verificar("commit: o formulário saiu com os dados escritos",
            seguro.Form is { InsuredName: "Ana Silva" } form
            && form.DamageDescription.Length > 5 && form.ShopName == "Oficina Teste");

        // 6. Envio ENVIAR: valida e devolve os dados do cliente.
        var envio = new SendDialog();
        var enviou = AbrirModal(envio, janela =>
        {
            var enviar = janela.FindName("SendBtn") as Button;
            (janela.FindName("ShopCodeBox") as TextBox)!.Text = "ABC123";
            (janela.FindName("NameBox") as TextBox)!.Text = "Ana Silva";
            (janela.FindName("PhoneBox") as TextBox)!.Text = "912345678";
            Verificar("estado envio: aparelho igual sem consentimento desliga ENVIAR",
                enviar is { IsEnabled: false });
            if (enviar is not null) Clicar(enviar);
            Verificar("estado envio: sem consentimento o handler não fecha", janela.IsVisible);
            if (janela.FindName("PrivacyConsentBox") is not CheckBox consentimento)
                throw new InvalidOperationException("PrivacyConsentBox em falta");
            Clicar(consentimento);
            Verificar("estado envio: aparelho igual com consentimento liga ENVIAR",
                enviar is { IsEnabled: true });
            var caixaLoja = (janela.FindName("ShopCodeBox") as TextBox)!;
            caixaLoja.Text = "XYZ789";
            Verificar("estado envio: trocar a loja invalida o consentimento",
                consentimento.IsChecked != true && enviar is { IsEnabled: false });
            Clicar(consentimento);
            Verificar("estado envio: consentimento renovado para a nova loja liga ENVIAR",
                enviar is { IsEnabled: true });
            if (enviar is not null) Clicar(enviar);
        }, "commit: envio ENVIAR");
        Verificar("commit: envio ENVIAR devolveu OK", enviou == true);
        Verificar("commit: o código e o contacto leram-se",
            envio.ShopCode == "XYZ789" && envio.CustomerName == "Ana Silva");

        var envioOutro = new SendDialog(null, "Samsung Galaxy S21, R5CT1234567", mismatch: true);
        var enviouOutro = AbrirModal(envioOutro, janela =>
        {
            var enviar = janela.FindName("SendBtn") as Button;
            if (janela.FindName("MismatchConfirm") is not CheckBox confirmacao)
                throw new InvalidOperationException("MismatchConfirm em falta");
            if (janela.FindName("PrivacyConsentBox") is not CheckBox consentimento)
                throw new InvalidOperationException("PrivacyConsentBox em falta");
            (janela.FindName("ShopCodeBox") as TextBox)!.Text = "ABC123";
            (janela.FindName("NameBox") as TextBox)!.Text = "Ana Silva";
            (janela.FindName("PhoneBox") as TextBox)!.Text = "912345678";
            Verificar("estado envio: aparelho diferente nasce com ENVIAR desligado",
                enviar is { IsEnabled: false });
            Clicar(confirmacao);
            Verificar("estado envio: aparelho diferente sem consentimento desliga ENVIAR",
                enviar is { IsEnabled: false });
            if (enviar is not null) Clicar(enviar);
            Verificar("estado envio: diferente sem consentimento o handler não fecha", janela.IsVisible);
            Clicar(confirmacao);
            Clicar(consentimento);
            Verificar("estado envio: consentimento sem confirmação do aparelho desliga ENVIAR",
                enviar is { IsEnabled: false });
            if (enviar is not null) Clicar(enviar);
            Verificar("estado envio: sem confirmação do aparelho o handler não fecha", janela.IsVisible);
            Clicar(confirmacao);
            Verificar("estado envio: consentimento e confirmação ligam ENVIAR",
                enviar is { IsEnabled: true });
            if (enviar is not null) Clicar(enviar);
        }, "commit: envio ENVIAR aparelho diferente");
        Verificar("commit: envio aparelho diferente devolveu OK com as duas confirmações",
            enviouOutro == true);
    }

    private static void CapturarAvisoDeAtualizacao(string destino)
    {
        L10n.Set("pt");
        foreach (var tema in new[] { ThemeManager.Claro, ThemeManager.Escuro })
        {
            ThemeManager.Apply(tema);
            foreach (var (largura, altura) in new[] { (960.0, 640.0), (700.0, 480.0) })
                Capturar(() => new MainWindow(), Path.Combine(destino, $"atualizacao-aviso-{tema}-{largura:0}.png"), largura, altura,
                    ajustar: w => ChamarMainWindow((MainWindow)w, "ShowUpdate",
                        new UpdateChecker.UpdateInfo(new Version(9, 9, 9), "v9.9.9", "", "", "")));
        }
    }

    /// <summary>
    /// O aviso de reinício depois de a atualização ficar encenada. O caminho
    /// real descarrega 100 MB e acaba em `Shutdown()`, que mataria o harness a
    /// meio: os dois passos entram por injecção (`Baixar`, `Terminar`) e o
    /// resto é o handler a sério — o `MessageBox` com o texto do `L10n`,
    /// lido por UIAutomation e respondido por `WM_COMMAND`.
    /// </summary>
    private static void ProvarAvisoDeAtualizacao()
    {
        Console.WriteLine("== aviso de reinício depois da atualização ==");
        ThemeManager.Apply(ThemeManager.Claro);
        L10n.Set("pt");

        var janela = new MainWindow();
        Abrir(janela);
        try
        {
            if (janela.FindName("UpdateButton") is not Button botao)
            {
                Verificar("atualização: o botão existe", false);
                return;
            }

            var tag = "v9.9.9";
            var baseUrl = $"https://github.com/{UpdateChecker.TrustedOwner}/{UpdateChecker.TrustedRepo}" +
                          $"/releases/download/{tag}/";
            ChamarMainWindow(janela, "ShowUpdate", new UpdateChecker.UpdateInfo(new Version(9, 9, 9), tag,
                baseUrl + "oficinaos-diag-win-x64.zip", baseUrl + "SHA256SUMS.txt",
                baseUrl + "SHA256SUMS.sig"));
            var aviso = (FrameworkElement)janela.FindName("UpdateNotice");
            var agora = (Button)janela.FindName("UpdateNowButton");
            string Diz() => ((TextBlock)janela.FindName("UpdateNoticeText")).Text;
            Verificar("atualização: o Início avisa da versão nova",
                aviso.Visibility == Visibility.Visible && Diz() == L10n.T("update.notice.available"));
            Clicar((Button)janela.FindName("UpdateLaterButton"));
            Verificar("atualização: «Mais tarde» esconde o aviso e deixa o botão do menu",
                aviso.Visibility != Visibility.Visible && botao.Visibility == Visibility.Visible);
            var descargas = 0;
            Definir(janela, "Baixar",
                new Func<UpdateChecker.UpdateInfo, Version, Task<(bool ok, string message)>>((_, _) =>
                {
                    descargas++;
                    // Um trabalho que começa durante a descarga.
                    Definir(janela, "_busy", true);
                    return Task.FromResult((descargas > 1, "encenado: os 100 MB ficaram em casa"));
                }));
            var terminou = 0;
            Definir(janela, "Terminar", new Action(() => terminou++));

            Definir(janela, "_busy", true);
            Clicar(botao);
            Verificar("atualização: a meio de um trabalho não descarrega nem fecha",
                descargas == 0 && terminou == 0 && aviso.Visibility == Visibility.Visible
                && Diz() == L10n.T("update.notice.busy"));

            Definir(janela, "_busy", false);
            Clicar(agora);
            Verificar("atualização: uma descarga falhada diz-se e deixa tentar outra vez",
                descargas == 1 && terminou == 0 && agora.IsVisible && Diz() == L10n.T("update.notice.failed"));
            ChamarMainWindow(janela, "ShowUpdate",
                new UpdateChecker.UpdateInfo(new Version(9, 9, 10), "v9.9.10", "", "", ""));
            Verificar("atualização: outra versão não herda a falha da anterior",
                Diz() == L10n.T("update.notice.available"));

            Definir(janela, "_busy", false);
            Clicar(agora);
            Verificar("atualização: um trabalho começado durante a descarga não é cortado",
                descargas == 2 && terminou == 0 && Diz() == L10n.T("update.notice.ready")
                && Equals(agora.Content, L10n.T("update.restart")));
            Definir(janela, "_busy", false);

            using var vigia = new CancellationTokenSource();
            var rede = VigiaDoMessageBox(vigia.Token);
            var resposta = ResponderMessageBox("ok");
            var clicou = Clicar(agora); // fica dentro do MessageBox até alguém responder
            var corpo = resposta.GetAwaiter().GetResult();
            vigia.Cancel();
            rede.Wait(500);

            Verificar("atualização: o handler correu sem exceção", clicou);
            Verificar("atualização: o aviso de reinício é o do L10n",
                TextoDoAviso(corpo, "log.update.ready"));
            Verificar($"atualização: o aviso vem antes do fecho ({terminou} fecho(s))", terminou == 1);
            Verificar($"atualização: reiniciar não descarrega outra vez ({descargas} descargas)", descargas == 2);
            Verificar("atualização: o aviso já não está aberto",
                Esperar(() => DialogoDaApp() == IntPtr.Zero, 2000));
            Verificar("atualização: a consola diz que a atualização está encenada",
                (janela.FindName("Console") as TextBox)?.Text.Contains("encenado") == true);
        }
        finally { Fechar(janela); }
    }

    /// <summary>
    /// O caminho que **instala** a atualização, de ponta a ponta: descarregar o
    /// zip, validar a assinatura do `SHA256SUMS`, conferir o checksum e deixar
    /// o script de staging escrito. Até aqui só se provavam as recusas; nunca
    /// se tinha visto um byte a ser descarregado, um hash a bater certo nem um
    /// script a apontar para a pasta da app.
    ///
    /// Sem rede externa e sem a chave do dono: o transporte vai a um servidor
    /// HTTP em loopback (TCP à mão, sem `HttpListener` e sem ACL), a chave de
    /// assinatura é gerada aqui (EC P-256) e injectada em `ChavePublicaDaRelease`,
    /// e o último passo (`powershell.exe` a substituir a app) é substituído por
    /// um leitor do script. As costuras são as de produção por omissão.
    /// </summary>
    private static void ProvarInstalacaoDaAtualizacao(string destino)
    {
        Console.WriteLine("== instalação da atualização: download, checksum e staging ==");
        ThemeManager.Apply(ThemeManager.Claro);

        const string tag = "v9.9.9";
        var actual = new Version(0, 1, 0);

        // O zip de prova: 2 KB com o exe lá dentro, para o staging ter o que
        // extrair se alguém olhar para ele.
        byte[] zip;
        using (var ms = new MemoryStream())
        {
            using (var arquivo = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            using (var entrada = arquivo.CreateEntry(PackagePaths.AppExeName, CompressionLevel.NoCompression)
                       .Open())
                entrada.Write(new byte[2048]);
            zip = ms.ToArray();
        }

        using var chave = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var servidor = new ServidorDeRelease();
        using var http = new HttpClient();

        string Hash(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
        byte[] Sums(string hash, string versao) =>
            Encoding.UTF8.GetBytes($"version {versao}\n{hash}  oficinaos-diag-win-x64.zip\n");
        string Assinar(byte[] sums) => Convert.ToBase64String(chave.SignData(
            sums, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        var appDir = Path.Combine(Path.GetFullPath(destino), "instalacao", "app");
        Directory.CreateDirectory(appDir);
        servidor.Servir("oficinaos-diag-win-x64.zip", zip);

        var pedidos = new List<string>();
        string Nome(string url) => url.Split('/').Last();
        var sumOriginal = UpdateChecker.ChavePublicaDaRelease;
        var lerSumsOriginal = UpdateChecker.LerSums;
        var lerSigOriginal = UpdateChecker.LerSig;
        var abrirZipOriginal = UpdateChecker.AbrirZip;
        var arrancarOriginal = UpdateChecker.ArrancarAtualizador;
        try
        {
            UpdateChecker.ChavePublicaDaRelease = Convert.ToBase64String(chave.ExportSubjectPublicKeyInfo());
            UpdateChecker.LerSums = url =>
            {
                lock (pedidos) pedidos.Add(url);
                return http.GetByteArrayAsync(servidor.Url(Nome(url)));
            };
            UpdateChecker.LerSig = url =>
            {
                lock (pedidos) pedidos.Add(url);
                return http.GetStringAsync(servidor.Url(Nome(url)));
            };
            UpdateChecker.AbrirZip = url =>
            {
                lock (pedidos) pedidos.Add(url);
                return http.GetStreamAsync(servidor.Url(Nome(url)));
            };
            string? script = null;
            UpdateChecker.ArrancarAtualizador = ps1 =>
            {
                script = File.Exists(ps1) ? File.ReadAllText(ps1) : null;
                return true;
            };

            var baseUrl = $"https://github.com/{UpdateChecker.TrustedOwner}/{UpdateChecker.TrustedRepo}" +
                          $"/releases/download/{tag}/";
            var info = new UpdateChecker.UpdateInfo(new Version(9, 9, 9), tag,
                baseUrl + "oficinaos-diag-win-x64.zip", baseUrl + "SHA256SUMS.txt",
                baseUrl + "SHA256SUMS.sig");

            // O harness corre no dispatcher. Um `GetResult()` aqui em cima
            // bloqueava a thread onde as continuações dos `await` do
            // `DownloadAndStageAsync` iam ser postas — deadlock, e o vigia de
            // 180 s é que o contava. No thread pool não há contexto a capturar.
            (bool ok, string message) Descarregar(Version de) =>
                Task.Run(() => UpdateChecker.DownloadAndStageAsync(info, appDir, de))
                    .GetAwaiter().GetResult();

            // 1. O caminho feliz: SUMS assinado com a chave de teste, checksum
            //    do zip certo. Tem de descarregar, conferir e estagiar.
            var sumsBom = Sums(Hash(zip), "9.9.9");
            servidor.Servir("SHA256SUMS.txt", sumsBom);
            servidor.Servir("SHA256SUMS.sig", Encoding.UTF8.GetBytes(Assinar(sumsBom)));
            var (ok, msg) = Descarregar(actual);
            Verificar($"instalação: o download e o staging correram («{msg}»)",
                ok && msg.Contains("A atualizar", StringComparison.Ordinal));
            Verificar($"instalação: os três pedidos vão às URLs do release ({pedidos.Count})",
                pedidos.Count == 3
                && pedidos.Contains(info.ChecksumUrl) && pedidos.Contains(info.SigUrl)
                && pedidos.Contains(info.ZipUrl));
            Verificar("instalação: o script de staging aponta para a pasta da app",
                script is not null
                && script.Contains(appDir.Replace("'", "''"), StringComparison.Ordinal)
                && script.Contains("oficinaos-update-", StringComparison.Ordinal)
                && script.Contains("update.zip", StringComparison.Ordinal)
                && !script.Contains($"oficinaos-diag-{tag}.zip", StringComparison.Ordinal));
            Verificar($"instalação: a release de prova tem {zip.Length} B (o zip de 2 KB)",
                zip.Length is > 1500 and < 4000);

            // 2. Assinatura inválida: recusa antes de o zip ser pedido.
            var zipAntes = servidor.Pedidos("oficinaos-diag-win-x64.zip");
            servidor.Servir("SHA256SUMS.sig",
                Encoding.UTF8.GetBytes(Convert.ToBase64String(RandomNumberGenerator.GetBytes(64))));
            var (okSig, msgSig) = Descarregar(actual);
            Verificar($"instalação: a assinatura inválida é recusada antes do zip («{msgSig}»)",
                !okSig && msgSig.Contains("Assinatura da release inválida", StringComparison.Ordinal)
                && servidor.Pedidos("oficinaos-diag-win-x64.zip") == zipAntes);

            // 3. Replay: SUMS assinado a sério, mas a declarar a versão que já
            //    temos. A assinatura valida; o que recusa é a versão.
            var sumsReplay = Sums(Hash(zip), "9.9.9");
            servidor.Servir("SHA256SUMS.txt", sumsReplay);
            servidor.Servir("SHA256SUMS.sig", Encoding.UTF8.GetBytes(Assinar(sumsReplay)));
            var (okReplay, msgReplay) = Descarregar(new Version(9, 9, 9));
            Verificar($"instalação: o replay de um SUMS assinado é recusado («{msgReplay}»)",
                !okReplay && msgReplay.Contains("não é mais recente", StringComparison.Ordinal)
                && servidor.Pedidos("oficinaos-diag-win-x64.zip") == zipAntes);

            // 4. Checksum: SUMS assinado com o hash de outros bytes. O download
            //    acontece e é o checksum que trava.
            var sumsMau = Sums(Hash(Encoding.UTF8.GetBytes("outro build")), "9.9.9");
            servidor.Servir("SHA256SUMS.txt", sumsMau);
            servidor.Servir("SHA256SUMS.sig", Encoding.UTF8.GetBytes(Assinar(sumsMau)));
            var (okHash, msgHash) = Descarregar(actual);
            Verificar($"instalação: o checksum do zip não confere («{msgHash}»)",
                !okHash && msgHash.Contains("Checksum do download não confere", StringComparison.Ordinal)
                && servidor.Pedidos("oficinaos-diag-win-x64.zip") == zipAntes + 1);
        }
        finally
        {
            UpdateChecker.ChavePublicaDaRelease = sumOriginal;
            UpdateChecker.LerSums = lerSumsOriginal;
            UpdateChecker.LerSig = lerSigOriginal;
            UpdateChecker.AbrirZip = abrirZipOriginal;
            UpdateChecker.ArrancarAtualizador = arrancarOriginal;
            try { File.Delete(Path.Combine(Path.GetTempPath(), $"oficinaos-diag-{tag}.zip")); }
            catch { }
        }
    }

    /// <summary>
    /// Um servidor HTTP em loopback para a prova da instalação: `TcpListener` e
    /// uma resposta `HTTP/1.1` escrita à mão. `HttpListener` exigia reserva de
    /// URL (ACL) no Windows, e um `TcpListener` em `127.0.0.1:0` não: fica numa
    /// porta livre, só acessível desta máquina, e nunca sai para a rede.
    /// </summary>
    private sealed class ServidorDeRelease : IDisposable
    {
        private readonly TcpListener _ouvido = new(IPAddress.Loopback, 0);
        private readonly Dictionary<string, byte[]> _ficheiros = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _pedidos = new(StringComparer.Ordinal);
        private readonly CancellationTokenSource _fim = new();

        public ServidorDeRelease()
        {
            _ouvido.Start();
            Porta = ((IPEndPoint)_ouvido.LocalEndpoint).Port;
            _ = Task.Run(Atender);
        }

        public int Porta { get; }

        public void Servir(string caminho, byte[] corpo)
        {
            lock (_ficheiros) _ficheiros[caminho] = corpo;
        }

        public int Pedidos(string caminho)
        {
            lock (_pedidos) return _pedidos.TryGetValue(caminho, out var n) ? n : 0;
        }

        public string Url(string caminho) => $"http://127.0.0.1:{Porta}/{caminho}";

        private async Task Atender()
        {
            while (!_fim.IsCancellationRequested)
            {
                TcpClient cliente;
                try { cliente = await _ouvido.AcceptTcpClientAsync(_fim.Token); }
                catch { return; }
                _ = Task.Run(() => Responder(cliente));
            }
        }

        private async Task Responder(TcpClient cliente)
        {
            using (cliente)
            {
                try
                {
                    var fluxo = cliente.GetStream();
                    using var leitor = new StreamReader(fluxo, Encoding.ASCII, false, 1024, leaveOpen: true);
                    var linha = await leitor.ReadLineAsync() ?? "";
                    while (!string.IsNullOrEmpty(await leitor.ReadLineAsync())) { }
                    var partes = linha.Split(' ');
                    var caminho = partes.Length >= 2 ? partes[1].TrimStart('/') : "";
                    byte[]? achado = null;
                    lock (_ficheiros) _ficheiros.TryGetValue(caminho, out achado);
                    var corpo = achado ?? Encoding.UTF8.GetBytes("não encontrado");
                    lock (_pedidos)
                        _pedidos[caminho] = (_pedidos.TryGetValue(caminho, out var n) ? n : 0) + 1;
                    var achou = achado is not null;
                    var cabecalho = $"HTTP/1.1 {(achou ? "200 OK" : "404 Not Found")}\r\n" +
                                    $"Content-Length: {corpo.Length}\r\n" +
                                    "Content-Type: application/octet-stream\r\nConnection: close\r\n\r\n";
                    await fluxo.WriteAsync(Encoding.ASCII.GetBytes(cabecalho));
                    await fluxo.WriteAsync(corpo);
                    await fluxo.FlushAsync();
                }
                catch { } // cliente que desiste não interessa a ninguém
            }
        }

        public void Dispose()
        {
            _fim.Cancel();
            _ouvido.Stop();
            _fim.Dispose();
        }
    }

    /// <summary>
    /// O `Baixar` e o `Terminar` por omissão — o caminho que a prova do aviso
    /// de reinício substitui e que, por isso, ninguém exercitava: trocar a
    /// pasta da app ou emudecer o `Shutdown` deixava todos os `[OK]` verdes.
    ///
    /// Sem rede, sem `Shutdown` e sem matar nada: o delegado por omissão tem
    /// de *ser* o método de produção (nome, não lambda anónimo), a pasta tem de
    /// ser a da app, o argumento tem de chegar ao `DownloadAndStageAsync` (duas
    /// recusas que acontecem antes de qualquer HTTP o provam) e o corpo dos
    /// dois métodos é lido em IL — um `TerminarDeProducao` vazio ou a baixar
    /// para outra pasta falha aqui sem nada correr.
    /// </summary>
    /// <summary>
    /// A aplicação do staging a sério: o script que o updater gera é executado
    /// pelo powershell.exe sobre uma instalação de mentira, uma vez com
    /// sucesso e outra com a cópia a falhar a meio. Sem isto ninguém sabia se
    /// uma falha deixava a app utilizável, nem o que o técnico via no arranque
    /// seguinte.
    /// </summary>
    private static void ProvarAplicacaoDoStaging(string destino)
    {
        Console.WriteLine("== aplicação do staging: rollback e aviso no arranque ==");
        static string LerTexto(string caminho) => File.Exists(caminho) ? File.ReadAllText(caminho) : "(falta)";
        var raiz = Path.Combine(Path.GetFullPath(destino), "staging");
        if (Directory.Exists(raiz)) Directory.Delete(raiz, true);

        // O PID já saiu: o Get-Process do script não encontra nada e a espera
        // salta-se — o mesmo atalho que o processo real já morto tomaria.
        using var saiu = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c exit")
            { CreateNoWindow = true, UseShellExecute = false });
        saiu!.WaitForExit();
        var pid = saiu.Id;

        // Instalação de mentira: exe, DLL, um subdiretório e um ficheiro
        // chamado `zzz`. O zip traz uma pasta `zzz`, e é aí que a cópia
        // rebenta — depois de já ter escrito o exe e a DLL, ou seja, mesmo a
        // meio.
        //
        // O appDir passado ao script vai COM o separador final, como o
        // AppContext.BaseDirectory de produção: é ele que faz o backup
        // `.bak-<guid>` nascer DENTRO da instalação — o layout que envenenou
        // o #62 e que o /XD '*.bak-*' tem de proteger durante a aplicação e
        // o rollback. O config portátil viaja junto: é o único dado do
        // utilizador em appDir (DiagConfig.cs) e o /XF do script é o que o
        // tira do espelho — a prova tem de o ver sobreviver, não só os
        // binários. O `.bak-velho` é o resto de um updater antigo: o script
        // tem de o limpar antes de copiar.
        const string configJson = "{\"Language\":\"pt\",\"ShopName\":\"Loja da Prova\"}";
        string Montar(string nome)
        {
            var app = Path.Combine(raiz, nome, "app");
            Directory.CreateDirectory(Path.Combine(app, "Data"));
            Directory.CreateDirectory(Path.Combine(app, ".bak-velho"));
            File.WriteAllText(Path.Combine(app, ".bak-velho", "lixo.txt"), "lixo");
            File.WriteAllText(Path.Combine(app, PackagePaths.AppExeName), "exe-v2");
            File.WriteAllText(Path.Combine(app, "OficinaDiag.Core.dll"), "core-v2");
            File.WriteAllText(Path.Combine(app, "zzz"), "era-um-ficheiro");
            File.WriteAllText(Path.Combine(app, "Data", "models.json"), "[]");
            File.WriteAllText(Path.Combine(app, "oficinaos-diag.config.json"), configJson);
            return app;
        }

        byte[] Zip(Action<ZipArchive> encher)
        {
            using var ms = new MemoryStream();
            using (var arquivo = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true)) encher(arquivo);
            return ms.ToArray();
        }

        static void Escrever(ZipArchive a, string nome, string texto)
        {
            using var w = new StreamWriter(a.CreateEntry(nome).Open());
            w.Write(texto);
        }

        (int Codigo, string Registo, string? Espera) Correr(string app, byte[] zip, string tag, bool processoVivo = false)
        {
            var dir = Path.Combine(Path.GetDirectoryName(app)!, "execucao-" + tag);
            Directory.CreateDirectory(dir);
            var caminhoZip = Path.Combine(dir, "update.zip");
            File.WriteAllBytes(caminhoZip, zip);
            var log = Path.Combine(dir, "update.log");
            var ps1 = Path.Combine(dir, "update.ps1");

            // PID morto por omissão: o Get-Process do script não encontra
            // nada e a espera salta-se — o atalho do processo real já morto.
            var pidDoProcesso = pid;
            string? relancamento = null;
            string? sinal = null;
            System.Diagnostics.Process? appViva = null;
            var relancarProva = "Write-Output 'relancar desligado na prova'";
            if (processoVivo)
            {
                // O script só espera por um processo com o nome do exe da
                // app — um powershell renomeado faz de conta. A espera
                // mede-se por ordem, não por relógio: o sleeper fica VIVO à
                // espera de um ficheiro-sinal que só a prova escreve (um
                // WaitForExit(0) relançaria com ele vivo e a janela
                // negativa apanhar o marcador), e o sleeper.ps1 tem teto de
                // 2 min para não ficar órfão se a prova morrer a meio.
                var sleeperExe = Path.Combine(dir, PackagePaths.AppExeName);
                File.Copy(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"), sleeperExe);
                sinal = Path.Combine(dir, "processo-pode-sair.txt");
                relancamento = Path.Combine(dir, "relancamento.txt");
                var sleeperPs1 = Path.Combine(dir, "sleeper.ps1");
                // WriteUpdateScript e não WriteAllText: o PS 5.1 lê um .ps1
                // sem BOM como ANSI e um caminho com acentos (João) ficava
                // truncado — o sleeper nunca via o sinal e a prova reprovava
                // uma espera correta.
                UpdateChecker.WriteUpdateScript(sleeperPs1,
                    "$porta = '" + UpdateChecker.PsLiteral(sinal) + "'" + Environment.NewLine
                    + "for ($i = 0; $i -lt 480; $i++) {" + Environment.NewLine
                    + "  if (Test-Path $porta) { break }" + Environment.NewLine
                    + "  Start-Sleep -Milliseconds 250" + Environment.NewLine
                    + "}" + Environment.NewLine);
                appViva = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(sleeperExe,
                    $"-NoProfile -ExecutionPolicy Bypass -File \"{sleeperPs1}\"")
                { CreateNoWindow = true, UseShellExecute = false })!;
                pidDoProcesso = appViva.Id;
                relancarProva = $"'relancou' | Out-File '{UpdateChecker.PsLiteral(relancamento)}' -Encoding ascii";
            }

            // Só o relançar fica desligado: um Start-Process sobre um ficheiro
            // de texto chamado .exe não é a app, e a prova não quer processos.
            // O appDir vai COM o separador final — é o que o
            // AppContext.BaseDirectory de produção entrega sempre, e é o que
            // faz o `$bak` do script nascer dentro da instalação (o layout
            // real do #62). Sem ele a prova corria com o backup fora e o
            // /XD '*.bak-*' nunca era exercitado a sério.
            // Instrução, não comentário: um `#` comia a chave de fecho do
            // `if (Test-Path $exe) { ... }` e o script não fazia parse.
            UpdateChecker.WriteUpdateScript(ps1, UpdateChecker.BuildUpdateScript(tag, app + Path.DirectorySeparatorChar, caminhoZip, log, pidDoProcesso,
                    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(zip)).ToLowerInvariant())
                .Replace("Start-Process $exe", relancarProva));
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -File \"{ps1}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            string? espera = null;
            if (processoVivo)
            {
                // Não se lê a saída ainda: ela só acaba quando o processo
                // sai, e é a saída dele que a prova vem a seguir — ler aqui
                // era bloquear antes de medir a espera.
                try
                {
                    espera = ProvaDaEspera(p!, relancamento!, sinal!, log);
                }
                finally
                {
                    // O sleeper já não é preciso em nenhum desfecho — o
                    // sinal liberta-o à vez (o teto do sleeper.ps1 cobre o
                    // caso de esta linha nem correr).
                    try { File.WriteAllText(sinal!, "fim"); } catch { }
                    if (appViva is not null)
                    {
                        if (!appViva.WaitForExit(15_000))
                        {
                            try { appViva.Kill(); } catch { }
                        }
                        appViva.Dispose();
                    }
                }
            }
            var saida = p!.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            var registo = File.Exists(log) ? File.ReadAllText(log) : "";
            return (p.ExitCode, saida + registo, espera);
        }

        var appOk = Montar("sucesso");
        var ok = Correr(appOk, Zip(a =>
        {
            Escrever(a, PackagePaths.AppExeName, "exe-v3");
            Escrever(a, "OficinaDiag.Core.dll", "core-v3");
            // Subdiretório no zip sem colidir com o ficheiro `zzz` do disco.
            Escrever(a, "sub/novo.dll", "novo-v3");
        }), "v9.9.8");
        // As medidas no log: sem elas uma falha desta prova obriga a outra
        // corrida inteira só para saber qual das condições caiu. O backup
        // `.bak-<guid>` nasce dentro do appDir (appDir termina em '\', como
        // em produção) — conta-se lá dentro, não ao lado.
        Console.WriteLine($"  staging sucesso: exit={ok.Codigo} exe='{LerTexto(Path.Combine(appOk, PackagePaths.AppExeName))}' "
            + $"dll='{LerTexto(Path.Combine(appOk, "OficinaDiag.Core.dll"))}' sub={Directory.Exists(Path.Combine(appOk, "sub"))} "
            + $"bak={Directory.GetDirectories(appOk, ".bak-*").Length} "
            + $"config='{LerTexto(Path.Combine(appOk, "oficinaos-diag.config.json"))}' "
            + $"log='{ok.Registo.Replace(Environment.NewLine, " | ").Trim()}'");
        Verificar("staging: sucesso troca a árvore e limpa o staging",
            ok.Codigo == 0
            && File.ReadAllText(Path.Combine(appOk, PackagePaths.AppExeName)) == "exe-v3"
            && File.ReadAllText(Path.Combine(appOk, "OficinaDiag.Core.dll")) == "core-v3"
            && File.Exists(Path.Combine(appOk, "sub", "novo.dll"))
            && !File.Exists(Path.Combine(appOk, UpdateChecker.UpdateFailureMarkerName))
            && Directory.GetDirectories(appOk, ".bak-*").Length == 0);

        // O config portátil é o único dado do utilizador em appDir: o /XF
        // do script tira-o do /MIR — sem ele as preferências e o
        // emparelhamento Pro iam-se na atualização e o backup era apagado.
        Verificar("staging: o config portátil sobrevive ao espelho",
            File.Exists(Path.Combine(appOk, "oficinaos-diag.config.json"))
            && File.ReadAllText(Path.Combine(appOk, "oficinaos-diag.config.json")) == configJson);

        // A falha a meio, pela causa real: um ficheiro em uso (adb/antivírus).
        // O exe e a DLL já foram copiados (v9) quando a cópia do `zzz.dat`
        // rebenta — é exatamente a instalação híbrida que se quer evitar.
        var appFalha = Montar("falha");
        File.WriteAllText(Path.Combine(appFalha, "zzz.dat"), "dados-v2");
        var zipFalha = Zip(a =>
        {
            Escrever(a, PackagePaths.AppExeName, "exe-v9");
            Escrever(a, "OficinaDiag.Core.dll", "core-v9");
            Escrever(a, "zzz.dat", "dados-v9");
        });
        int codigoFalha;
        string registoFalha;
        // A tranca vive só enquanto o script corre: ler o ficheiro trancado
        // para medir rebentava (foi o que aconteceu no run 43920417682).
        // FileShare.Read e não None: o backup do robocopy tem de conseguir
        // LER o ficheiro — com None a falha acontecia no backup, antes da
        // aplicação, e o rollback nunca era exercitado. Com Read a escrita
        // é que é recusada: backup passa, apply falha, rollback repõe.
        using (new FileStream(Path.Combine(appFalha, "zzz.dat"), FileMode.Open, FileAccess.Read, FileShare.Read))
            (codigoFalha, registoFalha, _) = Correr(appFalha, zipFalha, "v9.9.9");

        var marcador = Path.Combine(appFalha, UpdateChecker.UpdateFailureMarkerName);
        Console.WriteLine($"  staging falha: exit={codigoFalha} exe='{LerTexto(Path.Combine(appFalha, PackagePaths.AppExeName))}' "
            + $"dll='{LerTexto(Path.Combine(appFalha, "OficinaDiag.Core.dll"))}' zzz='{LerTexto(Path.Combine(appFalha, "zzz.dat"))}' "
            + $"config='{LerTexto(Path.Combine(appFalha, "oficinaos-diag.config.json"))}' "
            + $"marcador={File.Exists(marcador)}");
        // Com o robocopy os outros ficheiros são copiados na mesma (o exe e a
        // DLL passam a v9) e o trancado falha — é o rollback /MIR do backup
        // que os repõe. Mede-se o que importa: não sobra instalação híbrida.
        // LerTexto e não ReadAllText: num desastre (backup vazio, appDir
        // esvaziado) o exe pode nem existir — a exceção matava a prova antes
        // de escrever o [FALHA] e o mutante do backup parecia sobreviver.
        Verificar("staging: falha a meio deixa o build anterior",
            codigoFalha == 1
            && LerTexto(Path.Combine(appFalha, PackagePaths.AppExeName)) == "exe-v2"
            && LerTexto(Path.Combine(appFalha, "OficinaDiag.Core.dll")) == "core-v2"
            && LerTexto(Path.Combine(appFalha, "zzz.dat")) == "dados-v2"
            && File.Exists(Path.Combine(appFalha, "Data", "models.json"))
            && registoFalha.Contains("a restaurar o build anterior"));

        // O rollback também é um /MIR: o config é "extra" face ao backup
        // (que o /XF excluiu) e sem a exclusão na reposição era purgado —
        // a app voltava à versão antiga mas sem preferências nem emparelhamento.
        Verificar("staging: a falha preserva o config portátil",
            File.Exists(Path.Combine(appFalha, "oficinaos-diag.config.json"))
            && File.ReadAllText(Path.Combine(appFalha, "oficinaos-diag.config.json")) == configJson
            && Directory.GetDirectories(appFalha, ".bak-*").Length == 0);

        var aviso = UpdateChecker.ConsumeUpdateFailure(appFalha);
        Verificar("staging: a falha fica no marcador que o arranque mostra",
            aviso is not null
            && aviso.Contains("v9.9.9")
            && aviso.Contains("falhou")
            && !File.Exists(marcador));

        // A espera a sério (revisão #62): as corridas acima passam um PID já
        // morto — o Get-Process salta a espera e o WaitForExit nunca era
        // exercitado. Aqui o PID é de um processo VIVO com o nome do exe da
        // app (um powershell renomeado à espera de um sinal): o updater só
        // pode relançar depois de ele morrer, e ProvaDaEspera mede a ordem
        // em duas fases — sem marcador enquanto o processo vive, marcador
        // depois de o sinal o largar.
        var appVivo = Montar("vivo");
        var vivo = Correr(appVivo, Zip(a =>
        {
            Escrever(a, PackagePaths.AppExeName, "exe-v4");
            Escrever(a, "OficinaDiag.Core.dll", "core-v4");
            Escrever(a, "sub/novo.dll", "novo-v4");
        }), "v9.9.7", processoVivo: true);
        Console.WriteLine($"  staging vivo: exit={vivo.Codigo} exe='{LerTexto(Path.Combine(appVivo, PackagePaths.AppExeName))}' "
            + $"espera='{vivo.Espera}' log='{vivo.Registo.Replace(Environment.NewLine, " | ").Trim()}'");
        Verificar("staging: a atualização espera pelo processo vivo antes de relançar",
            vivo.Codigo == 0
            && vivo.Espera == "esperou"
            && File.ReadAllText(Path.Combine(appVivo, PackagePaths.AppExeName)) == "exe-v4");

    }

    /// <summary>
    /// A espera do updater medida por ordem, não por relógio. O processo da
    /// app está VIVO (o sleeper) durante toda a prova: primeiro exige-se que
    /// o relançamento <b>não</b> exista enquanto ele vive — a janela é bem
    /// maior do que uma corrida sem espera precisa (extrair + três robocopy
    /// de uma árvore de mentira), por isso um <c>WaitForExit(0)</c> cai
    /// aqui; depois escreve-se o sinal que larga o sleeper e exige-se o
    /// relançamento — sem ele o script podia ter morrido ou ficado preso
    /// por outro motivo e a prova não distinguia os dois.
    /// </summary>
    /// <returns>"esperou", "nao-esperou" ou null se o relançamento nunca apareceu.</returns>
    private static string? ProvaDaEspera(
        System.Diagnostics.Process proc, string relancamento, string sinal, string log)
    {
        // Arranque: a primeira linha do log é escrita antes da espera —
        // quando existe, o updater está no Get-Process/WaitForExit (ou já
        // passou, se não esperar). Sem ela o script nem arrancou.
        var fimArranque = Environment.TickCount64 + 15_000;
        while (Environment.TickCount64 < fimArranque && !proc.HasExited)
        {
            if (File.Exists(log) && new FileInfo(log).Length > 0) break;
            Thread.Sleep(50);
        }

        // Janela negativa: com o sleeper vivo o marcador não pode existir.
        // Se o processo do updater sair primeiro, não há mais nada a medir
        // — o marcador decide na mesma (todas as saídas do script passam
        // pelo relançar substituído).
        var fimBloqueio = Environment.TickCount64 + 20_000;
        while (Environment.TickCount64 < fimBloqueio)
        {
            if (File.Exists(relancamento)) return "nao-esperou";
            if (proc.HasExited) return File.Exists(relancamento) ? "nao-esperou" : null;
            Thread.Sleep(100);
        }

        // O updater continua bloqueado no handle — a espera é a sério.
        // Larga-se o sleeper e exige-se o relançamento a seguir.
        File.WriteAllText(sinal, "fim");
        var fimRelanco = Environment.TickCount64 + 30_000;
        while (Environment.TickCount64 < fimRelanco)
        {
            if (File.Exists(relancamento)) return "esperou";
            if (proc.HasExited) return File.Exists(relancamento) ? "esperou" : null;
            Thread.Sleep(100);
        }
        return null;
    }

    private static void ProvarDefeitoDaAtualizacao(string destino)
    {
        Console.WriteLine("== atualização: os defeitos por omissão do MainWindow ==");
        var janela = new MainWindow();

        // 1. O campo por omissão aponta para o método de produção. Com um
        //    lambda, o nome seria gerado pelo compilador e isto falhava.
        var baixar = Campo("Baixar", janela) as Delegate;
        Verificar($"produção: o Baixar por omissão é o BaixarDeProducao (é «{baixar?.Method.Name}»)",
            baixar?.Method.Name == "BaixarDeProducao");
        var terminar = Campo("Terminar", janela) as Delegate;
        Verificar($"produção: o Terminar por omissão é o TerminarDeProducao (é «{terminar?.Method.Name}»)",
            terminar?.Method.Name == "TerminarDeProducao");

        // 2. A pasta é a da app — é ela que `BaixarDeProducao` passa adiante.
        var pasta = typeof(MainWindow)
            .GetProperty("PastaDeInstalacao", BindingFlags.NonPublic | BindingFlags.Static)!
            .GetValue(null) as string;
        Verificar($"produção: a atualização escreve na pasta da app ({pasta})",
            pasta == AppContext.BaseDirectory);

        // 3. O corpo dos dois métodos, em IL: `BaixarDeProducao` tem de usar a
        //    `PastaDeInstalacao` e passar por `BaixarPara`; `TerminarDeProducao`
        //    tem de acabar em `Application.Shutdown`.
        var chamadasDoBaixar = Chamadas("BaixarDeProducao");
        Verificar($"produção: o BaixarDeProducao usa a pasta da app e o BaixarPara (chama: {Juntar(chamadasDoBaixar)})",
            chamadasDoBaixar is not null
            && chamadasDoBaixar.Contains("MainWindow.get_PastaDeInstalacao/0")
            && chamadasDoBaixar.Contains("MainWindow.BaixarPara/3"));
        var chamadasDoTerminar = Chamadas("TerminarDeProducao");
        Verificar($"produção: o TerminarDeProducao chama o Application.Shutdown (chama: {Juntar(chamadasDoTerminar)})",
            chamadasDoTerminar is not null
            && chamadasDoTerminar.Contains("Application.get_Current/0")
            && chamadasDoTerminar.Contains("Application.Shutdown/0"));

        // 4. O argumento chega mesmo ao `DownloadAndStageAsync`: com uma pasta
        //    que não existe, a recusa é a dele (e vem antes da rede).
        const string tag = "v9.9.9";
        var baseUrl = $"https://github.com/{UpdateChecker.TrustedOwner}/{UpdateChecker.TrustedRepo}" +
                      $"/releases/download/{tag}/";
        var confiavel = new UpdateChecker.UpdateInfo(new Version(9, 9, 9), tag,
            baseUrl + "oficinaos-diag-win-x64.zip", baseUrl + "SHA256SUMS.txt",
            baseUrl + "SHA256SUMS.sig");
        var semPasta = Path.Combine(Path.GetFullPath(destino), "pasta-que-nao-existe", "app");
        Verificar($"produção: «{semPasta}» não existe (senão este passo não prova nada)",
            !Directory.Exists(semPasta));
        var (okPasta, msgPasta) = BaixarParaProva(semPasta, confiavel, new Version(0, 1, 0));
        Verificar($"produção: a pasta vai como argumento e é recusada («{msgPasta}»)",
            !okPasta && msgPasta.Contains("sem permissão de escrita", StringComparison.Ordinal));

        // 5. E o delegado por omissão chega ao `DownloadAndStageAsync`: a
        //    recusa por origem é texto de lá, antes de qualquer HTTP.
        var estranho = confiavel with
        {
            ZipUrl = "https://exemplo.invalid/releases/download/v9.9.9/oficinaos-diag-win-x64.zip",
            ChecksumUrl = "https://exemplo.invalid/releases/download/v9.9.9/SHA256SUMS.txt",
            SigUrl = "https://exemplo.invalid/releases/download/v9.9.9/SHA256SUMS.sig",
        };
        var (okOrigem, msgOrigem) = ((Task<(bool ok, string message)>)
                baixar!.DynamicInvoke(estranho, new Version(0, 1, 0))!)
            .GetAwaiter().GetResult();
        Verificar($"produção: o Baixar por omissão chega ao DownloadAndStageAsync («{msgOrigem}»)",
            !okOrigem && msgOrigem.Contains("Origem da atualização não reconhecida", StringComparison.Ordinal));
    }

    /// <summary>
    /// O `Terminar` de produção, a correr a sério e como último passo: pede o
    /// `Shutdown` e é ele que fecha a app do harness, tal como faria na
    /// bancada. O que o torna seguro é não haver nada depois — e um vigia de
    /// 10 s: se o `Terminar` não fechar nada (mutante), o vigia fecha a app,
    /// marca `_fimForcado` e o `Main` reprova, em vez de o job ficar pendurado
    /// até ao limite do GitHub.
    /// </summary>
    private static void ProvarTerminarDeProducao()
    {
        Console.WriteLine("== Terminar de produção: é ele que fecha o harness ==");
        var janela = Application.Current?.MainWindow as MainWindow;
        var terminar = (janela is null ? null : Campo("Terminar", janela)) as Delegate;
        Verificar($"produção: o Terminar por omissão é o TerminarDeProducao (é «{terminar?.Method.Name}»)",
            terminar?.Method.Name == "TerminarDeProducao");
        if (terminar is null) return;

        var vigia = new DispatcherTimer(DispatcherPriority.Send)
        {
            Interval = TimeSpan.FromSeconds(10),
        };
        vigia.Tick += (_, _) =>
        {
            vigia.Stop();
            _fimForcado = true;
            Application.Current?.Shutdown();
        };

        _terminouPorProducao = true;
        vigia.Start();
        terminar.DynamicInvoke();
    }

    private static object? Campo(string nome, object alvo) =>
        typeof(MainWindow).GetField(nome, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(alvo);

    private static (bool ok, string message) BaixarParaProva(
        string appDir, UpdateChecker.UpdateInfo info, Version current)
    {
        var metodo = typeof(MainWindow).GetMethod("BaixarPara",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        return ((Task<(bool ok, string message)>)metodo.Invoke(null, [appDir, info, current])!)
            .GetAwaiter().GetResult();
    }

    private static string Juntar(List<string>? chamadas) =>
        chamadas is null ? "corpo não reconhecido" : string.Join(", ", chamadas);

    /// <summary>
    /// As chamadas de um método do `MainWindow`, com os nomes resolvidos. Serve
    /// para provar o corpo dos defeitos por omissão sem os correr: um
    /// `TerminarDeProducao` vazio, ou um `BaixarDeProducao` a apontar para outra
    /// pasta, muda as chamadas.
    ///
    /// O leitor é tolerante de propósito: não tem tabela de opcodes. Percorre
    /// os bytes à procura dos `call`/`callvirt` e, quando o token não resolve,
    /// anda **um** byte e tenta outra vez. Um opcode novo do compilador (ou um
    /// prefixo que este leitor não conheça) deixa de rebentar a prova; anda-se
    /// por cima dele e as chamadas verdadeiras continuam a ser encontradas,
    /// porque nunca se salta por cima de um byte sem olhar. Um token que calhe
    /// por acaso num `0x28` de um operando resolve para outro método — só pode
    /// dar um nome a mais na lista, nunca esconder uma chamada que exista.
    /// </summary>
    private static List<string>? Chamadas(string nomeDoMetodo)
    {
        var metodo = typeof(MainWindow).GetMethod(nomeDoMetodo,
            BindingFlags.NonPublic | BindingFlags.Static)!;
        var il = metodo.GetMethodBody()?.GetILAsByteArray();
        if (il is null || il.Length == 0) return null;
        var modulo = metodo.Module;
        var chamadas = new List<string>();
        for (var i = 0; i < il.Length;)
        {
            if ((il[i] == 0x28 || il[i] == 0x6F) && i + 4 < il.Length)
            {
                try
                {
                    var alvo = modulo.ResolveMethod(BitConverter.ToInt32(il, i + 1));
                    // Nome do tipo incluído: `Shutdown` de outra classe também
                    // é `Shutdown`, e a prova quer o `Application`. E um
                    // `ResolveMethod` que devolva um campo não conta.
                    if (alvo is MethodBase m)
                    {
                        // Nome do tipo, nome e número de parâmetros: um
                        // `Shutdown(int)` não é o `Shutdown()` da prova.
                        chamadas.Add($"{m.DeclaringType?.Name}.{m.Name}/{m.GetParameters().Length}");
                        i += 5;
                        continue;
                    }
                }
                catch (Exception)
                {
                    // Token inválido: não é uma chamada, é um operando que
                    // calhou em `0x28`. Anda-se um byte.
                }
            }
            i++;
        }
        return chamadas;
    }

    /// <summary>
    /// Os botões do `MainWindow` que não abrem diálogo nativo nem vão à rede —
    /// SCAN, SCAN+ (BANCADA), COMPARAR e a etiqueta. Eram o resto da barra sem
    /// rede nenhuma: sabia-se que outros clicavam sem rebentar, não que faziam
    /// o que dizem com os dados que têm. A comparação corre com um histórico
    /// emprestado (`MainWindow(ScanHistory)`), senão escrevia no de quem corre
    /// isto e a retenção podava-o.
    /// </summary>
    private static void ProvarBotoes(string destino)
    {
        Console.WriteLine("== botões do MainWindow (sem diálogo nativo nem rede) ==");
        ThemeManager.Apply(ThemeManager.Claro);
        L10n.Set("pt");

        var janela = new MainWindow();
        Abrir(janela);
        try
        {
            var consola = (TextBox)janela.FindName("Console")!;
            var scan = (Button)janela.FindName("ScanButton")!;
            var bancada = (Button)janela.FindName("BenchButton")!;
            var comparar = (Button)janela.FindName("CompareButton")!;

            // 1. SCAN sem aparelho: avisa, devolve o botão ao serviço e a app
            // não fica «ocupada» (o `_busy` prende o ticker do header).
            consola.Clear();
            Verificar("botões: SCAN sem aparelho correu", Clicar(scan));
            Verificar("botões: SCAN sem aparelho diz que não há aparelho",
                consola.Text.Contains(L10n.T("log.nodev")));
            Verificar("botões: SCAN devolve o botão ao serviço", scan.IsEnabled);
            Verificar("botões: SCAN não deixa a app ocupada",
                typeof(MainWindow).GetField("_busy", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .GetValue(janela) is false);

            // 2. BANCADA (SCAN+) sem aparelho: nasce desligado, mas o handler
            // tem de dizer o que fazer e não prender a janela.
            bancada.IsEnabled = true;
            consola.Clear();
            Verificar("botões: BANCADA sem aparelho correu", Clicar(bancada));
            Verificar("botões: BANCADA sem aparelho manda ligar por USB",
                consola.Text.Contains(L10n.T("log.nodev.usb")));

            // 3. COMPARAR sem serial: não há como casar scans de aparelhos.
            Definir(janela, "_report", new DeviceReport { Platform = "android" });
            comparar.IsEnabled = true;
            consola.Clear();
            Verificar("botões: COMPARAR sem serial correu", Clicar(comparar));
            Verificar("botões: COMPARAR sem serial diz porquê",
                consola.Text.Contains(L10n.T("log.cmp.noserial")));
        }
        finally { Fechar(janela); }

        // 4. COMPARAR com serial mas sem scan anterior do mesmo aparelho.
        var vazio = ComHistorico(new ScanHistory(
            Path.Combine(destino, $"historico-vazio-{Environment.ProcessId}.jsonl")));
        Abrir(vazio);
        try
        {
            Definir(vazio, "_report", RelatorioAtual());
            var consola = (TextBox)vazio.FindName("Console")!;
            ((Button)vazio.FindName("CompareButton")!).IsEnabled = true;
            consola.Clear();
            // Fechada também quando não devia abrir: se uma regressão a abrir
            // com o histórico vazio, isto reprova em segundos em vez de deixar
            // o `ShowDialog` pendurado até ao vigia de 3 minutos.
            var semAnterior = Comparar(vazio);
            Verificar($"botões: COMPARAR sem scan anterior diz que não há nenhum (abriu: {semAnterior.Abriu})",
                consola.Text.Contains(L10n.T("log.cmp.none")) && !semAnterior.Abriu);
        }
        finally { Fechar(vazio); }

        // 5. COMPARAR com um scan anterior: abre a janela e o diff tem de
        // contar a história certa (78% warn → 94% pass, e o que só existe agora).
        var caminho = Path.Combine(destino, $"historico-{Environment.ProcessId}.jsonl");
        try { File.Delete(caminho); } catch { }
        var historico = new ScanHistory(caminho);
        historico.Add(RelatorioAnterior());

        var comHistorico = ComHistorico(historico);
        Abrir(comHistorico);
        try
        {
            Definir(comHistorico, "_report", RelatorioAtual());
            ((Button)comHistorico.FindName("CompareButton")!).IsEnabled = true;

            var r = Comparar(comHistorico);
            Verificar($"botões: COMPARAR abriu a janela com o scan anterior ({r.Scans} scan(s))",
                r.Clicou && r.Abriu && r.Scans == 1);
            Verificar($"botões: COMPARAR lista as nove chaves do diff ({r.Linhas})", r.Linhas == 9);
            Verificar($"botões: COMPARAR mostra 78 %, Atenção → 87 % ('{r.Antes}' → '{r.Agora}')",
                r.Antes?.Replace('\u00a0', ' ') == "78 %, Atenção" && r.Agora?.Replace('\u00a0', ' ') == "87 %");
            Verificar($"botões: COMPARAR marca o que não existia antes ('{r.SemAntes}')",
                r.SemAntes == "Sem leitura");
        }
        finally { Fechar(comHistorico); }

        // 6. ETIQUETA: o clique abre o `PrintDialog` (nativo), mas o que a
        // etiqueta leva — modelo e serial — constrói-se sem impressora.
        var etiqueta = OficinaDiag.Reports.LabelPrinter.BuildVisual(RelatorioAtual());
        var moldura = ForaDoEcra(new Window { Content = etiqueta, Width = 320, Height = 200 });
        moldura.Show();
        try
        {
            moldura.UpdateLayout();
            Respirar();
            var textos = Descendentes<TextBlock>(etiqueta).Select(t => t.Text).ToList();
            Verificar($"botões: a etiqueta leva o serial do relatório ({textos.Count} texto(s))",
                textos.Any(t => t.Contains("3B1F0A2C9D")));
            Verificar("botões: a etiqueta leva o modelo",
                textos.Any(t => t.Contains("Galaxy S21")));
        }
        finally { Fechar(moldura); }
    }

    /// <summary>
    /// Clica em COMPARAR e, se a janela abrir (é modal), lê-a e fecha-a de
    /// dentro do dispatcher. Nunca deixa o `ShowDialog` pendurado: mesmo quando
    /// a janela não devia abrir, fecha-a.
    /// </summary>
    private static Comparacao Comparar(Window janela)
    {
        var r = new Comparacao();
        var relogio = new DispatcherTimer(DispatcherPriority.Background, janela.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(100),
        };
        relogio.Tick += (_, _) =>
        {
            // O compare é um painel inline da etapa ③ — não há janela solta.
            if ((janela.FindName("CompareHost") as ContentPresenter)?.Content is not ComparePanel cmp)
                return;
            relogio.Stop();
            r.Abriu = true;
            cmp.UpdateLayout();
            r.Scans = ((ListBox)cmp.FindName("ScanList")).Items.Count;
            var lista = (((ItemsControl)cmp.FindName("DiffList")).ItemsSource
                as IEnumerable<DiffRow>)?.ToList() ?? [];
            r.Linhas = lista.Count;
            r.Antes = lista.FirstOrDefault(x => x.Key == "battery.capacity")?.Before;
            r.Agora = lista.FirstOrDefault(x => x.Key == "battery.capacity")?.Now;
            r.SemAntes = lista.FirstOrDefault(x => x.Key == "test.touch")?.Before;
        };
        relogio.Start();
        try
        {
            r.Clicou = Clicar((Button)janela.FindName("CompareButton")!);
            // Caso raro: a janela pode abrir depois de o clique voltar.
            for (var i = 0; i < 4 && !r.Abriu; i++) Pausa(50);
        }
        finally { relogio.Stop(); }
        return r;
    }

    /// <summary>O que a janela de comparação mostrou (ou não).</summary>
    private sealed class Comparacao
    {
        public bool Clicou;
        public bool Abriu;
        public int Scans = -1;
        public int Linhas = -1;
        public string? Antes;
        public string? Agora;
        public string? SemAntes;
    }

    /// <summary>O gesto que atribui a falha ao botão (o preview do rato não chega).</summary>
    private static void LembrarGesto(MainWindow janela, object alvo) =>
        typeof(MainWindow).GetMethod("LembrarAcao", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(janela, [alvo]);

    /// <summary>Uma `MainWindow` com um histórico emprestado (construtor interno).</summary>
    private static MainWindow ComHistorico(ScanHistory historico) =>
        (MainWindow)Activator.CreateInstance(typeof(MainWindow),
            BindingFlags.Instance | BindingFlags.NonPublic, null, [historico], null)!;

    /// <summary>Põe um campo (privado ou interno) — a mesma via do resto do harness.</summary>
    private static void Definir(object alvo, string campo, object? valor) =>
        alvo.GetType().GetField(campo, BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(alvo, valor);

    /// <summary>As três vias do `App` que transformam uma exceção numa linha de log.</summary>
    private static readonly string[] ViasEngolidas = ["! UI:", "! background:", "! fatal:"];

    /// <summary>
    /// Escreve a linha da via, como o `App` faz — e na consola, que é o que o CI
    /// mostra sem precisar do artefacto.
    /// </summary>
    private static void Anotar(string onde, Exception ex)
    {
        AppLog.Exception(onde, ex);
        Console.WriteLine($"  ! {onde}: {ex.GetType().Name}: {ex.Message}");
    }

    /// <summary>
    /// O log deste run tem alguma linha de exceção engolida, por qualquer das
    /// três vias? Uma só já reprova — foi uma destas que escondeu o checklist
    /// morto durante dois lotes. A contagem vai por via, para o relatório dizer
    /// qual delas disparou.
    /// </summary>
    private static void VerificarUiSemExcecoes(string log)
    {
        string[] linhas;
        try
        {
            linhas = File.Exists(log)
                ? LogFile.DecodeText(File.ReadAllText(log)).Split('\n').Where(l => ViasEngolidas.Any(l.Contains)).ToArray()
                : [];
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  log da UI ilegível: {ex.GetType().Name}");
            linhas = [$"(ilegível) {ex.Message}"];
        }
        foreach (var linha in linhas.Take(10)) Console.WriteLine($"    {linha}");
        var porVia = string.Join(", ", ViasEngolidas.Select(v =>
            $"{v.Replace("! ", "").TrimEnd(':')} {linhas.Count(l => l.Contains(v))}"));
        Verificar($"log sem exceções engolidas ({linhas.Length} linha(s); {porVia})",
            linhas.Length == 0);
    }

    /// <summary>O aviso mostra o texto que o `L10n` manda para esta chave?</summary>
    private static bool TextoDoAviso(string? corpo, string chave)
    {
        var esperado = SemEspacos(L10n.T(chave));
        if (esperado.Length == 0) return false;
        return SemEspacos(corpo ?? "").Contains(esperado[..Math.Min(20, esperado.Length)]);
    }

    /// <summary>
    /// Os botões dos cinco diálogos, clicados a sério. Foi um handler que
    /// escondeu o checklist morto: a exceção ficava na linha «! UI:» do log e a
    /// app seguia, com a marca por pôr. Todos os cliques passam por `Clicar`, e
    /// uma exceção em qualquer um deles reprova o run no fim.
    ///
    /// Os botões que fecham a janela (`DialogResult`) ou abrem um diálogo
    /// nativo ficam de fora: aqui não há modal nem ninguém para os responder —
    /// clicá-los provava o harness, não a app.
    /// </summary>
    private static void ProvarCliques()
    {
        Console.WriteLine("== cliques nos botões dos cinco diálogos ==");
        ThemeManager.Apply(ThemeManager.Claro);
        L10n.Set("pt");

        // 1. Checklist: os três botões de uma linha e a alternância de cada um.
        // Era aqui que o `SetState` rebentava com `KeyNotFoundException` e a
        // marca nunca pegava — por isso o clique tem de pegar, de facto.
        Marcar("clique: checklist");
        var relatorio = RelatorioAtual();
        var checklist = new ChecklistDialog(relatorio);
        Abrir(checklist);
        try
        {
            var itens = checklist.FindName("ItemsPanel") as DependencyObject;
            var marcas = itens is null
                ? Array.Empty<Button>()
                : Descendentes<Button>(itens).ToArray();
            if (marcas.Length < 6)
            {
                Verificar("clique: o checklist tem ok/defeito/n/t", false);
            }
            else
            {
                // A escolha vê-se no fundo do botão; por marcar, tem o do painel.
                static bool Marcada(Button b) =>
                    !ReferenceEquals(b.Background, Application.Current.FindResource("PanelBrush"));
                Verificar("checklist: por marcar, nenhum botão parece escolhido", marcas.Take(3).All(b => !Marcada(b)));
                Verificar("clique: checklist 'ok' marca o item",
                    Clicar(marcas[0]) && Marcada(marcas[0]));
                Verificar("clique: checklist 'defeito' troca a marca",
                    Clicar(marcas[1]) && Marcada(marcas[1])
                    && !Marcada(marcas[0]));
                Verificar("clique: checklist 'n/t' troca a marca",
                    Clicar(marcas[2]) && Marcada(marcas[2])
                    && !Marcada(marcas[1]));
                Verificar("checklist: premir outra vez desmarca",
                    Clicar(marcas[2]) && !Marcada(marcas[2]));
                Verificar("checklist: marcar outro item não desmarca o primeiro",
                    Clicar(marcas[0]) && Clicar(marcas[5])
                    && Marcada(marcas[0])
                    && Marcada(marcas[5]));
            }
        }
        finally { Fechar(checklist); }

        // 2. Opções: idioma e tema aplicam-se em preview assim que se escolhe.
        Marcar("clique: opções");
        var opcoes = new SettingsDialog(DiagConfig.Load());
        Abrir(opcoes);
        try
        {
            var cabecalho = opcoes.FindName("HeaderText") as TextBlock;
            var antes = cabecalho?.Text;
            static void Escolher(ComboBox combo, string tag) =>
                combo.SelectedItem = combo.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(i => i.Tag?.ToString() == tag);
            static string? Selecionado(ComboBox? combo) =>
                (combo?.SelectedItem as ComboBoxItem)?.Tag?.ToString();

            if (opcoes.FindName("LangBox") is ComboBox idiomas)
            {
                Escolher(idiomas, "en");
                Verificar("clique: opções 'English' muda o idioma",
                    L10n.Current == "en" && cabecalho?.Text != antes);
                Escolher(idiomas, "pt");
                Verificar("clique: opções 'Português' volta ao PT", L10n.Current == "pt");
            }
            else Verificar("clique: opções tem a lista de idiomas", false);

            if (opcoes.FindName("ThemeBox") is ComboBox temas)
            {
                Escolher(temas, "escuro");
                Verificar("clique: opções muda o tema a quente",
                    ThemeManager.Current == ThemeManager.Escuro);
                Verificar("clique: idioma e tema são grupos independentes",
                    Selecionado(opcoes.FindName("LangBox") as ComboBox) == "pt"
                    && Selecionado(temas) == "escuro");
                Escolher(temas, "claro");
            }
            else Verificar("clique: opções tem a lista de temas", false);
        }
        finally
        {
            Fechar(opcoes);
            L10n.Set("pt");
            ThemeManager.Apply(ThemeManager.Claro);
        }

        // 3–5. Os três que validam campos: seguro/envio mostram o erro na
        // própria janela (ErrorText) e o diálogo fica aberto; o token ainda
        // abre um aviso nativo (MessageBox). O clique tem de correr o handler
        // até ao fim sem exceção; o erro prova que a validação disparou.
        var validacoes = new (string Nome, Func<Window> Criar, string Botao, string Chave, bool Inline)[]
        {
            ("seguro", () => new InsuranceDialog(DiagConfig.Load()), "GenerateBtn", "ins.err.insured", true),
            ("envio", () => new SendDialog(), "SendBtn", "send.err.contact", true),
            ("token", () => new TokenDialog(), "OkBtn", "dlg.ai.token.empty", false),
        };
        foreach (var (nome, criar, botao, chave, inline) in validacoes)
        {
            Marcar($"clique: {nome} (abrir)");
            var dialogo = criar();
            Abrir(dialogo);
            try
            {
                if (nome == "envio" && dialogo.FindName("PrivacyConsentBox") is CheckBox consentimento)
                {
                    (dialogo.FindName("ShopCodeBox") as TextBox)!.Text = "ABC123";
                    Clicar(consentimento);
                }
                if (dialogo.FindName(botao) is not Button alvo)
                {
                    Verificar($"clique: {nome} tem o botão {botao}", false);
                    continue;
                }

                Marcar($"clique: {nome} ({botao})");
                if (inline)
                {
                    // Se o diálogo voltar a abrir um MessageBox por engano, o
                    // clique bloqueia na thread da UI: a vigia fecha o aviso
                    // nativo ao fim de 5 s e a verificação falha em vez de
                    // pendurar o run até ao limite global.
                    using var vigiaInline = new CancellationTokenSource();
                    var redeInline = VigiaDoMessageBox(vigiaInline.Token, 5000);
                    var clicou = Clicar(alvo);
                    vigiaInline.Cancel();
                    redeInline.Wait(500);
                    var erro = dialogo.FindName("ErrorText") as TextBlock;

                    Verificar($"clique: {nome} correu o handler sem exceção", clicou);
                    Verificar($"clique: {nome} mostrou «{chave}» no erro inline",
                        erro is { Visibility: Visibility.Visible } && erro.Text == L10n.T(chave));
                    Verificar($"clique: {nome} continua aberto depois do erro", dialogo.IsLoaded);
                    continue;
                }

                using var vigia = new CancellationTokenSource();
                var rede = VigiaDoMessageBox(vigia.Token);
                var resposta = ResponderMessageBoxDetalhado("ok");
                var clicouMsg = Clicar(alvo); // fica dentro do MessageBox até alguém responder
                var (corpo, porque) = resposta.GetAwaiter().GetResult();
                vigia.Cancel();
                rede.Wait(500);

                Verificar($"clique: {nome} correu o handler sem exceção", clicouMsg);
                Verificar($"clique: {nome} avisou «{chave}» em vez de seguir ({porque})",
                    TextoDoAviso(corpo, chave));
                Verificar($"clique: {nome} continua aberto depois do aviso", dialogo.IsLoaded);
            }
            finally { Fechar(dialogo); }
        }

        // 6. AppConfirmDialog: Enter/Escape em Confirm(warning: false/true) e YesNoCancel
        (T Resultado, bool FechouPorTecla) ResponderAppConfirmPorTecla<T>(Func<T> abrir, Key tecla)
        {
            var fechouPorFallback = false;
            using var cts = new CancellationTokenSource();
            var ui = Dispatcher.CurrentDispatcher;
            var tarefa = Task.Run(async () =>
            {
                try
                {
                    var prazo = Environment.TickCount64 + 8_000;
                    while (!cts.IsCancellationRequested && Environment.TickCount64 < prazo)
                    {
                        var dlg = await ui.InvokeAsync(() =>
                            Application.Current.Windows.OfType<AppConfirmDialog>()
                                .FirstOrDefault(w => w.IsLoaded && w.IsVisible));
                        if (dlg is not null)
                        {
                            await ui.InvokeAsync(() =>
                            {
                                SetForegroundWindow(new WindowInteropHelper(dlg).Handle);
                                dlg.Activate();
                            }, DispatcherPriority.Input);
                            await Task.Delay(120, cts.Token);
                            Tecla(tecla);
                            var prazoFecho = Environment.TickCount64 + 3_000;
                            while (!cts.IsCancellationRequested && Environment.TickCount64 < prazoFecho)
                            {
                                var aberto = await ui.InvokeAsync(() => dlg.IsVisible);
                                if (!aberto) return;
                                await Task.Delay(50, cts.Token);
                            }
                            if (!cts.IsCancellationRequested)
                            {
                                fechouPorFallback = true;
                                await ui.InvokeAsync(() => { if (dlg.IsVisible) dlg.Close(); });
                            }
                            return;
                        }
                        await Task.Delay(40, cts.Token);
                    }
                }
                catch (OperationCanceledException) { }
            });
            T resultado;
            try { resultado = abrir(); }
            finally
            {
                cts.Cancel();
                try { tarefa.Wait(1_000); } catch { }
            }
            return (resultado, !fechouPorFallback);
        }

        Marcar("clique: AppConfirmDialog Enter/Escape");
        var (confirmNormalEnter, confirmNormalEnterOk) = ResponderAppConfirmPorTecla(
            () => AppConfirmDialog.Confirm(null, "Confirmar ação normal?", "Teste", warning: false), Key.Enter);
        Verificar("clique: AppConfirmDialog Confirm normal com Enter devolve Sim",
            confirmNormalEnterOk && confirmNormalEnter);

        var (confirmWarnEnter, confirmWarnEnterOk) = ResponderAppConfirmPorTecla(
            () => AppConfirmDialog.Confirm(null, "Confirmar aviso destrutivo?", "Teste", warning: true), Key.Enter);
        Verificar("clique: AppConfirmDialog Confirm com warning e Enter devolve Não",
            confirmWarnEnterOk && !confirmWarnEnter);

        var (confirmWarnEsc, confirmWarnEscOk) = ResponderAppConfirmPorTecla(
            () => AppConfirmDialog.Confirm(null, "Confirmar aviso destrutivo?", "Teste", warning: true), Key.Escape);
        Verificar("clique: AppConfirmDialog Confirm com warning e Escape devolve Não",
            confirmWarnEscOk && !confirmWarnEsc);

        var (yncEnter, yncEnterOk) = ResponderAppConfirmPorTecla(
            () => AppConfirmDialog.YesNoCancel(null, "Sair da inspeção?", "Teste", warning: true), Key.Enter);
        Verificar("clique: AppConfirmDialog YesNoCancel com Enter devolve Cancelar",
            yncEnterOk && yncEnter == MessageBoxResult.Cancel);

        var (yncEsc, yncEscOk) = ResponderAppConfirmPorTecla(
            () => AppConfirmDialog.YesNoCancel(null, "Sair da inspeção?", "Teste", warning: true), Key.Escape);
        Verificar("clique: AppConfirmDialog YesNoCancel com Escape devolve Cancelar",
            yncEscOk && yncEsc == MessageBoxResult.Cancel);

        ThemeManager.Apply(ThemeManager.Claro);
    }

    /// <summary>
    /// O aviso de perda de trabalho da bancada: o `MessageBox` é janela nativa,
    /// não entra no `RenderTargetBitmap`. Lido e respondido por UIAutomation, e
    /// as duas respostas são verificadas — «Não» mantém a janela, «Sim» fecha.
    /// </summary>
    private static void ProvarAvisoDaBancada()
    {
        Console.WriteLine("== aviso ao fechar a bancada a meio da sessão ==");
        ThemeManager.Apply(ThemeManager.Claro);

        // A bancada é um painel embutido na etapa — embrulha-se numa janela
        // vazia só para a prova, e o fecho negocia-se pelo RequestClose:
        // «Não» mantém a sessão, «Sim» dispara o CloseRequested que o host
        // usaria para desmontar o painel.
        var painel = new BenchPanel("Pixel 8 (Android)",
            () => Task.FromResult<LiveTelemetry?>(null));
        var janela = PainelEmJanela(painel);
        janela.Width = 920;
        janela.Height = 620;
        janela.WindowStartupLocation = WindowStartupLocation.Manual;
        janela.Left = -20_000;
        janela.Show();
        Respirar();
        var fechou = 0;
        painel.CloseRequested += (_, _) => fechou++;
        try
        {
            var comecar = painel.FindName("StartBtn") as Button;
            comecar!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Verificar("bancada: sessão arrancou (SCAN+ desativado)",
                EsperarPor("bancada: sessão arrancou", "o SCAN+ desativar depois do clique",
                    () => !comecar.IsEnabled, 5000));

            using var vigia = new CancellationTokenSource();
            var rede = VigiaDoMessageBox(vigia.Token);
            var primeira = ResponderMessageBoxDetalhado("nao");
            painel.Dispatcher.Invoke(() => painel.RequestClose()); // bloqueia no MessageBox
            var (corpo, porque) = primeira.GetAwaiter().GetResult();
            vigia.Cancel();
            rede.Wait(500);

            Verificar($"bancada: o aviso apareceu ({porque})", corpo is not null);
            var esperado = SemEspacos(L10n.T("bench.confirm.abort"));
            Verificar($"bancada: o texto é o do L10n ('{corpo ?? porque}')",
                corpo is not null && SemEspacos(corpo).Contains(esperado[..30]));
            Verificar("bancada: responder Não mantém a sessão", fechou == 0);

            using var vigia2 = new CancellationTokenSource();
            var rede2 = VigiaDoMessageBox(vigia2.Token);
            var segunda = ResponderMessageBox("sim");
            painel.Dispatcher.Invoke(() => painel.RequestClose());
            var corpo2 = segunda.GetAwaiter().GetResult();
            vigia2.Cancel();
            rede2.Wait(500);
            Verificar("bancada: responder Sim fecha a sessão",
                corpo2 is not null && Esperar(() => fechou > 0, 3000));
        }
        finally
        {
            try { janela.Close(); } catch { }
        }
    }

    /// <summary>Servidor TCP que aceita ligações e nunca responde — prende o pedido a meio.</summary>
    private sealed class ServidorPendurado : IDisposable
    {
        private readonly TcpListener _escutador = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly List<TcpClient> _clientes = new();
        private int _pedidos;

        public ServidorPendurado()
        {
            _escutador.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_escutador.LocalEndpoint).Port}";
            _ = Task.Run(async () =>
            {
                while (!_cts.IsCancellationRequested)
                {
                    try
                    {
                        var cliente = await _escutador.AcceptTcpClientAsync(_cts.Token);
                        lock (_clientes) _clientes.Add(cliente);
                        Interlocked.Increment(ref _pedidos);
                    }
                    catch { break; }
                }
            });
        }

        public string Url { get; }

        public int Pedidos => Volatile.Read(ref _pedidos);

        public void Dispose()
        {
            _cts.Cancel();
            _escutador.Stop();
            lock (_clientes)
            {
                foreach (var c in _clientes)
                {
                    try { c.Dispose(); } catch { }
                }
                _clientes.Clear();
            }
            _cts.Dispose();
        }
    }

    /// <summary>Cor sólida de um brush (null se for gradiente ou nulo).</summary>
    private static Color? Cor(Brush? brush) => brush is SolidColorBrush s ? s.Color : null;

    /// <summary>O primeiro título visível de uma StatusRow do ecrã Estado.</summary>
    private static TextBlock? PrimeiroTituloDeEstado(FrameworkElement ecra)
    {
        foreach (var row in Descendentes<StatusRow>(ecra))
        {
            if (row.FindName("TitleText") is TextBlock titulo && titulo.IsVisible)
                return titulo;
        }
        return null;
    }

    /// <summary>
    /// Troca de tema com a janela **já aberta**: prova que os DynamicResource
    /// chegam ao ecrã Estado e aos cinco diálogos sem os reabrir. Antes só se
    /// sabia que abrem já no tema — o T-06 pede a troca a quente.
    /// </summary>
    private static void ProvarTrocaTema(string destino, DeviceReport relatorio)
    {
        Console.WriteLine("== troca de tema com a janela aberta ==");

        ThemeManager.Apply(ThemeManager.Claro);
        var janela = ForaDoEcra(ComRelatorio(new MainWindow(), relatorio));
        // Esta captura pede 1000×700 à mão: sem desligar a memória da janela,
        // o arranque aplicava os 85% da área útil por cima do tamanho da prova.
        typeof(MainWindow).GetProperty("GerirCaixaDaJanela", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(janela, false);
        janela.Width = 1000;
        janela.Height = 700;
        janela.Show();
        Respirar();

        try
        {
            if (VisualTreeHelper.GetChildrenCount(janela) == 0) return;
            if (VisualTreeHelper.GetChild(janela, 0) is not FrameworkElement raiz) return;
            raiz.UpdateLayout();
            Respirar();

            var fundoAntes = Cor(Application.Current.TryFindResource("BgBrush") as Brush);
            // A lista técnica (ResultsList) vive no painel ① legado, que o
            // redesenho nunca mostra — a prova da repintura mede agora a
            // StatusRow do ecrã Estado, que é o que o utilizador vê. As
            // linhas são reconstruídas na troca de tema (RefreshResults),
            // por isso o TextBlock tem de ser buscado de novo — segurar a
            // referência antiga media um elemento já fora da árvore.
            var ecraEstado = janela.FindName("StateScreen") as FrameworkElement;
            var itemAntes = ecraEstado is null ? null : PrimeiroTituloDeEstado(ecraEstado);
            var textoAntes = Cor(itemAntes?.Foreground);
            var chaveAntes = itemAntes?.Text;

            Gravar(raiz, Path.Combine(destino, "troca-claro.png"));
            Console.WriteLine("  troca-claro.png");

            ThemeManager.Apply(ThemeManager.Escuro);
            Respirar();
            raiz.UpdateLayout();
            Respirar();

            var fundoDepois = Cor(Application.Current.TryFindResource("BgBrush") as Brush);
            var itemDepois = ecraEstado is null ? null : PrimeiroTituloDeEstado(ecraEstado);
            var textoDepois = Cor(itemDepois?.Foreground);
            var chaveDepois = itemDepois?.Text;

            Verificar($"troca: fundo muda (claro {fundoAntes} → escuro {fundoDepois})",
                fundoAntes is not null && fundoDepois is not null && fundoAntes != fundoDepois);
            Verificar("troca: janela já aberta apanha o BgBrush novo",
                Cor(janela.Background) is { } fundoJanela && fundoJanela == fundoDepois);
            Verificar($"troca: o Estado repinta sem reabrir ({textoAntes} → {textoDepois})",
                textoAntes is not null && textoDepois is not null && textoAntes != textoDepois);
            Verificar($"troca: o Estado mantém a mesma linha ('{chaveAntes}' → '{chaveDepois}')",
                !string.IsNullOrEmpty(chaveAntes) && chaveAntes == chaveDepois);

            var ligacao = Descendentes<TextBlock>(janela).Where(t => t.Name == "SubtitleText")
                .SelectMany(t => t.Inlines.OfType<System.Windows.Documents.Hyperlink>()).FirstOrDefault();
            Verificar("troca: a ligação do resumo usa a cor do tema novo", ligacao is not null
                && Cor(ligacao.Foreground) == Cor(Application.Current.TryFindResource("AccentTextBrush") as Brush));

            Gravar(raiz, Path.Combine(destino, "troca-escuro.png"));
            Console.WriteLine("  troca-escuro.png");
        }
        finally { janela.Close(); }

        // Os cinco diálogos do T-06, cada um aberto uma vez e trocado a quente.
        var dialogos = new (string Nome, Func<Window> Criar)[]
        {
            ("checklist", () => new ChecklistDialog(relatorio)),
            ("seguro", () => new InsuranceDialog(DiagConfig.Load())),
            ("envio", () => new SendDialog()),
            ("token", () => new TokenDialog()),
            ("opcoes", () => new SettingsDialog(DiagConfig.Load())),
        };

        foreach (var (nome, criar) in dialogos)
        {
            ThemeManager.Apply(ThemeManager.Claro);
            var dialogo = ForaDoEcra(criar());
            dialogo.Show();
            Respirar();
            try
            {
                dialogo.UpdateLayout();
                var antes = Cor(dialogo.Background);

                ThemeManager.Apply(ThemeManager.Escuro);
                Respirar();
                dialogo.UpdateLayout();

                var depois = Cor(dialogo.Background);
                var esperado = Cor(Application.Current.TryFindResource("BgBrush") as Brush);
                Verificar($"troca: {nome} repinta aberto ({antes} → {depois})",
                    antes is not null && depois is not null && antes != depois && depois == esperado);

                if (nome == "opcoes" && VisualTreeHelper.GetChildrenCount(dialogo) > 0
                    && VisualTreeHelper.GetChild(dialogo, 0) is FrameworkElement raizDialogo)
                {
                    Gravar(raizDialogo, Path.Combine(destino, "troca-opcoes-escuro.png"));
                    Console.WriteLine("  troca-opcoes-escuro.png");
                }
            }
            finally { dialogo.Close(); }
        }

        ThemeManager.Apply(ThemeManager.Claro);
    }

    /// <summary>
    /// Abre o ComboBox com F4, navega com Down, confirma com Enter e fecha com
    /// Esc — as teclas que a caixa promete — e grava o popup em PNG.
    /// </summary>
    private static void ProvarCombo(string destino, string tema)
    {
        var janela = ForaDoEcra(new SettingsDialog(DiagConfig.Load()));
        janela.Show();
        Respirar();
        try
        {
            // Sem activação a janela não recebe foco de teclado e as teclas
            // não chegam ao combo.
            SetForegroundWindow(new WindowInteropHelper(janela).Handle);
            janela.Activate();
            Respirar();

            if (Primeiro<ComboBox>(janela) is not { } combo)
            {
                Verificar($"{tema}: combo encontrado", false);
                return;
            }

            combo.Focus();
            Keyboard.Focus(combo);
            Respirar();
            Console.WriteLine($"  combo foco: {(combo.IsKeyboardFocused ? "sim" : "não")}");

            Verificar($"{tema}: começa fechado", !combo.IsDropDownOpen);

            Verificar($"{tema}: dropdown abre por teclado", AbrirPorTeclado(combo));

            var popup = combo.Template.FindName("PART_Popup", combo) as Popup;
            var painel = popup?.Child as FrameworkElement;
            Verificar($"{tema}: popup aberto",
                Esperar(() => popup is { IsOpen: true } && painel is { IsVisible: true }, 2000));
            if (painel is not null)
            {
                painel.UpdateLayout();
                var ficheiro = Path.Combine(destino, $"combo-{tema}-aberto.png");
                var (pw, ph) = Gravar(painel, ficheiro);
                Console.WriteLine($"  {Path.GetFileName(ficheiro),-26} {pw}x{ph}");
            }

            // Down destaca o item seguinte; Enter confirma. Espera-se pelo
            // destaque em vez de dormir — era isso que tornava isto intermitente.
            var antes = combo.SelectedIndex;
            var esperado = Math.Min(antes + 1, combo.Items.Count - 1);
            var alvo = combo.ItemContainerGenerator.ContainerFromIndex(esperado) as ComboBoxItem;
            Tecla(Key.Down);
            Esperar(() => alvo?.IsHighlighted == true, 2000);
            Tecla(Key.Enter);
            Verificar($"{tema}: Enter fecha", Esperar(() => !combo.IsDropDownOpen, 2000));
            Verificar($"{tema}: Down+Enter seleciona o item {esperado} (de {antes} para {combo.SelectedIndex})",
                combo.SelectedIndex == esperado);

            var depois = combo.SelectedIndex;
            Verificar($"{tema}: abre outra vez", AbrirPorTeclado(combo));
            Tecla(Key.Escape);
            Verificar($"{tema}: Esc fecha", Esperar(() => !combo.IsDropDownOpen, 2000));
            Verificar($"{tema}: Esc não muda a seleção", combo.SelectedIndex == depois);
        }
        finally { janela.Close(); }
    }

    /// <summary>
    /// Tecla real: `keybd_event` entra pela mesma fila de mensagens que o
    /// teclado físico. `InputManager.ProcessInput` não chega ao ComboBox —
    /// os eventos sintéticos não passam pelo roteamento do HwndSource.
    /// </summary>
    private static void Tecla(Key tecla, bool comAlt = false)
    {
        var vk = (byte)KeyInterop.VirtualKeyFromKey(tecla);
        if (comAlt) keybd_event(VkMenu, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, KeyUp, UIntPtr.Zero);
        if (comAlt) keybd_event(VkMenu, 0, KeyUp, UIntPtr.Zero);
    }

    /// <summary>
    /// F4 é o acelerador documentado; Alt+Down é o outro. Devolve se o
    /// dropdown ficou aberto, esperando pela condição em vez de dormir.
    /// </summary>
    private static bool AbrirPorTeclado(ComboBox combo)
    {
        Tecla(Key.F4);
        if (Esperar(() => combo.IsDropDownOpen, 1500)) return true;
        Tecla(Key.Down, comAlt: true);
        return Esperar(() => combo.IsDropDownOpen, 1500);
    }

    /// <summary>
    /// Espera que a condição fique verdadeira, bombando mensagens, até ao
    /// timeout. Pausas fixas davam um teste intermitente em runner carregado:
    /// 200ms chegavam numa corrida e não na seguinte.
    /// </summary>
    /// <summary>
    /// Espera com prazo e, ao esgotar, imprime **o que se esperava**. Uma
    /// condição que nunca fica verdadeira tem de deixar rasto com nome próprio,
    /// senão o run só diz «falhou».
    /// </summary>
    private static bool EsperarPor(string prova, string esperado, Func<bool> condicao, int timeoutMs = 10_000)
    {
        if (Esperar(condicao, timeoutMs)) return true;
        Console.WriteLine($"  prazo esgotado em «{prova}» ({timeoutMs} ms): esperava {esperado}");
        return false;
    }

    private static bool Esperar(Func<bool> condicao, int timeoutMs)
    {
        var fim = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < fim)
        {
            if (condicao()) return true;
            Pausa(20);
        }
        return condicao();
    }

    /// <summary>Bombear o dispatcher/mensagens durante N ms (as teclas entram por WM_KEYDOWN).</summary>
    private static void Pausa(int ms)
    {
        var fim = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < fim)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        }
    }

    private static void Verificar(string nome, bool ok)
    {
        Console.WriteLine($"  [{(ok ? "OK" : "FALHA")}] {nome}");
        if (_provas is not null)
        {
            try { File.AppendAllText(_provas, $"[{(ok ? "OK" : "FALHA")}] {nome}{Environment.NewLine}"); }
            catch { } // o registo nunca pode derrubar a prova
        }
        if (!ok) _falhas++;
    }

    /// <summary>
    /// Grava um elemento em PNG sobre o fundo do tema. Único sítio que escreve
    /// imagens — havia dois e só um pintava o fundo opaco.
    /// </summary>
    private static (int W, int H) Gravar(
        FrameworkElement raiz, string ficheiro, double? esperadoLargura = null,
        double? esperadoAltura = null, bool fundoDoTema = false)
    {
        var w = Math.Max(1, (int)Math.Ceiling(raiz.ActualWidth));
        var h = Math.Max(1, (int)Math.Ceiling(raiz.ActualHeight));
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(Fundo(w, h));
        bmp.Render(raiz);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        // Bloco fechado, e não `using var`: a verificação relê o ficheiro, e
        // com o `using var` ele ainda estava aberto para escrita (IOException
        // em todas as capturas, run 43901656490).
        using (var fs = File.Create(ficheiro))
            enc.Save(fs);

        // Todas as capturas passam por aqui, por isso é aqui que se verifica
        // que não estão vazias: um `RenderTargetBitmap` de um elemento sem
        // filhos pintados dá um PNG de uma só cor, que ninguém abre e que
        // «prova» tudo — foi o que aconteceu a uma captura de barra de scroll em 2026-11-15.
        ConferirCaptura(ficheiro, bmp.PixelWidth, bmp.PixelHeight, esperadoLargura, esperadoAltura,
            fundoDoTema);
        return (bmp.PixelWidth, bmp.PixelHeight);
    }

    /// <summary>
    /// Cada PNG verifica-se a si mesmo: o que
    /// distingue uma janela desenhada de um retângulo de fundo é o tamanho
    /// pedido, a variedade de cores e a cor do tema lá dentro. Um
    /// `RenderTargetBitmap` sem os filhos pintados dá um PNG de uma cor —
    /// passa por captura e não prova nada.
    ///
    /// Devolve as razões medidas no log (dimensão, cores, variância, peso do
    /// fundo do tema), para uma falha dizer o que viu e não só que falhou.
    /// </summary>
    private static void ConferirCaptura(
        string ficheiro, int w, int h, double? esperadoLargura, double? esperadoAltura, bool fundoDoTema)
    {
        var nome = Path.GetFileName(ficheiro);
        try
        {
            using var fs = File.OpenRead(ficheiro);
            var dec = new PngBitmapDecoder(fs, BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            var bgra = new FormatConvertedBitmap(dec.Frames[0], PixelFormats.Bgra32, null, 0);
            var stride = bgra.PixelWidth * 4;
            var pixels = new byte[stride * bgra.PixelHeight];
            bgra.CopyPixels(pixels, stride, 0);
            var total = bgra.PixelWidth * bgra.PixelHeight;

            var cores = new HashSet<int>();
            var contagem = new Dictionary<int, int>();
            double soma = 0, somaQuadrados = 0;
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var b = pixels[i];
                var g = pixels[i + 1];
                var r = pixels[i + 2];
                var rgb = b | (g << 8) | (r << 16);
                cores.Add(rgb);
                contagem[rgb] = (contagem.TryGetValue(rgb, out var n) ? n : 0) + 1;
                var luz = 0.299 * r + 0.587 * g + 0.114 * b;
                soma += luz;
                somaQuadrados += luz * luz;
            }

            var dominante = contagem.Count == 0 ? 0.0 : (double)contagem.Values.Max() / total;
            var media = total == 0 ? 0 : soma / total;
            // Variância da luminância numa escala 0–255: um PNG uniforme dá 0.
            var variancia = total == 0 ? 0 : Math.Max(0, somaQuadrados / total - media * media);

            // A cor de fundo do tema tem de estar lá: é o que o `Fundo(w, h)`
            // pinta por baixo, e um render que não pintou nada tem-na a 100%.
            var fundo = (Application.Current.TryFindResource("BgBrush") as SolidColorBrush)?.Color
                        ?? Colors.Black;
            var corFundo = fundo.B | (fundo.G << 8) | (fundo.R << 16);
            var pesoFundo = contagem.TryGetValue(corFundo, out var daCor) ? (double)daCor / total : 0.0;
            var corDoTema = !fundoDoTema || pesoFundo >= 0.02;

            // O que sai é a **área cliente**: sem moldura nem barra de título
            // (~16 px a menos), a janela encolhe-se à work area, e os diálogos
            // com `SizeToContent` ficam mais altos do que o `Height` pedido.
            // Exigir igualdade ao pedido reprovou as 59 (run 43903982912) por
            // uma expectativa inventada; o que se exige é a largura pedida (já
            // limitada pela work area, menos a moldura) e que não seja uma
            // tira: um render cortado ou de 1 px não passa, e a altura só tem
            // chão.
            var larguraDaArea = OficinaDiag.Ui.WindowFit.AreaForcada is { } areaForcada
                ? areaForcada.Width
                : SystemParameters.WorkArea.Width;
            var dimensao = esperadoLargura is not { } el
                           || (w >= Math.Min(el, larguraDaArea) - 40
                               && w <= Math.Min(el, larguraDaArea) + 2
                               && h >= 120);
            var esperado = esperadoLargura is { } l && esperadoAltura is { } a
                ? $" (pedido {l:0}x{a:0})"
                : "";

            Verificar($"captura {nome}: {w}x{h}{esperado}, {cores.Count} cores, " +
                      $"variância {variancia:0.0}, fundo do tema {pesoFundo:P0}, {dominante:P0} na dominante",
                dimensao && w >= 40 && h >= 40 && cores.Count >= 6
                && variancia >= 8 && corDoTema && dominante <= 0.98);
        }
        catch (Exception ex)
        {
            Verificar($"captura {nome}: legível ({ex.GetType().Name})", false);
        }
    }

    /// <summary>
    /// Compara cada PNG do destino com o baseline de mesmo nome. Um pixel conta
    /// como diferente quando um canal de cor se afasta mais de
    /// <see cref="ToleranciaCanal"/> (ruído de anti-aliasing não conta); a
    /// captura reprova quando os diferentes passam <see cref="LimiteDiferenca"/>.
    /// Quando há diferença, `diff-<nome>.png` fica no destino com os pixéis
    /// diferentes a vermelho — a falha vê-se sem abrir as duas imagens.
    /// Uma captura sem baseline é nova e não reprova; uma baseline sem captura
    /// é órfã (a captura foi renomeada ou removida) e reprova.
    /// </summary>
    private const int ToleranciaCanal = 16;
    private const double LimiteDiferenca = 0.005; // 0,5% dos pixéis

    private static void CompararBaselines(string destino, string dirBaselines)
    {
        var existe = Directory.Exists(dirBaselines);
        Verificar($"baselines: a pasta {dirBaselines} existe", existe);
        if (!existe) return;

        var atuais = Directory.GetFiles(destino, "*.png")
            .Select(f => Path.GetFileName(f)!)
            .Where(n => !n.StartsWith("diff-"))
            .ToList();
        var esperadas = Directory.GetFiles(dirBaselines, "*.png")
            .Select(f => Path.GetFileName(f)!).ToList();

        var comparadas = 0;
        foreach (var nome in atuais.OrderBy(n => n))
        {
            var fBase = Path.Combine(dirBaselines, nome);
            if (!File.Exists(fBase))
            {
                Console.WriteLine($"  {nome}: sem baseline — captura nova");
                continue;
            }
            comparadas++;
            CompararPng(fBase, Path.Combine(destino, nome),
                Path.Combine(destino, $"diff-{nome}"));
        }

        var orfas = esperadas.Where(e => !atuais.Contains(e)).ToList();
        Verificar($"baselines: {comparadas} capturas comparadas",
            comparadas > 0 || esperadas.Count == 0);
        if (orfas.Count > 0)
            Console.WriteLine($"  órfãs: {string.Join(", ", orfas)}");
        Verificar("baselines: nenhuma baseline órfã", orfas.Count == 0);
    }

    private static void CompararPng(string fBase, string fAtual, string fDiff)
    {
        var nome = Path.GetFileName(fAtual);
        try
        {
            var (pb, bw, bh) = LerPixels(fBase);
            var (pa, aw, ah) = LerPixels(fAtual);
            if (bw != aw || bh != ah)
            {
                Verificar($"baseline {nome}: mesmas dimensões " +
                          $"(baseline {bw}x{bh}, atual {aw}x{ah})", false);
                return;
            }
            var diferentes = 0;
            var diff = (byte[])pa.Clone();
            for (var i = 0; i < pa.Length; i += 4)
            {
                var d = Math.Abs(pa[i] - pb[i]) > ToleranciaCanal
                     || Math.Abs(pa[i + 1] - pb[i + 1]) > ToleranciaCanal
                     || Math.Abs(pa[i + 2] - pb[i + 2]) > ToleranciaCanal;
                if (!d) continue;
                diferentes++;
                diff[i] = 0; diff[i + 1] = 0; diff[i + 2] = 255; diff[i + 3] = 255;
            }
            var razao = (double)diferentes / (aw * ah);
            if (diferentes > 0)
            {
                var wb = new WriteableBitmap(aw, ah, 96, 96, PixelFormats.Bgra32, null);
                wb.WritePixels(new Int32Rect(0, 0, aw, ah), diff, aw * 4, 0);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(wb));
                using (var fs = File.Create(fDiff)) enc.Save(fs);
            }
            else
            {
                try { File.Delete(fDiff); } catch { }
            }
            Verificar($"baseline {nome}: {razao:P2} de pixéis diferentes ({aw}x{ah})",
                razao <= LimiteDiferenca);
        }
        catch (Exception ex)
        {
            Verificar($"baseline {nome}: comparável ({ex.GetType().Name})", false);
        }
    }

    /// <summary>Descodifica um PNG para pixéis BGRA32, como o ConferirCaptura.</summary>
    private static (byte[] Pixels, int W, int H) LerPixels(string ficheiro)
    {
        using var fs = File.OpenRead(ficheiro);
        var dec = new PngBitmapDecoder(fs, BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        var bgra = new FormatConvertedBitmap(dec.Frames[0], PixelFormats.Bgra32, null, 0);
        var stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        return (pixels, bgra.PixelWidth, bgra.PixelHeight);
    }

    /// <summary>
    /// Injeta um relatório na janela principal para fotografar o painel de
    /// resultados (a coluna de estado e o `[skipped]`). O campo é privado e
    /// não há construtor que o aceite: reflexão aqui é mais honesta do que
    /// alargar a API da app só para tirar uma captura.
    /// </summary>
    /// <summary>Ficheiro de config isolado do harness (RedirectTo no Main).</summary>
    private static string ConfigFile(string destino) =>
        Path.Combine(destino, "config", "oficinaos-diag.config.json");

    /// <summary>
    /// DG-UX4: sem perfil guardado a app abre na primeira utilização. As
    /// capturas do shell precisam do perfil já escolhido — semeia balcão.
    /// </summary>
    private static void SemearPerfilBalcao(string destino)
    {
        var cfg = new DiagConfig();
        cfg.Profile = "balcao";
        // Já respondido: a pergunta sobre os erros tapava todas as capturas.
        cfg.ReportProblems = false;
        cfg.Save();
        if (!File.Exists(ConfigFile(destino)))
            Console.WriteLine("  [FALHA] config do harness não foi gravado");
    }

    private static MainWindow ComRelatorio(MainWindow janela, DeviceReport relatorio)
    {
        try
        {
            typeof(MainWindow)
                .GetField("_report", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(janela, relatorio);
            janela.Loaded += (_, _) =>
            {
                try
                {
                    typeof(MainWindow)
                        .GetMethod("RefreshResults", BindingFlags.NonPublic | BindingFlags.Instance)!
                        .Invoke(janela, null);
                }
                catch (Exception ex) { Console.WriteLine($"  resultados: {ex.GetType().Name}"); }
            };
        }
        catch (Exception ex) { Console.WriteLine($"  injeção do relatório: {ex.GetType().Name}"); }
        return janela;
    }

    private static void AbrirArea(MainWindow janela, DeviceArea area) =>
        (janela.FindName("StateScreen") as StateView)?.ShowArea(area);

    private static void AbrirAssistente(MainWindow janela)
    {
        typeof(MainWindow).GetMethod("OpenAssistant", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(janela, null);
        Respirar();
    }

    /// <summary>A IA a instalar a Coruja, parada na confirmação do passo sem volta.</summary>
    private static Task<bool> MostrarAgente(MainWindow janela, CancellationToken ct = default)
    {
        var painel = (AssistantPanel)janela.FindName("AssistantScreen");
        painel.BeginAgent();
        painel.AgentSaid("Vou ver se o telemóvel está pronto e instalar a Coruja.");
        foreach (var passo in new[] { "agent.tool.ver_estado", "agent.tool.instalar_aplicacao" })
            painel.AgentStep(passo);
        painel.AgentSaid("A Coruja já está instalada. Falta ativá-la.");
        var pedido = painel.ConfirmAsync(L10n.T("agent.confirm.owner"), ct);
        Respirar();
        return pedido;
    }

    private static void Perguntar(MainWindow janela, AssistantTopic tema)
    {
        (janela.FindName("AssistantScreen") as AssistantPanel)?.Ask(tema);
        Respirar();
    }

    /// <summary>
    /// O diagnóstico por áreas e o assistente: chega-se a todas as áreas e a
    /// todas as funções antigas, e o assistente nunca age sozinho.
    /// </summary>
    private static void ProvarDiagnosticoEAssistente()
    {
        Console.WriteLine("== diagnóstico por áreas e Assistente IA ==");
        ThemeManager.Apply(ThemeManager.Claro);
        L10n.Set("pt");

        MainWindow Janela(double largura, double altura)
        {
            var w = ComRelatorio(new MainWindow(), RelatorioCompleto());
            typeof(MainWindow).GetProperty("GerirCaixaDaJanela", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(w, false);
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Width = largura;
            w.Height = altura;
            Abrir(w);
            Respirar();
            return w;
        }

        var larga = Janela(1440, 860);
        try
        {
            var estado = (StateView)larga.FindName("StateScreen");
            var assistente = (AssistantPanel)larga.FindName("AssistantScreen");
            var cabecalho = (AppHeader)larga.FindName("RedesignHeader");
            var lista = (AreaList)estado.FindName("Areas");
            var pagina = (AreaPage)estado.FindName("AreaDetail");
            var resumo = (FrameworkElement)estado.FindName("SummaryPanel");
            Verificar("assistente: numa janela larga está sempre à vista e sem botão para o abrir",
                assistente.Visibility == Visibility.Visible && !assistente.ShowClose && !cabecalho.AssistantAvailable);

            var botoes = Descendentes<Button>(lista).ToList();
            var falhou = new List<string>();
            foreach (var botao in botoes.Skip(1))
            {
                Clicar(botao);
                Respirar();
                if (pagina.Visibility != Visibility.Visible || resumo.Visibility == Visibility.Visible
                    || estado.SelectedArea is null)
                    falhou.Add(System.Windows.Automation.AutomationProperties.GetName(botao));
            }
            Verificar($"diagnóstico: cada área da lista abre a sua página ({string.Join("; ", falhou)})",
                botoes.Count > 8 && falhou.Count == 0);
            Clicar(botoes[0]);
            Respirar();
            Verificar("diagnóstico: o resumo volta a abrir",
                resumo.Visibility == Visibility.Visible && estado.SelectedArea is null);

            foreach (var nome in new[] { "NextButton", "RepairButton", "SaveButton", "RescanButton" })
                Verificar($"diagnóstico: a função {nome} continua no ecrã",
                    estado.FindName(nome) is Button { Visibility: Visibility.Visible });

            var conversa = (Panel)assistente.FindName("Conversation");
            bool AvisoDaCoruja(string chave, bool botao) =>
                Descendentes<TextBlock>(conversa).Any(x => x.Text == L10n.F(chave, "3.4.4"))
                && Descendentes<Button>(conversa).Any(b => b.Content as string == L10n.T("install.update")) == botao;
            assistente.SetCoruja(new("3.4.4", true, true));
            Respirar();
            Verificar("assistente: com uma Coruja antiga diz a versão e oferece atualizar", AvisoDaCoruja("assistant.coruja.update", true));
            assistente.SetCoruja(new("3.4.4", true, false));
            Respirar();
            Verificar("assistente: com a Coruja em dia não oferece nada", AvisoDaCoruja("assistant.coruja.current", false));
            assistente.SetCoruja(new("3.4.4", true, null));
            Respirar();
            Verificar("assistente: sem resposta do servidor não diz que está em dia", AvisoDaCoruja("assistant.coruja.unknown", false));
            assistente.SetCoruja(null);
            Respirar();

            var antes = conversa.Children.Count;
            Perguntar(larga, AssistantTopic.Hot);
            Verificar("assistente: uma queixa junta pergunta e resposta", conversa.Children.Count == antes + 2);
            Verificar("assistente: responder não muda de ecrã nem começa nada",
                estado.Visibility == Visibility.Visible && ((FrameworkElement)larga.FindName("BusyBar")).Visibility != Visibility.Visible);

            var caixa = (TextBox)assistente.FindName("QuestionBox");
            bool Le(string texto) => Descendentes<TextBox>(conversa).Any(t => t.Text == texto);
            OficinaDiag.Cloud.ChristmasOffer.Override = true;
            caixa.Text = "zzz qqq";
            Clicar((Button)assistente.FindName("SendButton"));
            Respirar();
            Verificar("assistente: qualquer queixa vai para a IA, e antes de enviar pede o sim",
                Le(L10n.T("agent.talk.consent")) && !Descendentes<TextBlock>(conversa).Any(t => t.Text == L10n.T("assistant.nomatch")));
            Clicar(Descendentes<Button>(conversa).First(b => b.Content as string == L10n.T("agent.confirm.no")));
            Respirar();
            Verificar("assistente: sem o sim nada sai do computador e respondem os temas prontos",
                Le(L10n.T("agent.local.declined")) && Descendentes<TextBlock>(conversa).Any(t => t.Text == L10n.T("assistant.nomatch")));
            Verificar("assistente: o que se lê na conversa seleciona-se e copia-se, e não se altera",
                Descendentes<TextBox>(conversa).All(t => t is { IsReadOnly: true, IsEnabled: true, Focusable: true }) && Le("zzz qqq"));

            var pedido = MostrarAgente(larga);
            Verificar("assistente: agente, à espera do sim, não se escreve nem se avança",
                !caixa.IsEnabled && !pedido.IsCompleted);
            Verificar("assistente: agente, a confirmação também deixa parar tudo",
                Descendentes<Button>(conversa).Any(b => b.Content as string == L10n.T("agent.stop")));
            typeof(MainWindow).GetMethod("ShowWorkbench", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(larga, [false]);
            Respirar();
            Verificar("assistente: agente, a bancada não tapa a conversa a meio", assistente.IsVisible);
            Clicar(Descendentes<Button>(conversa).First(b => b.Content as string == L10n.T("agent.confirm.no")));
            Respirar();
            Verificar("assistente: agente, carregar em Não recusa o passo sem volta", pedido is { IsCompletedSuccessfully: true, Result: false });
            var escolha = assistente.NextMessageAsync(["Sim", "Não"], CancellationToken.None);
            Respirar();
            Verificar("assistente: agente, uma pergunta mostra as suas respostas e não «Já está»",
                !Descendentes<Button>(conversa).Any(b => b.Content as string == L10n.T("agent.done")));
            Clicar(Descendentes<Button>(conversa).First(b => b.Content as string == "Não"));
            Respirar();
            Verificar("assistente: agente, carregar numa resposta é dizê-la", escolha is { IsCompletedSuccessfully: true, Result: "Não" });
            var resposta = assistente.NextMessageAsync([], CancellationToken.None);
            Respirar();
            caixa.Text = "coruja-family://setup?v=1&key=segredo";
            Clicar((Button)assistente.FindName("SendButton"));
            Respirar();
            Verificar("assistente: agente, o código da família chega ao programa e não fica no ecrã",
                resposta is { IsCompletedSuccessfully: true } && resposta.Result.Contains("segredo")
                && !Descendentes<TextBox>(conversa).Any(t => t.Text.Contains("segredo")));
            var morada = assistente.NextMessageAsync(["Agora não"], CancellationToken.None, isPrivate: true);
            Respirar();
            caixa.Text = "Rua de Exemplo 1, Lisboa";
            Clicar((Button)assistente.FindName("SendButton"));
            Respirar();
            Verificar("assistente: agente, a morada vê-se no ecrã e não vai na conversa copiada",
                morada is { IsCompletedSuccessfully: true, Result: "Rua de Exemplo 1, Lisboa" } && Le("Rua de Exemplo 1, Lisboa")
                && !assistente.Transcript().Contains("Exemplo") && assistente.Transcript().Contains(L10n.T("assistant.talk.private")));
            var sitio = assistente.NextMessageAsync([], CancellationToken.None, isPrivate: true);
            assistente.AnswerWaiting("sitio-do-mapa");
            Respirar();
            Verificar("assistente: agente, o sítio apanhado do mapa responde à pergunta e não aparece na conversa",
                sitio is { IsCompletedSuccessfully: true, Result: "sitio-do-mapa" } && !Le("sitio-do-mapa")
                && !assistente.Transcript().Contains("sitio-do-mapa"));
            assistente.PersonSaid("a Ana é 900 000 001");
            Respirar();
            var texto = assistente.Transcript();
            Verificar("assistente: agente, a conversa copia-se e guarda-se inteira, sem telefones nem códigos",
                ((FrameworkElement)assistente.FindName("TranscriptActions")).IsVisible
                && texto.Contains("A Coruja já está instalada. Falta ativá-la.") && texto.Contains(L10n.T("agent.tool.ver_estado"))
                && texto.Contains(L10n.T("assistant.talk.phone")) && !texto.Contains("900 000 001") && !texto.Contains("segredo"));
            Verificar("assistente: agente, o que se autorizou também se copia",
                texto.Contains(L10n.T("agent.confirm.owner")) && texto.Contains(L10n.T("agent.confirm.no")));
            var mensagens = Descendentes<TextBox>(conversa).ToList();
            var de = mensagens.FindIndex(m => m.Text == "zzz qqq");
            var ate = mensagens.Count - 1;
            Point Letra(int mensagem, int letra)
            {
                var sitio = mensagens[mensagem].GetRectFromCharacterIndex(letra);
                return new Point(sitio.X + 1, sitio.Y + sitio.Height / 2);
            }
            bool Arrastar(int origem, int letra, int destino, int ateLetra)
            {
                assistente.StartSelection(mensagens[origem], Letra(origem, letra));
                return assistente.ExtendSelection(mensagens[destino].TranslatePoint(Letra(destino, ateLetra), conversa));
            }
            bool Marcado() => mensagens[de].SelectedText == "qqq" && mensagens[ate].SelectedText == "a Ana é 900 000 001"[..^1]
                && mensagens.Take(de).All(m => m.SelectionLength == 0)
                && mensagens.Skip(de + 1).Take(ate - de - 1).All(m => m.SelectedText == m.Text);
            Verificar("assistente: arrastar dentro de uma mensagem fica com o Windows", !Arrastar(de, 0, de, 3));
            Verificar("assistente: arrastar para baixo marca várias mensagens, da letra onde começou à letra onde parou",
                ate > de + 1 && Arrastar(de, 4, ate, 18) && Marcado());
            Verificar("assistente: arrastar para cima marca o mesmo", Arrastar(ate, 18, de, 4) && Marcado());
            Verificar("assistente: voltar atrás com o rato desmarca as outras mensagens",
                assistente.ExtendSelection(mensagens[ate].TranslatePoint(Letra(ate, 2), conversa))
                && mensagens[ate].SelectedText == "Ana é 900 000 00" && mensagens.Take(ate).All(m => m.SelectionLength == 0));
            Arrastar(de, 4, ate, 18);
            assistente.ExtendSelection(new Point(0, conversa.ActualHeight + 50));
            var marcado = assistente.SelectedTalk();
            Verificar("assistente: o que se marca copia-se por ordem, sem a morada, telefones nem códigos",
                marcado.StartsWith("qqq" + Environment.NewLine, StringComparison.Ordinal) && marcado.Contains(L10n.T("agent.confirm.owner"))
                && marcado.Contains(L10n.T("assistant.talk.private")) && !marcado.Contains("Exemplo")
                && marcado.Contains(L10n.T("assistant.talk.phone")) && !marcado.Contains("900 000 001") && !marcado.Contains('\u00A0'));
            mensagens[de].RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.LostMouseCaptureEvent });
            Verificar("assistente: depois de largar o rato, mexê-lo não muda o que ficou marcado",
                !assistente.ExtendSelection(mensagens[ate].TranslatePoint(Letra(ate, 2), conversa)) && assistente.SelectedTalk() == marcado);
            mensagens[ate].RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });
            Verificar("assistente: carregar outra vez desmarca todas as mensagens", mensagens.All(m => m.SelectionLength == 0));
            assistente.SetAgentWorking(true);
            assistente.ShowProgress(L10n.F("agent.system.install.percent", 43), 43);
            Respirar();
            ProgressBar Barra() => Descendentes<ProgressBar>(conversa).Single();
            Verificar("assistente: agente, o progresso mostra a percentagem e a barra",
                Descendentes<TextBlock>(conversa).Any(t => t.Text.Contains("43")) && Barra() is { Value: 43, IsIndeterminate: false });
            assistente.ShowProgress(L10n.T("agent.system.checking"));
            Respirar();
            Verificar("assistente: agente, sem percentagem medida não se inventa uma", Barra().IsIndeterminate);
            typeof(OficinaDiag.Components.AssistantPanel).GetField("_stepStart", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(assistente, Environment.TickCount64 - 115_000);
            assistente.CanStop = false;
            Respirar();
            Verificar("assistente: agente, um passo demorado mostra há quanto tempo dura",
                Descendentes<TextBlock>(conversa).Any(t => t.IsVisible && t.Text.StartsWith("1:5", StringComparison.Ordinal)));
            Respirar();
            Verificar("assistente: agente, enquanto se grava no telemóvel não há botão para parar",
                !Descendentes<Button>(conversa).Any(b => b.Content as string == L10n.T("agent.stop")));
            assistente.CanStop = assistente.Waiting = true;
            Respirar();
            Verificar("assistente: agente, à espera que o telemóvel arranque pode deixar-se de esperar",
                Descendentes<Button>(conversa).Any(b => b.IsVisible && b.Content as string == L10n.T("agent.stop.waiting")));
            assistente.Waiting = false;
            assistente.ShowProgress(null);
            Respirar();
            Verificar("assistente: agente, acabado o passo a barra sai", !Descendentes<ProgressBar>(conversa).Any());
            var parou = false;
            assistente.StopRequested += (_, _) => parou = true;
            Clicar(Descendentes<Button>(conversa).First(b => b.Content as string == L10n.T("agent.stop")));
            assistente.EndAgent();
            Respirar();
            Verificar("assistente: agente, Parar está sempre à mão e no fim a caixa volta a abrir", parou && caixa.IsEnabled);

            Ux6Invoke(larga, "ShowInstall");
            var instalar = (InstallView)larga.FindName("InstallScreen");
            instalar.SetAccess(true);
            Respirar();
            var linhas = conversa.Children.Count;
            Clicar((Button)instalar.FindName("InstallButton"));
            Respirar();
            Verificar("assistente: agente, o botão Instalar faz o pedido na conversa e não abre o fluxo antigo",
                assistente.IsVisible && conversa.Children.Count == linhas + 2
                && Le(L10n.T("agent.install.ask"))
                && ((ContentControl)instalar.FindName("FlowHost")).Content is null);

            // Sem telemóvel ligado: atualizar pede o cabo e nunca abre a instalação com código.
            caixa.Text = "atualiza a Coruja";
            Clicar((Button)assistente.FindName("SendButton"));
            Respirar();
            Verificar("assistente: atualizar a Coruja não pede código nem licença",
                Le("atualiza a Coruja") && !Le(L10n.T("agent.voucher")) && caixa.IsEnabled);
            OficinaDiag.Cloud.ChristmasOffer.Override = false;

            larga.Width = 1000;
            larga.UpdateLayout();
            Respirar();
            Verificar("assistente: ao estreitar a janela recolhe e o cabeçalho passa a abri-lo",
                assistente.Visibility != Visibility.Visible && cabecalho.AssistantAvailable);
        }
        finally { Fechar(larga); }

        var estreita = Janela(700, 480);
        try
        {
            var assistente = (AssistantPanel)estreita.FindName("AssistantScreen");
            var cabecalho = (AppHeader)estreita.FindName("RedesignHeader");
            Clicar((Button)cabecalho.FindName("AssistantButton"));
            Respirar();
            Verificar("assistente: na janela mínima abre por cima e pode fechar-se",
                assistente.Visibility == Visibility.Visible && assistente.ShowClose
                && assistente.ActualWidth <= estreita.ActualWidth);
            Clicar((Button)assistente.FindName("CloseButton"));
            Respirar();
            Verificar("assistente: fechar devolve o diagnóstico",
                assistente.Visibility != Visibility.Visible
                && ((FrameworkElement)estreita.FindName("AssistantScrim")).Visibility != Visibility.Visible);

            var perfis = (ComboBox)cabecalho.FindName("ProfileList");
            Verificar("cabeçalho: na janela mínima os três perfis continuam acessíveis",
                perfis.Visibility == Visibility.Visible && perfis.Items.Count == 3 && perfis.SelectedIndex == 1);
        }
        finally { Fechar(estreita); }
    }

    /// <summary>Leitura fictícia completa, nos formatos que o coletor Android devolve.</summary>
    private static DeviceReport RelatorioCompleto()
    {
        var r = RelatorioAtual();
        r.Set("battery.level", "info", "82%");
        r.Set("battery.cycles", "info", "412", "ciclos de carga");
        r.Set("battery.temperature", "pass", "31.4 °C");
        r.Set("battery.voltage", "info", "4.11 V");
        r.Set("storage", "info", "42% usado");
        r.Set("perf.thermal", "warn", "SoC pico 62°C, célula pico 44°C", "acima do esperado em esforço");
        r.Set("device.wifi", "info", "02:00:00:00:00:01");
        r.Set("device.bluetooth", "info", "02:00:00:00:00:02");
        r.Set("test.screen", "pass", "sem manchas nem linhas", "cores confirmadas");
        r.Set("memory", "info", "7.4 GB RAM");
        r.Set("sensors", "info", "18 detetados");
        r.Set("sensor.speaker", "pass", "sim", "som ouvido");
        r.Set("sensor.vibrate", "pass", "sim", "vibração sentida");
        r.Set("device.sim", "info", "READY", "operadora: Operadora Exemplo");
        r.Set("security.accounts", "warn", "1 conta", "conta Google ativa");
        r.Set("security.bootloader", "pass", "locked");
        r.Set("os.version", "info", "Android 14", "SDK 34, patch 2024-09-01");
        r.Set("logs.crashes", "info", "falhas de aplicações: 2; bloqueios de aplicações (ANR): 0; falhas de sistema: 0");
        r.Set("identity.imei", "info", "000000000000004");
        return r;
    }

    private static DeviceReport RelatorioComFalhas()
    {
        var r = new DeviceReport
        {
            Platform = "android",
            Device =
            {
                Brand = "samsung", Model = "SM-A105FN", MarketingName = "Galaxy A10",
                Os = "Android", OsVersion = "11", Serial = "EXEMPLO0011",
            },
        };
        r.Set("identity.model", "info", "Samsung Galaxy A10", "código: SM-A105FN");
        r.Set("battery.level", "info", "100%");
        r.Set("battery.cycles", "warn", "837", "acima de ~800 ciclos a degradação é esperada");
        r.Set("battery.temperature", "info", "23.3 °C");
        r.Set("storage", "info", "38% usado");
        r.Set("memory", "info", "1.7 GB RAM");
        r.Set("sensors", "info", "8 detetados",
            "1 LIS2DS Accelerometer; 8 GP2AP110S Proximity; 65560 TC35XXK Grip Sensor; 17 LIS2DS Significant Motion Detector; 22 LIS2DS Tilt Detector; 65604 Camera Light Sensor; 27 Screen Orientation Sensor; 65559 Motion Sensor");
        r.Set("security.accounts", "skipped", "contas não detetáveis");
        r.Set("logs.crashes", "warn", DeviceValueText.CrashCountsText(0, 0, 873),
            $"falhas repetidas de componentes de sistema, {(new CrashSource("nfc", 384, 384) { MinutesSinceLast = 5 }).Detail}");
        return r;
    }

    private static DeviceReport RelatorioAtual()
    {
        var r = new DeviceReport
        {
            Platform = "android",
            Device =
            {
                Brand = "Samsung", Model = "SM-G991B", MarketingName = "Galaxy S21",
                Os = "Android", OsVersion = "14", Serial = "3B1F0A2C9D",
            },
        };
        r.Set("battery.capacity", "pass", "87%", "capacidade estimada");
        r.Set("battery.serial", "pass", "0x9c3a", "série da célula");
        r.Set("power.charge", "pass", "sim", "porta e cabo a carregar");
        r.Set("perf.thermal", "warn", "41,2 °C", "acima do esperado em repouso");
        r.Set("test.touch", "fail", "zona sem resposta", "canto inferior direito não responde ao toque");
        r.Set("checklist.sim_tray", "skipped", "não testado", "gaveta SIM");
        r.Set("device.wifi", "pass", "sim", "Wi-Fi responde");
        r.Set("device.bluetooth", "pass", "sim", "Bluetooth responde");
        r.Set("storage", "info", "74 GB livres de 128 GB", "espaço livre");
        return r;
    }

    /// <summary>Telemóvel de gaveta com Android 8.1 — nem SDK chega ao mínimo da Coruja.</summary>
    private static DeviceReport RelatorioAndroidVelho()
    {
        var r = RelatorioAtual();
        r.Device.Model = "GT-I9505";
        r.Device.MarketingName = "Galaxy S4";
        r.Device.OsVersion = "8.1.0";
        r.Set("os.version", "info", "Android 8.1.0", "SDK 27, patch 2018-08-05");
        return r;
    }

    /// <summary>Scan de entrada fictício para o Entregar: o defeito existia mesmo antes da reparação.</summary>
    private static DeviceReport RelatorioEntradaDgux3()
    {
        var r = new DeviceReport
        {
            Platform = "android",
            CollectedAt = DateTimeOffset.UtcNow.AddHours(-6),
            Device =
            {
                Brand = "Samsung", Model = "SM-G991B", MarketingName = "Galaxy S21",
                Os = "Android", OsVersion = "14", Serial = "3B1F0A2C9D",
            },
        };
        r.Set("test.touch", "fail", "2 pontos sem resposta", "canto inferior direito não respondia ao toque");
        r.Set("perf.thermal", "warn", "41,2 °C", "quente em repouso");
        r.Set("battery.capacity", "pass", "94%", "capacidade estimada");
        return r;
    }

    /// <summary>Scan novo fictício para o Entregar: a mesma unidade, depois da reparação.</summary>
    private static DeviceReport RelatorioEntregaAtual()
    {
        var r = RelatorioAtual();
        r.Set("test.touch", "pass", "sem defeitos", "ecrã novo responde em toda a área");
        r.Set("test.screen", "pass", "sem defeitos", "sem manchas nem linhas visíveis");
        r.Set("perf.thermal", "pass", "34,0 °C", "em repouso");
        r.Set("battery.capacity", "pass", "94%", "capacidade estimada");
        return r;
    }

    private static DeviceReport RelatorioAnterior()
    {
        var r = new DeviceReport
        {
            Platform = "android",
            CollectedAt = DateTimeOffset.UtcNow.AddDays(-21),
            Device = { Brand = "Google", Model = "Pixel 8", Serial = "3B1F0A2C9D" },
        };
        r.Set("battery.capacity", "warn", "78%", "capacidade estimada");
        r.Set("battery.serial", "pass", "0x11b4", "série da célula");
        r.Set("perf.thermal", "pass", "36,0 °C", "em repouso");
        r.Set("checklist.sim_tray", "skipped", "não testado", "gaveta SIM");
        return r;
    }

    /// <summary>
    /// As ações nomeadas estão inteiras dentro do cliente? É o que prova que
    /// num ecrã baixo os botões não ficam meio cortados.
    /// </summary>
    private static void VerificarAcoes(Window janela, FrameworkElement raiz, string rotulo,
        double? workArea, string[] nomes)
    {
        if (workArea is { } limite)
            Verificar($"{rotulo}: cabe em {limite:0} DIP (janela {janela.ActualHeight:0})",
                janela.ActualHeight <= limite + 0.5);

        foreach (var nome in nomes)
        {
            if (janela.FindName(nome) is not FrameworkElement botao)
            {
                Verificar($"{rotulo}: {nome} existe", false);
                continue;
            }
            Rect r;
            try
            {
                r = botao.TransformToAncestor(raiz).TransformBounds(
                    new Rect(0, 0, botao.ActualWidth, botao.ActualHeight));
            }
            catch
            {
                Verificar($"{rotulo}: {nome} ligado à árvore", false);
                continue;
            }
            Verificar($"{rotulo}: {nome} inteiro (topo {r.Top:0}, base {r.Bottom:0} de {raiz.ActualHeight:0})",
                botao.IsVisible && r.Top >= -0.5 && r.Bottom <= raiz.ActualHeight + 0.5);
        }
    }

    /// <summary>
    /// Mostra a janela fora do ecrã, mede/arranja o conteúdo e grava o PNG.
    /// `Show()` é best-effort: serve para os templates assentarem e para tentar
    /// o foco; se o ambiente não o permitir, mede-se o conteúdo à mão.
    /// </summary>
    /// <summary>Encolhe o ScrollViewer para provar que a barra aparece.</summary>
    private static void LimitarScroll(Window janela) => LimitarScrollA(360)(janela);

    /// <summary>
    /// O mesmo com um limite à escolha. Com as ações fora do scroll, 360 já não
    /// aperta os campos das Opções (~342) — para os apertar é preciso menos.
    /// </summary>
    private static Action<Window> LimitarScrollA(double max) => janela =>
    {
        if (Primeiro<ScrollViewer>(janela) is { } sv) sv.MaxHeight = max;
    };

    private static void Capturar(Func<Window> criar, string ficheiro, double largura, double altura,
        Action<Window>? ajustar = null, double? workArea = null, string[]? acoes = null,
        bool fundoDoTema = true, OficinaDiag.Ui.AreaEcra? areaEcra = null)
    {
        Window? janela = null;
        var areaAnterior = OficinaDiag.Ui.WindowFit.AreaForcada;
        if (areaEcra is { } area) OficinaDiag.Ui.WindowFit.AreaForcada = area;
        try
        {
            janela = criar();
            // As capturas pedem o tamanho à mão: não são a primeira abertura
            // do utilizador e não podem herdar/gravar a memória da janela.
            if (janela is MainWindow main)
                typeof(MainWindow).GetProperty("GerirCaixaDaJanela", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(main, false);
            janela.WindowStartupLocation = WindowStartupLocation.Manual;
            janela.ShowInTaskbar = false;
            janela.Left = -20_000;
            janela.Top = -20_000;
            janela.Width = largura;
            janela.Height = altura;
            // Work area simulada *antes* do Show: a janela já nasce limitada.
            // Depois do Show isto só recortava a imagem (o layout não refazia
            // até chegar o WM_SIZE). O clamp da app é Min(), por isso respeita
            // um limite mais apertado do que a work area real.
            if (workArea is { } limite) janela.MaxHeight = limite;

            var mostrou = true;
            try { janela.Show(); }
            catch (Exception ex)
            {
                mostrou = false;
                Console.WriteLine($"  show indisponível ({ex.GetType().Name}) — a medir sem mostrar");
            }

            // Raiz do cliente da janela, não o Content: o Content tem Margin 20
            // e ao renderizá-lo só o offset dele se perdia, o que fazia os
            // botões de baixo parecerem cortados. O primeiro filho visual é a
            // área do cliente, já com as margens dentro.
            if (VisualTreeHelper.GetChildrenCount(janela) == 0) return;
            if (VisualTreeHelper.GetChild(janela, 0) is not FrameworkElement raiz) return;
            // Nada de redimensionar depois do Show: o WPF só refaz o layout
            // quando processa o WM_SIZE, por isso o conteúdo ficava arrumado
            // para o tamanho antigo e a imagem saía cortada em baixo (foi o
            // que fez o APLICAR parecer quebrado duas vezes).
            ajustar?.Invoke(janela);
            raiz.UpdateLayout();
            Respirar();

            if (acoes is { Length: > 0 })
                VerificarAcoes(janela, raiz, Path.GetFileNameWithoutExtension(ficheiro), workArea, acoes);

            var foco = mostrou ? TentarFoco(janela) : "não";
            // O tamanho pedido é o esperado; com work area simulada, o `clamp`
            // da app (`Min`) pode encolher a janela, e esse é o esperado.
            var (w, h) = Gravar(raiz, ficheiro, largura,
                workArea is { } teto ? Math.Min(altura, teto) : altura,
                fundoDoTema: fundoDoTema);
            // Diagnóstico: se o fundo de um descendente passar da altura do
            // conteúdo *e ele não estiver dentro de uma área rolável*, é a app
            // que arruma fora da janela — defeito. O que fica atrás de um
            // ScrollViewer com scroll não conta: chega-se lá a rolar.
            double fundo = 0, fora = 0;
            var rolavel = 0;
            foreach (var e in Descendentes<FrameworkElement>(raiz))
            {
                try
                {
                    var p = e.TransformToAncestor(raiz).Transform(new Point(0, e.ActualHeight));
                    fundo = Math.Max(fundo, p.Y);
                    if (p.Y <= raiz.ActualHeight + 1) continue;
                    if (DentroDeAreaRolavel(e, raiz)) rolavel++;
                    else fora = Math.Max(fora, p.Y);
                }
                catch { /* ainda não ligado à árvore */ }
            }
            var onde = fora > raiz.ActualHeight + 1 ? "FORA DA JANELA"
                     : rolavel > 0 ? "resto rolável" : "";
            Console.WriteLine($"  {Path.GetFileName(ficheiro),-26} {w}x{h}  " +
                              $"janela {janela.ActualHeight:0} foco: {foco}  fundo {fundo:0} {onde}");
        }
        catch (Exception ex)
        {
            // Uma janela que não abre não pode derrubar as outras capturas.
            Console.WriteLine($"  {Path.GetFileName(ficheiro),-26} FALHOU: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            OficinaDiag.Ui.WindowFit.AreaForcada = areaAnterior;
            try { janela?.Close(); } catch { }
        }
    }

    /// <summary>O elemento está dentro de um ScrollViewer que efetivamente rola?</summary>
    private static bool DentroDeAreaRolavel(DependencyObject elemento, FrameworkElement raiz)
    {
        for (var atual = VisualTreeHelper.GetParent(elemento); atual is not null && atual != raiz;
             atual = VisualTreeHelper.GetParent(atual))
        {
            if (atual is ScrollViewer { ScrollableHeight: > 0.5 }) return true;
        }
        return false;
    }

    /// <summary>Retângulo opaco com o fundo do tema atual.</summary>
    private static DrawingVisual Fundo(int w, int h)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawRectangle(
                Application.Current.TryFindResource("BgBrush") as Brush ?? Brushes.Black,
                null, new Rect(0, 0, w, h));
        return visual;
    }

    /// <summary>Põe o foco no primeiro botão e diz se ele ficou com foco de teclado.</summary>
    private static string TentarFoco(Window janela)
    {
        try
        {
            janela.Activate();
            var botao = Primeiro<Button>(janela);
            if (botao is null) return "sem botões";
            botao.Focus();
            Respirar();
            return botao.IsKeyboardFocused ? "sim" : "não";
        }
        catch { return "não"; }
    }

    private static IEnumerable<T> Descendentes<T>(DependencyObject raiz) where T : DependencyObject
    {
        var n = VisualTreeHelper.GetChildrenCount(raiz);
        for (var i = 0; i < n; i++)
        {
            var filho = VisualTreeHelper.GetChild(raiz, i);
            if (filho is T t) yield return t;
            foreach (var neto in Descendentes<T>(filho)) yield return neto;
        }
    }

    private static T? Primeiro<T>(DependencyObject raiz) where T : DependencyObject
    {
        if (raiz is T encontrado) return encontrado;
        var n = VisualTreeHelper.GetChildrenCount(raiz);
        for (var i = 0; i < n; i++)
            if (Primeiro<T>(VisualTreeHelper.GetChild(raiz, i)) is { } filho)
                return filho;
        return null;
    }

    /// <summary>Deixa o dispatcher esvaziar a fila (layout, templates, bindings).</summary>
    private static void Respirar()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
