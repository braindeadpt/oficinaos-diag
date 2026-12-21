using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OficinaDiag;
using OficinaDiag.Cloud;
using OficinaDiag.Devices;
using OficinaDiag.Recipes;
using OficinaDiag.Recipes.Ui;
using OficinaDiag.Views;

namespace UiShots;

internal static partial class Program
{
    private const string ManifestoCorujaOpcoesLentas = """
    {
      "schemaVersion": 1, "id": "test.uishots.review.init", "version": "1.0.0",
      "product": "coruja", "platforms": ["android"], "profiles": [],
      "inputs": [
        {
          "id": "escolha", "type": "choice", "multiple": true, "required": false, "label": "maint.apps",
          "optionsFrom": { "action": "android.getprop", "params": { "property": "ro.build.version.release" } }
        }
      ],
      "prechecks": [],
      "steps": [
        { "action": "android.getprop", "params": { "property": "ro.build.version.release" },
          "label": "coruja.step.install", "onFail": "stop", "timeoutMs": 8000 }
      ],
      "title": "coruja.recipe.title", "summary": "coruja.recipe.summary", "estimatedSeconds": 60
    }
    """;

    private const string ManifestoCorujaAvancoLento = """
    {
      "schemaVersion": 1, "id": "test.uishots.review.advance", "version": "1.0.0",
      "product": "coruja", "platforms": ["android"], "profiles": [],
      "inputs": [
        { "id": "limpeza", "type": "boolean", "required": false, "default": "true", "label": "coruja.input.cleanup" }
      ],
      "prechecks": [
        { "action": "android.getprop", "params": { "property": "ro.build.version.release" },
          "label": "coruja.step.install" }
      ],
      "steps": [
        { "action": "android.getprop", "params": { "property": "ro.build.version.release" },
          "label": "coruja.step.install", "onFail": "stop", "timeoutMs": 8000 }
      ],
      "title": "coruja.recipe.title", "summary": "coruja.recipe.summary", "estimatedSeconds": 60
    }
    """;

    private const string ManifestoCorujaPassword = """
    {
      "schemaVersion": 1, "id": "test.uishots.review.password", "version": "1.0.0",
      "product": null, "platforms": ["android"], "profiles": [],
      "inputs": [
        { "id": "segredo", "type": "text", "required": false, "label": "maint.apps", "sensitive": true }
      ],
      "prechecks": [],
      "steps": [
        { "action": "android.getprop", "params": { "property": "ro.build.version.release" },
          "label": "coruja.step.install", "onFail": "stop", "timeoutMs": 8000 }
      ],
      "title": "coruja.recipe.title", "summary": "coruja.recipe.summary", "estimatedSeconds": 60
    }
    """;

    private static void ProvarLimpezasDaRevisao()
    {
        Console.WriteLine("== limpezas apontadas na revisão ==");
        ProvarFechoDoDonoDuranteConfirmacao();
        ProvarConfirmacaoDeResetLimpaPainel();
        ProvarConsentimentoScanLimpaErroDeMontagem();
        ProvarDefinicoesLimpamErroDeMontagem();
        ProvarDefinicoesFechamSeCancelamentoFalhar();
        ProvarErroEmbutidoLimpaEstado();
        ProvarFluxoPrincipalLimpaEmErroPrecoce();
        ProvarConfirmacaoDeParagemRepoeExecucaoEmErro();
        ProvarFechoPendenteDuranteRegisto();
        ProvarFechoPendenteNoExperimenteAgora();
        ProvarFechoPendenteNaInicializacaoCoruja();
        ProvarFechoPendenteNoAvancoCoruja();
        ProvarEnterNumaPasswordBoxActivaPrimario();
    }

