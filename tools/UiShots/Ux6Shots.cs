using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OficinaDiag;
using OficinaDiag.Devices;
using OficinaDiag.History;
using OficinaDiag.Install;
using OficinaDiag.Recipes;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Presentation;
using OficinaDiag.Profiles;
using OficinaDiag.Recipes.Ui;
using OficinaDiag.Views;

namespace UiShots;

internal static partial class Program
{
    // Contrato mínimo de apresentação. A única ação é uma leitura no executor falso.
    private const string ManifestoUx6Coruja = """
    {
      "schemaVersion": 1, "id": "test.uishots.ux6.coruja", "version": "1.0.0",
      "product": "coruja", "platforms": ["android"], "profiles": [],
      "inputs": [
        { "id": "importar_config", "type": "boolean", "required": true, "default": "false", "label": "coruja.input.config.enabled" },
        { "id": "config_dir", "type": "file", "required": false, "label": "coruja.input.config.dir" },
        { "id": "limpeza", "type": "boolean", "required": true, "default": "true", "label": "coruja.input.cleanup" },
        { "id": "nuvem_ativar", "type": "boolean", "required": true, "default": "false", "label": "coruja.input.cloud.enabled" },
        { "id": "nuvem_url", "type": "text", "required": false, "label": "coruja.input.cloud.url" },
        { "id": "nuvem_key", "type": "text", "required": false, "label": "coruja.input.cloud.key", "sensitive": true },
        { "id": "nuvem_elder", "type": "text", "required": false, "label": "coruja.input.cloud.elder" }
      ],
      "prechecks": [],
      "steps": [
        { "action": "android.getprop", "params": { "property": "ro.build.version.release" },
          "label": "coruja.step.install", "onFail": "stop", "timeoutMs": 8000 }
      ],
      "title": "coruja.recipe.title", "summary": "coruja.recipe.summary", "estimatedSeconds": 600
    }
    """;

    private static RecipeRunWindow NovaJanelaUx6Coruja()
    {
        var aparelho = new AparelhoReceita();
        var journal = JournalNovo();
        var exec = aparelho.Exec;
        var engine = new RecipeEngine(exec, licenseGate: new GateCorujaCaptura(), journal: journal);
        return new RecipeRunWindow(RecipeLoader.Load(ManifestoUx6Coruja), engine, journal, new RecipeRunRequest
        {
            TargetSerial = SerialReceita, Model = "Samsung Galaxy S21", Platform = RecipePlatform.Android,
        }, execFactory: () => exec, profile: UserProfile.Balcao, supportSender: _ => Task.FromResult(true));
    }

    private static void Ux6Avancar(object janela)
    {
        var botao = (Button)((Window)janela).FindName("PrimaryBtn");
        OnClickDeBotao.Invoke(botao, null);
    }
    private static object? Ux6Invoke(object target, string method, params object?[] args) =>
        (target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
         ?? throw new MissingMethodException(target.GetType().Name, method)).Invoke(target, args);

    private static void Ux6Flow(Window main, object dialog)
    {
        MostrarRedesign(main, "ShowInstall", "ux6-fluxo");
        var install = main.FindName("InstallScreen") ?? throw new InvalidOperationException("Instalar indisponível.");
        Action<FrameworkElement> show = content => Ux6Invoke(install, "ShowFlow", content);
        if (dialog is RecipeRunWindow)
            _ = Ux6Invoke(dialog, "ShowEmbeddedAsync", show, null);
        else
            _ = Ux6Invoke(dialog, "ShowEmbeddedAsync", show);
    }