    private static void ProvarFechoDoDonoDuranteConfirmacao()
    {
        var janela = new MainWindow();
        Abrir(janela);
        try
        {
            var confirmacao = (Task<bool>)Ux6Invoke(janela, "ConfirmCorujaAsync",
                "Parar a instalação?", "A instalação está a correr.", false)!;
            Respirar();
            Verificar("revisão: confirmação bloqueante montou no fluxo",
                InstallFlow(janela)?.Content is not null);

            var pedido = (Task)Ux6Invoke(janela, "RequestCorujaOwnerCloseAsync")!;
            Respirar();
            Verificar("revisão: X durante confirmação bloqueante aguarda a resposta",
                !pedido.IsCompleted);

            var botoes = BotoesDoFluxo(janela);
            Verificar("revisão: confirmação bloqueante tem as duas respostas", botoes.Count == 2);
            if (botoes.Count == 2) Clicar(botoes[0]);
            Verificar("revisão: resposta Não conclui a confirmação",
                Esperar(() => Terminou(confirmacao), 5000)
                && confirmacao.IsCompletedSuccessfully && confirmacao.Result == false);
            Verificar("revisão: resposta Não cancela o fecho pendente",
                Esperar(() => Terminou(pedido), 5000)
                && Campo("_corujaOwnerClosePending", janela) is false);
            Verificar("revisão: confirmação bloqueante repõe o pedido de fecho",
                Esperar(() => Campo("_corujaCloseRequest", janela) is null, 5000));

            var confirmacaoSim = (Task<bool>)Ux6Invoke(janela, "ConfirmCorujaAsync",
                "Parar a instalação?", "A instalação está a correr.", false)!;
            Respirar();
            var pedidoSim = (Task)Ux6Invoke(janela, "RequestCorujaOwnerCloseAsync")!;
            Respirar();
            var botoesSim = BotoesDoFluxo(janela);
            if (botoesSim.Count == 2) Clicar(botoesSim[1]);
            Verificar("revisão: resposta Sim conclui a confirmação",
                Esperar(() => Terminou(confirmacaoSim), 5000)
                && confirmacaoSim.IsCompletedSuccessfully && confirmacaoSim.Result);
            Verificar("revisão: resposta Sim mantém o fecho pendente",
                Esperar(() => Terminou(pedidoSim), 5000)
                && Campo("_corujaOwnerClosePending", janela) is true);
        }
        finally
        {
            Definir(janela, "_corujaOwnerClosePending", false);
            Fechar(janela);
        }
    }

    private static void ProvarConfirmacaoDeResetLimpaPainel()
    {
        var janela = new MainWindow();
        Abrir(janela);
        try
        {
            var confirmacao = (Task<bool>)Ux6Invoke(janela, "ConfirmCorujaResetAsync", "Repor o aparelho de teste?")!;
            Respirar();
            var botoes = BotoesDoFluxo(janela);
            Verificar("revisão: confirmação de reset tem as duas respostas", botoes.Count == 2);
            if (botoes.Count == 2) Clicar(botoes[1]);
            Verificar("revisão: Sim na reposição de fábrica chega ao fluxo",
                Esperar(() => Terminou(confirmacao), 5000)
                && confirmacao.IsCompletedSuccessfully && confirmacao.Result);
            Verificar("revisão: confirmação de reset limpa o painel",
                InstallFlow(janela)?.Content is null);
            Verificar("revisão: confirmação de reset repõe os estados de fecho",
                Campo("_corujaCloseRequest", janela) is null
                && Campo("_corujaDismissOnTargetChange", janela) is false);
        }
        finally { Fechar(janela); }
    }

    private static void ProvarConsentimentoScanLimpaErroDeMontagem()
    {
        var janela = new MainWindow();
        try
        {
            var host = new ThrowingContentControl();
            Definir(janela, "ScanConsentHost", host);
            var falhou = false;
            try { Ux6Invoke(janela, "OpenScanConsent"); }
            catch (TargetInvocationException ex) { falhou = ex.InnerException is InvalidOperationException; }

            Verificar("revisão: falha injetada no consentimento do scan acontece", falhou);
            Verificar("revisão: consentimento do scan não fica registado em erro",
                Campo("_scanConsentPanel", janela) is null);
            Verificar("revisão: consentimento do scan limpa o overlay em erro",
                host.Content is null
                && (janela.FindName("ScanConsentOverlay") as FrameworkElement)?.Visibility == Visibility.Collapsed);
        }
        finally { Fechar(janela); }
    }

    private static void ProvarDefinicoesLimpamErroDeMontagem()
    {
        var janela = new MainWindow();
        try
        {
            var host = new ThrowingContentControl();
            Definir(janela, "SettingsHost", host);
            var falhou = false;
            try { Ux6Invoke(janela, "OpenSettings"); }
            catch (TargetInvocationException ex) { falhou = ex.InnerException is InvalidOperationException; }

            Verificar("revisão: falha injetada nas definições acontece", falhou);
            Verificar("revisão: painel de definições não fica registado em erro",
                Campo("_settingsPanel", janela) is null);
            Verificar("revisão: definições limpam o overlay em erro",
                host.Content is null
                && (janela.FindName("SettingsOverlay") as FrameworkElement)?.Visibility == Visibility.Collapsed);
        }
        finally { Fechar(janela); }
    }