    private static void Ux6AcoesVisiveis(Window main, string nome, params string[] nomes)
    {
        main.UpdateLayout();
        var elementos = Descendentes<FrameworkElement>(main).ToList();
        foreach (var nomeElemento in nomes)
        {
            var elemento = elementos.FirstOrDefault(e => e.Name == nomeElemento && e.IsVisible);
            var visivel = elemento is { ActualWidth: > 0, ActualHeight: > 0 };
            try
            {
                if (visivel && elemento is not null)
                {
                    var rect = new Rect(0, 0, elemento.ActualWidth, elemento.ActualHeight);
                    var bounds = elemento.TransformToAncestor(main).TransformBounds(rect);
                    visivel = bounds.Left >= -1 && bounds.Top >= -1
                        && bounds.Right <= main.ActualWidth + 1 && bounds.Bottom <= main.ActualHeight + 1;
                    for (DependencyObject? p = VisualTreeHelper.GetParent(elemento);
                         visivel && p is not null && p != main; p = VisualTreeHelper.GetParent(p))
                    {
                        if (p is not ScrollContentPresenter viewport) continue;
                        var relativo = elemento.TransformToAncestor(viewport).TransformBounds(rect);
                        visivel = relativo.Left >= -1 && relativo.Top >= -1
                            && relativo.Right <= viewport.ActualWidth + 1
                            && relativo.Bottom <= viewport.ActualHeight + 1;
                    }
                }
            }
            catch (InvalidOperationException) { visivel = false; }
            Verificar($"{nome}: {nomeElemento} visível", visivel);
        }
    }
    // A matriz mantém os nomes entre a referência inicial e a revisão do design.
    private static void CapturasUx6(string destino, string tema, DeviceReport relatorio,
        ScanHistory historico, DeviceReport entrega)
    {
        foreach (var (largura, altura) in new[] { (960, 640), (1366, 768) })
        {
            string Ficheiro(string estado) =>
                Path.Combine(destino, $"ux6-{estado}-{tema}-{largura}.png");

            void Principal(string estado, Func<Window> criar, Action<Window>? ajustar = null)
            {
                Capturar(criar, Ficheiro(estado), largura, altura, ajustar: w =>
                {
                    ajustar?.Invoke(w);
                    string[] essenciais = estado switch
                    {
                        "leitura-ainda" => ["ScanSkipButton"],
                        "leitura-erro" => ["ScanRetryButton", "ScanErrorSkipButton"],
                        "usb-pronto" => ["ConnectionLine", "ScanButton"],
                        "usb-autorizacao" => ["ConnectionLine", "ConnectionHelp"],
                        "usb-troca" => ["SessionCommand", "SessionHeading"],
                        "usb-retoma" => ["SessionCommand"],
                        "estado" => ["RescanButton"],
                        "resolver" => ["ApplyButton"],
                        "entregar" => ["DeliverButton"],
                        "instalar-apresentacao" => ["InstallButton"],
                        "instalar-sem-acesso" => ["VoucherBox", "ApplyVoucherButton"],
                        "instalar-fase4" => ["PrimaryBtn"],
                        "definicoes" => ["SaveBtn"],
                        _ => []
                    };
                    Ux6AcoesVisiveis(w, $"ux6-{estado}-{tema}-{largura}", essenciais);
                },
                    areaEcra: new OficinaDiag.Ui.AreaEcra(0, 0, largura, altura));
            }

            var leitura = ScanProgressoCenario(erro: false);
            var inicio = leitura with
            {
                Steps = leitura.Steps.Select((s, i) => s with
                {
                    State = i == 0 ? ScanStepVisualState.Running : ScanStepVisualState.Pending
                }).ToArray(),
                CurrentStepId = "identity", SubphaseKey = null,
                BytesReceived = null, BytesEstimated = null,
                Elapsed = TimeSpan.FromSeconds(2), Percent = null
            };
            var silenciosa = leitura with
            {
                StillWorking = true, SubphaseKey = "still", Percent = null,
                BytesReceived = null, BytesEstimated = null,
                Elapsed = TimeSpan.FromMinutes(4), ExceededEstimate = true
            };

            Principal("leitura-inicio", () => ComScanProgress(new MainWindow(), inicio));
            Principal("leitura-progresso", () => ComScanProgress(new MainWindow(), leitura));
            Principal("leitura-ainda", () => ComScanProgress(new MainWindow(), silenciosa));
            Principal("leitura-erro", () => ComScanProgress(new MainWindow(), ScanProgressoCenario(erro: true)));
            Principal("leitura-consentimento", () => ComScanProgress(new MainWindow(), inicio), w =>
                _ = Ux6Invoke(w, "OpenScanConsent"));

            Principal("estado", () => ComRelatorio(new MainWindow(), relatorio));
            var phone = new DetectedDevice(DeviceKind.Android, "TESTDEVICE1729", "Samsung Galaxy S21");
            Principal("usb-pronto", () => new MainWindow(), w =>
            {
                ChamarMainWindow((MainWindow)w, "AttachDevice", phone);
                var home = (HomeView)w.FindName("HomeScreen");
                Verificar("ligação: o Início identifica o aparelho pronto e dispensa o guia",
                    ((TextBlock)home.FindName("TitleText")).Text == phone.Label
                    && ((TextBlock)home.FindName("ConnectionText")).Text.Contains("…1729")
                    && !((FrameworkElement)home.FindName("StepsPanel")).IsVisible);
            });
            Principal("usb-autorizacao", () => new MainWindow(), w =>
            {
                var main = (MainWindow)w;
                ChamarMainWindow(main, "AttachDevice", phone);
                using (var watch = (IDisposable)Ux6Invoke(main, "WatchScanRecovery", phone.Id)!)
                {
                    Ux6Invoke(main, "BeginBusy", L10n.T("busy.scan"), true);
                    var cts = (CancellationTokenSource)typeof(MainWindow)
                        .GetField("_opCts", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
                    ChamarMainWindow(main, "AttachDevice", phone with { State = "unauthorized", Id = phone.Id + "!" });
                    ChamarMainWindow(main, "DetachDevice", phone);
                    Verificar("ligação: revogar a depuração no mesmo aparelho interrompe a leitura",
                        cts.IsCancellationRequested);
                    Ux6Invoke(main, "EndBusy");
                }
                var home = (HomeView)w.FindName("HomeScreen");
                Verificar("ligação: antes da autorização não oferece a leitura",
                    !((Button)home.FindName("ScanButton")).IsVisible
                    && ((TextBlock)home.FindName("SubtitleText")).Text == L10n.T("connection.unlock"));
            });
            Principal("usb-troca", () =>
            {
                var w = ComRelatorio(new MainWindow(), relatorio);
                Definir(w, "_reportDeviceId", "TESTDEVICE4608");
                return w;
            }, w =>
            {
                ChamarMainWindow((MainWindow)w, "AttachDevice", phone);
                var text = ((TextBlock)w.FindName("SessionText")).Text;
                var state = (StateView)w.FindName("StateScreen");
                Verificar("ligação: dois aparelhos iguais são distinguíveis sem expor o identificador",
                    text.Contains("…1729") && text.Contains("…4608") && !text.Contains("TESTDEVICE")
                    && !((Button)state.FindName("RescanButton")).IsEnabled
                    && ((Button)state.FindName("NextButton")).Tag is null);
            });
            Principal("usb-retoma", () => new MainWindow(), w =>
            {
                var main = (MainWindow)w;
                ChamarMainWindow(main, "AttachDevice", phone);
                Definir(main, "_scanConsentOpen", true);
                var consent = (Task<bool>)Ux6Invoke(main, "OpenScanConsent")!;
                using (var watch = (IDisposable)Ux6Invoke(main, "WatchScanRecovery", phone.Id)!)
                    ChamarMainWindow(main, "DetachDevice", phone);
                Definir(main, "_scanConsentOpen", false);
                Verificar("ligação: retirar o cabo fecha o consentimento sem o conceder",
                    consent.IsCompletedSuccessfully && !consent.Result);
                Verificar("ligação: a interrupção explica como voltar a ligar",
                    ((TextBlock)main.FindName("SessionText")).Text == L10n.T("connection.reconnect")
                    && ((FrameworkElement)main.FindName("SessionWarning")).Visibility == Visibility.Visible);
                ChamarMainWindow(main, "AttachDevice", phone);
                var home = (HomeView)main.FindName("HomeScreen");
                Verificar("ligação: o regresso do mesmo aparelho oferece uma só ação de retoma",
                    ((Button)main.FindName("SessionCommand")).Content as string == L10n.T("scan.retry")
                    && ((FrameworkElement)main.FindName("SessionWarning")).Visibility == Visibility.Collapsed
                    && !((Button)home.FindName("ScanButton")).IsVisible);
            });
            foreach (var (estado, metodo) in new[]
            {
                ("resolver", "ShowResolver"), ("entregar", "ShowDelivery"),
                ("instalar-apresentacao", "ShowInstall"), ("instalar-sem-acesso", "ShowInstall"),
                ("instalar-indisponivel", "ShowInstall"),
            })
            {
                var report = estado == "instalar-indisponivel" ? RelatorioAndroidVelho()
                    : estado == "entregar" ? entrega : relatorio;
                Principal(estado, () => ComRelatorio(ComHistorico(historico), report), w =>
                {
                    MostrarRedesign(w, metodo, $"ux6-{estado}-{tema}-{largura}");
                    if (metodo == "ShowInstall" && w.FindName("InstallScreen") is InstallView install)
                    {
                        install.SetAccess(estado == "instalar-apresentacao");
                        if (install.FindName("InstallButton") is Button botao)
                            Verificar($"ux6-{estado}-{tema}-{largura}: acesso ao botão instalar",
                                botao.IsEnabled == (estado == "instalar-apresentacao"));
                    }
                });
            }

            foreach (var fase in new[] { 1, 2, 3, 4 })
            {
                Principal($"instalar-fase{fase}", () => ComRelatorio(ComHistorico(historico), relatorio), w =>
                {
                    var janela = NovaJanelaUx6Coruja();
                    Ux6Flow(w, janela);
                    var vm = janela.ViewModel;
                    if (!VerificarERetorna($"ux6 fase {fase}: inputs prontos",
                            Esperar(() => vm.State == RecipeRunViewState.Inputs, 15000))) return;
                    var primary = (Button)janela.FindName("PrimaryBtn");
                    var back = (Button)janela.FindName("CorujaBackBtn");
                    int FaseAtual() => (int)typeof(RecipeRunWindow)
                        .GetField("_corujaPhase", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(janela)!;
                    if (!VerificarERetorna($"ux6 fase {fase}: avançar disponível",
                            Esperar(() => primary.IsEnabled, 15000))) return;
                    if (fase >= 2)
                    {
                        Ux6Avancar(janela);
                        Verificar($"ux6 fase {fase}: chegou à fase 2", Esperar(() => FaseAtual() == 2, 5000));
                    }
                    if (fase == 2)
                    {
                        OnClickDeBotao.Invoke(back, null);
                        Verificar($"ux6 fase {fase}: voltar à fase 1", Esperar(() => FaseAtual() == 1, 5000));
                        Ux6Avancar(janela);
                    }
                    if (fase >= 3)
                    {
                        Ux6Avancar(janela);
                        Verificar($"ux6 fase {fase}: chegou à fase 3", Esperar(() => FaseAtual() == 3, 5000));
                        vm.InputRows.First(r => r.Input.LabelKey == "coruja.input.cloud.enabled").BoolValue = true;
                        var codigo = (PasswordBox)janela.FindName("FamilyCodeBox");
                        var validacao = (TextBlock)janela.FindName("FamilyCodeValidation");
                        codigo.Password = "codigo-invalido";
                        w.UpdateLayout();
                        Verificar($"ux6 fase {fase}: código inválido rejeitado",
                            !CorujaFamilySetupCode.TryParse(vm.FamilySetupCode, out _));
                        Verificar($"ux6 fase {fase}: validação visível",
                            Esperar(() => validacao.IsVisible && !string.IsNullOrWhiteSpace(validacao.Text), 5000));
                        Verificar($"ux6 fase {fase}: avançar desativado com código inválido",
                            Esperar(() => !primary.IsEnabled, 5000));
                        if (fase == 4)
                        {
                            var valido = CorujaFamilySetupCode.Build(
                                "https://exemplo.invalid", "chave-de-demonstracao-sem-rede", "avo-maria");
                            codigo.Password = valido;
                            w.UpdateLayout();
                            if (!VerificarERetorna("ux6 fase 4: avançar ativo com código válido",
                                    Esperar(() => primary.IsEnabled, 15000))) return;
                            Ux6Avancar(janela);
                            Verificar($"ux6 fase {fase}: plano pronto para iniciar",
                                Esperar(() => FaseAtual() == 4 && vm.State == RecipeRunViewState.Plan && primary.IsEnabled, 15000));
                            OnClickDeBotao.Invoke(back, null);
                            if (!VerificarERetorna("ux6 fase 4: voltar à ligação",
                                    Esperar(() => FaseAtual() == 3 && primary.IsEnabled, 5000))) return;
                            Verificar("ux6 fase 4: código válido preservado",
                                codigo.Password == valido && vm.FamilySetupCode == valido && !validacao.IsVisible);
                            Ux6Avancar(janela);
                            Verificar("ux6 fase 4: avançar novamente para o plano",
                                Esperar(() => FaseAtual() == 4 && vm.State == RecipeRunViewState.Plan && primary.IsEnabled, 15000));
                        }
                    }
                });
            }
            Principal("instalar-erro", () => ComRelatorio(ComHistorico(historico), relatorio), w =>
                Ux6Flow(w, new InstallErrorDialog(
                    "Não foi possível concluir a instalação. Verifique a ligação ao telemóvel.",
                    "Falha de comunicação durante a leitura.", true, null, "")));
            Principal("falhas", () => ComRelatorio(ComHistorico(historico), relatorio),
                w => Ux6Flow(w, new CorujaTryNowDialog()));
            Principal("definicoes", () => ComRelatorio(new MainWindow(), relatorio), w =>
            {
                Ux6Invoke(w, "OpenSettings");
                w.UpdateLayout();
                if (largura != 960) return;
                var painel = typeof(MainWindow).GetField("_settingsPanel", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.GetValue(w);
                if (painel is null) return;
                Ux6Invoke(painel, "CancelPanel");
                var fechado = typeof(MainWindow).GetField("_settingsPanel", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.GetValue(w) is null;
                Verificar($"ux6-definicoes-{tema}: cancelar fecha painel", fechado);
                Ux6Invoke(w, "OpenSettings");
            });
        }
    }
}