    private static void ProvarDefinicoesFechamSeCancelamentoFalhar()
    {
        var owner = new Window();
        var dialog = new SettingsDialog(DiagConfig.Load());
        try
        {
            Ux6Invoke(dialog, "TakePanelContent", owner);
            var invoked = false;
            Action<bool> closed = _ => invoked = true;
            typeof(SettingsDialog).GetEvent("PanelClosed", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetAddMethod(nonPublic: true)!.Invoke(dialog, [closed]);
            var cts = (CancellationTokenSource)dialog.GetType()
                .GetField("_cts", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog)!;
            using var registration = cts.Token.Register(() =>
                throw new InvalidOperationException("cancelamento de teste"));

            var propagated = false;
            try { Ux6Invoke(dialog, "CancelPanel"); }
            catch (TargetInvocationException) { propagated = true; }

            Verificar("revisão: cancelamento falho das definições é propagado", propagated);
            Verificar("revisão: definições notificam o fecho mesmo se cancelar falhar", invoked);
        }
        finally
        {
            Fechar(dialog);
            Fechar(owner);
        }
    }

    private static void ProvarErroEmbutidoLimpaEstado()
    {
        var janela = new MainWindow();
        Abrir(janela);
        try
        {
            var install = (InstallView)janela.FindName("InstallScreen")!;
            var host = new ThrowingContentControl();
            Definir(install, "FlowHost", host);
            var alvo = new DetectedDevice(DeviceKind.Android, "SERIAL-REV", "Pixel de revisão", "ready");
            var tarefa = (Task<bool>)Ux6Invoke(janela, "ShowInstallErrorAsync",
                "recipe.end.failed.simple", "detalhe de teste", false, alvo)!;

            Verificar("revisão: erro embutido falha na montagem injetada",
                Esperar(() => Terminou(tarefa), 5000) && tarefa.Exception is not null);
            Verificar("revisão: erro embutido repõe os estados de fecho",
                Campo("_corujaCloseRequest", janela) is null
                && Campo("_corujaDismissOnTargetChange", janela) is false);
            Verificar("revisão: erro embutido limpa o fluxo",
                host.Content is null && host.Visibility == Visibility.Collapsed
                && (install.FindName("Presentation") as FrameworkElement)?.Visibility == Visibility.Visible);
        }
        finally { Fechar(janela); }
    }

    private static void ProvarFluxoPrincipalLimpaEmErroPrecoce()
    {
        var janela = new MainWindow();
        Abrir(janela);
        try
        {
            var install = (InstallView)janela.FindName("InstallScreen")!;
            Ux6Invoke(install, "ShowFlow", new Border());
            Verificar("revisão: fluxo preso preparado para a prova",
                InstallFlow(janela)?.Content is not null);

            var alvoSemSerial = new DetectedDevice(DeviceKind.Android, null!, "Pixel de revisão", "ready");
            Definir(janela, "_busy", false);
            Definir(janela, "_current", alvoSemSerial);
            Definir(janela, "_report", new DeviceReport { Platform = "android" });
            Definir(janela, "_reportDeviceId", null);
            var fluxo = (Task)Ux6Invoke(janela, "OpenCorujaInstallAsync", "VALE-DE-TESTE")!;

            Verificar("revisão: erro precoce do fluxo principal termina sem pendurar",
                Esperar(() => Terminou(fluxo), 5000) && fluxo.IsCompletedSuccessfully);
            Verificar("revisão: erro precoce limpa o fluxo do ecrã de instalação",
                InstallFlow(janela)?.Content is null
                && InstallFlow(janela)?.Visibility == Visibility.Collapsed
                && (install.FindName("Presentation") as FrameworkElement)?.Visibility == Visibility.Visible);
            Verificar("revisão: erro precoce solta o fluxo principal",
                Campo("_busy", janela) is false
                && Campo("_corujaFlowActive", janela) is false
                && Campo("_corujaCloseRequest", janela) is null);
        }
        finally { Fechar(janela); }
    }

    private static void ProvarConfirmacaoDeParagemRepoeExecucaoEmErro()
    {
        var main = new MainWindow();
        Abrir(main);
        var anterior = Application.Current.MainWindow;
        Application.Current.MainWindow = main;
        var receita = NovaJanelaUx6Coruja();
        try
        {
            var install = (InstallView)main.FindName("InstallScreen")!;
            var host = new ThrowOnceContentControl();
            Definir(install, "FlowHost", host);
            Action<FrameworkElement> show = content => Ux6Invoke(install, "ShowFlow", content);
            _ = (Task)Ux6Invoke(receita, "ShowEmbeddedAsync", show, null)!;
            Respirar();
            var embeddedHost = CampoEm(receita, "_embeddedHost");
            Verificar("revisão: execução preparada para a confirmação de paragem",
                ReferenceEquals(host.Content, embeddedHost));

            var confirmacao = receita.ConfirmStopWhileRunningAsync(true);
            Verificar("revisão: falha injetada na confirmação de paragem acontece",
                Esperar(() => Terminou(confirmacao), 5000) && confirmacao.Exception is not null);
            Verificar("revisão: confirmação de paragem repõe a execução em erro",
                ReferenceEquals(host.Content, embeddedHost));
        }
        finally
        {
            Application.Current.MainWindow = anterior;
            Fechar(receita);
            Fechar(main);
        }
    }

    private static void ProvarFechoPendenteDuranteRegisto()
    {
        var main = new MainWindow();
        Abrir(main);
        var anterior = Application.Current.MainWindow;
        Application.Current.MainWindow = main;
        var receita = NovaJanelaUx6Coruja();
        try
        {
            var install = (InstallView)main.FindName("InstallScreen")!;
            Action<FrameworkElement> show = content => Ux6Invoke(install, "ShowFlow", content);
            var embedded = (Task)Ux6Invoke(receita, "ShowEmbeddedAsync", show, null)!;
            var log = (Task)Ux6Invoke(receita, "ShowLogAsync")!;
            Verificar("revisão: registo embutido abre sobre a execução",
                Esperar(() => Campo("_corujaCloseRequest", main) is not null, 5000));

            var close = (Task)Ux6Invoke(main, "RequestCorujaOwnerCloseAsync")!;
            Verificar("revisão: X com o registo aberto chega à execução",
                Esperar(() => Terminou(close), 5000));
            Verificar("revisão: X com o registo aberto fica pendente para o fecho final",
                Campo("_corujaOwnerClosePending", main) is true);
            Verificar("revisão: registo fecha e devolve a execução ao fluxo",
                Esperar(() => Terminou(log) && Terminou(embedded), 5000)
                && embedded.IsCompletedSuccessfully);
        }
        finally
        {
            Definir(main, "_corujaOwnerClosePending", false);
            Application.Current.MainWindow = anterior;
            Fechar(receita);
            Fechar(main);
        }
    }

    private static void ProvarFechoPendenteNoExperimenteAgora()
    {
        var main = new MainWindow();
        Abrir(main);
        var anterior = Application.Current.MainWindow;
        Application.Current.MainWindow = main;
        var receita = NovaJanelaUx6Coruja();
        var dialog = new CorujaTryNowDialog();
        try
        {
            var install = (InstallView)main.FindName("InstallScreen")!;
            Action<FrameworkElement> show = content => Ux6Invoke(install, "ShowFlow", content);
            var embedded = (Task)Ux6Invoke(receita, "ShowEmbeddedAsync", show, null)!;
            var shown = (Task<bool>)Ux6Invoke(dialog, "ShowEmbeddedAsync", show)!;
            async Task ReporExecucao()
            {
                await shown;
                if (!embedded.IsCompleted) Ux6Invoke(receita, "RestoreEmbedded", show);
            }
            var reposicao = ReporExecucao();
            Verificar("revisão: Experimente agora abre sobre a execução",
                !ReferenceEquals(InstallFlow(main)?.Content, CampoEm(receita, "_embeddedHost")));

            var close = (Func<Task<bool>>)typeof(MainWindow)
                .GetMethod("CorujaTryNowCloseRequest", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, [dialog, receita, shown])!;
            Definir(main, "_corujaCloseRequest", close);
            var ownerClose = (Task)Ux6Invoke(main, "RequestCorujaOwnerCloseAsync")!;
            Verificar("revisão: X no Experimente agora é atendido",
                Esperar(() => Terminou(ownerClose), 5000));
            Verificar("revisão: X no Experimente agora fica pendente para o fecho final",
                Campo("_corujaOwnerClosePending", main) is true);
            Verificar("revisão: X no Experimente agora fecha o questionário sem inventar respostas",
                Esperar(() => Terminou(shown), 5000)
                && shown.IsCompletedSuccessfully && shown.Result == false);
            Verificar("revisão: X no Experimente agora chega à execução embutida",
                Esperar(() => Terminou(embedded), 5000) && embedded.IsCompletedSuccessfully);
            Verificar("revisão: reposição do Experimente agora termina sem pendurar",
                Esperar(() => Terminou(reposicao), 5000));
        }
        finally
        {
            Definir(main, "_corujaOwnerClosePending", false);
            Definir(main, "_corujaCloseRequest", null);
            Application.Current.MainWindow = anterior;
            Fechar(dialog);
            Fechar(receita);
            Fechar(main);
        }
    }

    private static void ProvarFechoPendenteNaInicializacaoCoruja()
    {
        var (janela, aparelho) = NovaJanelaCorujaComLeiturasPresas(ManifestoCorujaOpcoesLentas);
        try
        {
            Action<FrameworkElement> show = _ => { };
            var embedded = (Task)Ux6Invoke(janela, "ShowEmbeddedAsync", show, null)!;
            Verificar("revisão: inicialização da Coruja fica a meio",
                Esperar(() => aparelho.LeituraPresa, 5000));
            var close = (Task<bool>)Ux6Invoke(janela, "RequestEmbeddedCloseAsync")!;
            Verificar("revisão: fecho durante inicialização é aceite como pendente",
                Esperar(() => Terminou(close), 5000) && close.IsCompletedSuccessfully && close.Result);
            aparelho.LibertarLeitura();
            Verificar("revisão: fecho pendente consome-se no fim da inicialização",
                Esperar(() => Terminou(embedded), 5000) && embedded.IsCompletedSuccessfully);
        }
        finally
        {
            aparelho.LibertarLeitura();
            Fechar(janela);
        }
    }

    private static void ProvarFechoPendenteNoAvancoCoruja()
    {
        var (janela, aparelho) = NovaJanelaCorujaComLeiturasPresas(ManifestoCorujaAvancoLento);
        try
        {
            Action<FrameworkElement> show = _ => { };
            var embedded = (Task)Ux6Invoke(janela, "ShowEmbeddedAsync", show, null)!;
            Verificar("revisão: assistente da Coruja fica pronto para avançar",
                Esperar(() => janela.GetType().GetField("_corujaReady", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(janela) is true, 5000));
            Ux6Invoke(janela, "SetCorujaPhase", 3);
            var primary = (Button)janela.FindName("PrimaryBtn")!;
            Verificar("revisão: avanço da Coruja começa", Clicar(primary));
            Verificar("revisão: avanço da Coruja fica a meio",
                Esperar(() => aparelho.LeituraPresa, 5000));
            var close = (Task<bool>)Ux6Invoke(janela, "RequestEmbeddedCloseAsync")!;
            Verificar("revisão: fecho durante avanço é aceite como pendente",
                Esperar(() => Terminou(close), 5000) && close.IsCompletedSuccessfully && close.Result);
            aparelho.LibertarLeitura();
            Verificar("revisão: fecho pendente consome-se no fim do avanço",
                Esperar(() => Terminou(embedded), 5000) && embedded.IsCompletedSuccessfully);
        }
        finally
        {
            aparelho.LibertarLeitura();
            Fechar(janela);
        }
    }

    private static void ProvarEnterNumaPasswordBoxActivaPrimario()
    {
        var main = new MainWindow();
        Abrir(main);
        var anterior = Application.Current.MainWindow;
        Application.Current.MainWindow = main;
        var (receita, aparelho) = NovaJanelaCorujaComLeiturasPresas(ManifestoCorujaPassword);
        try
        {
            var install = (InstallView)main.FindName("InstallScreen")!;
            // Sem navegação a vista de instalação arranca colapsada e a árvore
            // visual do fluxo nunca materializa os campos — a prova precisa deles.
            install.Visibility = Visibility.Visible;
            Action<FrameworkElement> show = content => Ux6Invoke(install, "ShowFlow", content);
            _ = (Task)Ux6Invoke(receita, "ShowEmbeddedAsync", show, null)!;
            var vm = (RecipeRunViewModel)receita.DataContext;
            var inputsProntos = Esperar(() => vm.State == RecipeRunViewState.Inputs
                && InstallFlow(main) is { } flow && Descendentes<PasswordBox>(flow).Any(), 5000);
            if (!inputsProntos)
                Console.WriteLine($"    diagnóstico: estado={vm.State} " +
                    $"fluxo={(InstallFlow(main)?.Content is null ? "vazio" : "cheio")} " +
                    $"passwords={(InstallFlow(main) is { } h ? Descendentes<PasswordBox>(h).Count() : -1)} " +
                    $"linhas={vm.InputRows.Count} installVisível={install.IsVisible}");
            Verificar("revisão: password embutida presente nos inputs", inputsProntos);
            var flowHost = InstallFlow(main);
            var box = flowHost is null ? null : Descendentes<PasswordBox>(flowHost).FirstOrDefault();
            var primary = (Button)receita.FindName("PrimaryBtn")!;
            Verificar("revisão: primário visível antes do Enter na password",
                box is not null && primary.IsEnabled && primary.Visibility == Visibility.Visible);
            if (box is null) return;

            var source = PresentationSource.FromVisual(box) ?? PresentationSource.FromVisual(main);
            var enter = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            };
            box.RaiseEvent(enter);

            Verificar("revisão: Enter na password fica tratado", enter.Handled);
            Verificar("revisão: Enter na password activa o primário",
                Esperar(() => vm.State == RecipeRunViewState.Plan, 5000));
        }
        finally
        {
            aparelho.LibertarLeitura();
            Application.Current.MainWindow = anterior;
            Fechar(receita);
            Fechar(main);
        }
    }

    private static (RecipeRunWindow Janela, AparelhoReceita Aparelho) NovaJanelaCorujaComLeiturasPresas(string manifesto)
    {
        var aparelho = new AparelhoReceita { BloquearLeituras = true };
        var journal = JournalNovo();
        var exec = aparelho.Exec;
        var engine = new RecipeEngine(exec, licenseGate: new GateCorujaCaptura(), journal: journal);
        var janela = new RecipeRunWindow(RecipeLoader.Load(manifesto), engine, journal, new RecipeRunRequest
        {
            TargetSerial = SerialReceita,
            Model = "Samsung Galaxy S21",
            Platform = RecipePlatform.Android,
        }, execFactory: () => exec);
        return (janela, aparelho);
    }

    private static ContentControl? InstallFlow(MainWindow janela) =>
        (janela.FindName("InstallScreen") as InstallView)?.FindName("FlowHost") as ContentControl;

    private static object? CampoEm(object alvo, string nome) =>
        alvo.GetType().GetField(nome, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(alvo);

    private static bool Terminou(Task tarefa)
    {
        if (!tarefa.IsCompleted) return false;
        _ = tarefa.Exception;
        return true;
    }

    private static List<Button> BotoesDoFluxo(MainWindow janela) =>
        InstallFlow(janela) is { } flow ? DescendentesLogicos<Button>(flow).ToList() : [];

    private static IEnumerable<T> DescendentesLogicos<T>(DependencyObject raiz) where T : DependencyObject
    {
        foreach (var filho in LogicalTreeHelper.GetChildren(raiz).OfType<DependencyObject>())
        {
            if (filho is T encontrado) yield return encontrado;
            foreach (var neto in DescendentesLogicos<T>(filho)) yield return neto;
        }
    }

    private sealed class ThrowingContentControl : ContentControl
    {
        protected override void OnContentChanged(object oldContent, object newContent)
        {
            if (newContent is not null) throw new InvalidOperationException("montagem injetada de teste");
            base.OnContentChanged(oldContent, newContent);
        }
    }

    private sealed class ThrowOnceContentControl : ContentControl
    {
        private int _mounted;

        protected override void OnContentChanged(object oldContent, object newContent)
        {
            if (newContent is not null && ++_mounted == 2)
                throw new InvalidOperationException("montagem injetada de teste");
            base.OnContentChanged(oldContent, newContent);
        }
    }
}
