using System.IO;
using System.Reflection;
using System.Windows;
using OficinaDiag;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Profiles;
using OficinaDiag.Recipes;
using OficinaDiag.Recipes.Ui;

namespace UiShots;

/// <summary>
/// Capturas da janela de execução de receitas (DG-2b) nos cinco estados do
/// contrato: Plano, A correr, Confirmação destrutiva, Fim e Retoma. O aparelho
/// é o mesmo falso da prova de equivalência — respostas fixas, escritas
/// registadas — com um modo que prende a primeira escrita para a captura
/// «a correr» ser determinística.
/// </summary>
internal static partial class Program
{
    private const string SerialReceita = "SERIALCAP1";

    /// <summary>Receita de teste com um passo destrutivo — só para a captura da confirmação.</summary>
    private const string ManifestoDestrutivo = """
    {
      "schemaVersion": 1,
      "id": "test.uishots.destructive",
      "version": "1.0.0",
      "product": null,
      "platforms": ["android"],
      "profiles": [],
      "inputs": [
        { "id": "packages", "type": "choice", "multiple": true, "required": false,
          "hidden": true, "label": "maint.act.clearcache" }
      ],
      "prechecks": [],
      "steps": [
        {
          "action": "android.getprop",
          "params": { "property": "ro.build.version.release" },
          "label": "maint.snap.uptime",
          "onFail": "warn",
          "timeoutMs": 8000
        },
        {
          "action": "android.uninstall",
          "params": { "package": "{item}" },
          "label": "apps.btn.uninstall",
          "confirmKey": "recipe.confirm.destructive",
          "foreach": "packages",
          "onFail": "stop",
          "timeoutMs": 8000
        }
      ],
      "pointOfNoReturn": 1,
      "confirmations": ["recipe.confirm.destructive"],
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 15
    }
    """;

    private static readonly List<string> PastasReceitas = [];

    private static void CapturasReceitas(string destino, string tema)
    {
        // Plano — a manutenção real com inputs escolhidos e o plano expandido.
        Capturar(() => NovaJanelaManutencao(out _, out _),
            Path.Combine(destino, $"recipe-plano-{tema}.png"), 640, 680,
            ajustar: w =>
            {
                var vm = VmDe(w);
                AtePlano(vm, $"recipe-plano-{tema}");
            });

        // A correr — a primeira escrita fica presa no aparelho falso: os
        // passos de leitura já estão ok, o trim corre, o resto espera.
        AparelhoReceita? aparelhoCorrer = null;
        Capturar(() =>
            {
                var janela = NovaJanelaManutencao(out var ap, out _, bloquearEscritas: true);
                aparelhoCorrer = ap;
                return janela;
            },
            Path.Combine(destino, $"recipe-correr-{tema}.png"), 640, 680,
            ajustar: w =>
            {
                var vm = VmDe(w);
                if (!AtePlano(vm, $"recipe-correr-{tema}")) return;
                _ = vm.StartAsync();
                // Convergência exata, não timing: enquanto a escrita está presa
                // o motor não emite mais evento nenhum, e o StepStarted do passo
                // preso — o último da fila — já foi publicado quando o gate fecha.
                // Esperar por qualquer IsRunning disparava no PRIMEIRO passo a
                // correr e capturava um estado intermédio ao acaso — era essa a
                // variação de pixéis que deitava a comparação abaixo.
                Verificar($"recipe-correr-{tema}: a escrita fica presa no aparelho falso",
                    Esperar(() => aparelhoCorrer!.EscritaPresa, 5000));
                Respirar();
                Verificar($"recipe-correr-{tema}: há um passo a correr",
                    vm.StepRows.Any(r => r.IsRunning));
                // o fecho a meio pergunta — o respondedor nativo responde Sim.
                _ = ResponderMessageBox("sim");
            });

        // Confirmação destrutiva — receita de teste: o overlay aparece dentro
        // da própria janela, com o botão a dizer a ação.
        Capturar(() => NovaJanelaReceita(RecipeLoader.Load(ManifestoDestrutivo), out _, out _,
                presets: new Dictionary<string, object?> { ["packages"] = new List<string> { "com.exemplo.app" } }),
            Path.Combine(destino, $"recipe-confirm-{tema}.png"), 640, 680,
            ajustar: w =>
            {
                var vm = VmDe(w);
                Verificar($"recipe-confirm-{tema}: abre em plano",
                    Esperar(() => vm.State == RecipeRunViewState.Plan, 5000));
                _ = vm.StartAsync();
                Verificar($"recipe-confirm-{tema}: a confirmação destrutiva aparece",
                    Esperar(() => vm.HasPendingConfirmation, 5000));
                Verificar($"recipe-confirm-{tema}: é destrutiva",
                    vm.PendingConfirmation?.IsDestructive == true);
                // fechar com a confirmação pendente passa pelo mesmo diálogo.
                _ = ResponderMessageBox("sim");
            });

        // Fim — execução completa: resumo, passos finais e o Desfazer acordado.
        Capturar(() => NovaJanelaManutencao(out _, out _),
            Path.Combine(destino, $"recipe-fim-{tema}.png"), 640, 680,
            ajustar: w =>
            {
                var vm = VmDe(w);
                if (!AtePlano(vm, $"recipe-fim-{tema}")) return;
                _ = vm.StartAsync();
                Verificar($"recipe-fim-{tema}: a execução termina",
                    Esperar(() => vm.State == RecipeRunViewState.End, 15000));
                Verificar($"recipe-fim-{tema}: há passos reversíveis por desfazer",
                    vm.CanRevert);
                Verificar($"recipe-fim-{tema}: o antes→depois aparece no fim",
                    vm.HasEndDeltas);
            });

        // Retoma — journal semeado com uma execução que ficou a meio.
        Capturar(() => NovaJanelaRetomada(out _, out _),
            Path.Combine(destino, $"recipe-retoma-{tema}.png"), 640, 680,
            ajustar: w =>
            {
                var vm = VmDe(w);
                Verificar($"recipe-retoma-{tema}: abre na retoma",
                    Esperar(() => vm.State == RecipeRunViewState.ResumeOffer, 5000));
                Verificar($"recipe-retoma-{tema}: os passos concluídos aparecem",
                    Esperar(() => vm.StepRows.Any(r => r.Status == RecipeStepRunStatus.Ok), 5000));
                var painel = ((RecipeRunWindow)w).FindName("InputsPanel") as System.Windows.FrameworkElement;
                Verificar($"recipe-retoma-{tema}: o passo interrompido não é falha",
                    Esperar(() => vm.StepRows.Any(r => r.Status == RecipeStepRunStatus.Interrupted), 5000));
                Verificar($"recipe-retoma-{tema}: os inputs estão escondidos na retoma",
                    Esperar(() => painel?.Visibility == Visibility.Collapsed, 5000));

            });
    }

    /// <summary>Receita de teste com os inputs da nuvem da família — os mesmos
    /// rótulos da Coruja real, para o modo simples esconder os campos manuais.</summary>
    private const string ManifestoCorujaCloud = """
    {
      "schemaVersion": 1,
      "id": "test.uishots.coruja",
      "version": "1.0.0",
      "product": "coruja",
      "platforms": ["android"],
      "profiles": [],
      "inputs": [
        { "id": "cloud_enabled", "type": "boolean", "required": false, "label": "coruja.input.cloud.enabled", "default": "true" },
        { "id": "cloud_url", "type": "text", "required": false, "label": "coruja.input.cloud.url" },
        { "id": "cloud_key", "type": "text", "required": false, "label": "coruja.input.cloud.key", "sensitive": true },
        { "id": "cloud_elder", "type": "text", "required": false, "label": "coruja.input.cloud.elder" }
      ],
      "prechecks": [],
      "steps": [
        {
          "action": "android.getprop",
          "params": { "property": "ro.build.version.release" },
          "label": "coruja.step.install",
          "onFail": "stop",
          "timeoutMs": 120000
        }
      ],
      "title": "coruja.recipe.title",
      "summary": "coruja.recipe.summary",
      "estimatedSeconds": 600
    }
    """;

    /// <summary>Capturas dos estados novos do DG-FIX PR5: código de ligação da
    /// família nos inputs e a falha simples com detalhe/ações no fim.</summary>
    private static void CapturasCorujaInstall(string destino, string tema)
    {
        void Captura(string estado, bool falha, bool bloquear, UserProfile perfil)
        {
            AparelhoReceita? aparelho = null;
            RecipeRunWindow? receita = null;
            try
            {
                Capturar(() => ComRelatorio(new MainWindow(), RelatorioAtual()),
                    Path.Combine(destino, $"recipe-coruja-{estado}-{tema}.png"), 960, 640,
                    areaEcra: new OficinaDiag.Ui.AreaEcra(0, 0, 960, 640),
                    ajustar: w =>
                    {
                        aparelho = new AparelhoReceita { FalharLeituras = falha, BloquearLeituras = bloquear };
                        var journal = JournalNovo();
                        var exec = aparelho.Exec;
                        var engine = new RecipeEngine(exec, licenseGate: new GateCorujaCaptura(), journal: journal);
                        receita = new RecipeRunWindow(RecipeLoader.Load(ManifestoCorujaCloud), engine, journal,
                            new RecipeRunRequest { TargetSerial = SerialReceita, Model = "Samsung Galaxy S21",
                                Platform = RecipePlatform.Android }, execFactory: () => exec, profile: perfil,
                            supportSender: _ => Task.FromResult(true));
                        var janela = receita;
                        Definir(w, "_profile", perfil);
                        ((OficinaDiag.Components.AppHeader)w.FindName("RedesignHeader")).CurrentProfile = perfil;
                        Ux6Flow(w, janela);
                        var vm = janela.ViewModel;
                        var primary = (System.Windows.Controls.Button)janela.FindName("PrimaryBtn");
                        void Clicar(System.Windows.Controls.Button button) => OnClickDeBotao.Invoke(button, null);
                        if (!VerificarERetorna($"recipe-coruja-{estado}-{tema}: abre nos inputs",
                            Esperar(() => vm.State == RecipeRunViewState.Inputs && primary.IsEnabled, 15000))) return;
                        var tecnico = perfil == UserProfile.Tecnico;
                        Verificar($"recipe-coruja-{estado}-{tema}: campos de acordo com o perfil",
                            vm.UsesFamilySetupCode != tecnico &&
                            vm.InputRows.Any(r => r.Input.LabelKey == "coruja.input.cloud.url") == tecnico);
                        Clicar(primary);
                        Clicar(primary);
                        var code = (System.Windows.Controls.PasswordBox)janela.FindName("FamilyCodeBox");
                        Verificar($"recipe-coruja-{estado}-{tema}: ligação da família",
                            Esperar(() => code.IsVisible != tecnico, 5000));
                        if (estado == "inputs") return;
                        if (!tecnico)
                            code.Password = OficinaDiag.Install.CorujaFamilySetupCode.Build(
                                "https://exemplo.invalid", "chave-de-demonstracao-sem-rede", "avo-maria");
                        else
                            vm.InputRows.First(r => r.Input.LabelKey == "coruja.input.cloud.enabled").BoolValue = false;
                        if (!VerificarERetorna($"recipe-coruja-{estado}-{tema}: avançar ativo",
                            Esperar(() => primary.IsEnabled, 15000))) return;
                        Clicar(primary);
                        if (!VerificarERetorna($"recipe-coruja-{estado}-{tema}: plano pronto",
                            Esperar(() => vm.State == RecipeRunViewState.Plan && primary.IsEnabled, 15000))) return;
                        Clicar(primary);
                        if (bloquear)
                        {
                            Verificar($"recipe-coruja-{estado}-{tema}: leitura em curso",
                                Esperar(() => vm.State == RecipeRunViewState.Running
                                    && vm.StepRows.Any(r => r.IsRunning) && aparelho.LeituraPresa, 15000));
                            return;
                        }
                        if (!VerificarERetorna($"recipe-coruja-{estado}-{tema}: execução termina em falha",
                            Esperar(() => vm.State == RecipeRunViewState.End, 15000))) return;
                        Verificar($"recipe-coruja-{estado}-{tema}: a frase simples aparece",
                            vm.HasEndError && vm.EndErrorSimple == L10n.T("coruja.run.device"));
                        Verificar($"recipe-coruja-{estado}-{tema}: a repetição é segura em leitura", vm.CanRetryFailure);
                        var retry = (System.Windows.Controls.Button)janela.FindName("RetryBtn");
                        var log = (System.Windows.Controls.Button)janela.FindName("LogBtn");
                        Verificar($"recipe-coruja-{estado}-{tema}: repetir é a ação principal e registo respeita o perfil",
                            retry.IsVisible && retry.IsEnabled && retry.IsDefault && !primary.IsDefault && log.IsVisible == tecnico);
                        var detalhe = janela.FindName("EndDetails") as System.Windows.Controls.Expander;
                        Verificar($"recipe-coruja-{estado}-{tema}: detalhe só no Técnico",
                            detalhe is not null && detalhe.IsVisible == (perfil == UserProfile.Tecnico));
                    });
                aparelho?.LibertarLeitura();
                if (falha && receita is not null && receita.ViewModel.State == RecipeRunViewState.End)
                {
                    var retry = (System.Windows.Controls.Button)receita.FindName("RetryBtn");
                    OnClickDeBotao.Invoke(retry, null);
                    Verificar($"recipe-coruja-{estado}-{tema}: repetir pede nova tentativa", receita.ViewModel.RetryRequested);
                }
            }
            finally
            {
                aparelho?.LibertarLeitura();
                if (receita is not null) Ux6Invoke(receita, "ReleaseUnusedOrFinished");
            }
        }

        Captura("inputs", false, false, UserProfile.Balcao);
        Captura("execucao", false, true, UserProfile.Balcao);
        Captura("falha", true, false, UserProfile.Balcao);
        Captura("falha-tecnico", true, false, UserProfile.Tecnico);
    }

    /// <summary>Claim de captura para a receita paga de teste — sem Cloud.</summary>
    private sealed class GateCorujaCaptura : ILicenseGate
    {
        public Task<LicenseClaim> ClaimAsync(Recipe recipe, string deviceKey, CancellationToken ct = default) =>
            Task.FromResult(new LicenseClaim("install-captura", null, [], Free: true));
        public Task CompleteAsync(LicenseClaim claim, CancellationToken ct = default) => Task.CompletedTask;
        public Task AbortAsync(LicenseClaim claim, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static RecipeRunViewModel VmDe(Window w) => ((RecipeRunWindow)w).ViewModel;

    /// <summary>Inputs → plano: o caminho que o técnico faz, conduzido pelo ViewModel.</summary>
    private static bool AtePlano(RecipeRunViewModel vm, string rotulo)
    {
        if (!VerificarERetorna($"{rotulo}: abre nos inputs",
                Esperar(() => vm.State == RecipeRunViewState.Inputs, 5000)))
            return false;

        foreach (var row in vm.InputRows)
        {
            if (row.IsBoolean)
                row.BoolValue = row.Id is "trim" or "clearcache" or "forcestop" or "killall" or "animoff";
        }

        var packages = vm.InputRows.FirstOrDefault(r => r.Id == "packages");
        if (packages is not null &&
            Esperar(() => packages.Options.Count > 0, 5000))
        {
            foreach (var option in packages.Options.Take(2).ToList())
                packages.SelectedOptions.Add(option);
        }

        var saver = vm.InputRows.FirstOrDefault(r => r.Id == "saver");
        if (saver is { Options.Count: > 1 })
            saver.TextValue = saver.Options[1];

        _ = vm.ContinueFromInputsAsync();
        return VerificarERetorna($"{rotulo}: o plano aparece",
            Esperar(() => vm.State == RecipeRunViewState.Plan, 5000));
    }

    private static bool VerificarERetorna(string prova, bool ok)
    {
        Verificar(prova, ok);
        return ok;
    }

    private static RecipeRunWindow NovaJanelaManutencao(
        out AparelhoReceita aparelho, out RecipeRunJournal journal, bool bloquearEscritas = false) =>
        NovaJanelaReceita(EmbeddedRecipes.LoadMaintenance(), out aparelho, out journal, bloquearEscritas);

    private static RecipeRunWindow NovaJanelaReceita(
        Recipe recipe, out AparelhoReceita aparelho, out RecipeRunJournal journal, bool bloquearEscritas = false,
        IReadOnlyDictionary<string, object?>? presets = null)
    {
        aparelho = new AparelhoReceita { BloquearEscritas = bloquearEscritas };
        journal = JournalNovo();
        var exec = aparelho.Exec;
        var engine = new RecipeEngine(exec, journal: journal);
        return new RecipeRunWindow(recipe, engine, journal, new RecipeRunRequest
        {
            TargetSerial = SerialReceita,
            Model = "Samsung Galaxy S21",
            Platform = RecipePlatform.Android,
        }, presets, execFactory: () => exec);
    }

    /// <summary>Retoma: uma execução começada e nunca terminada, com passos já gravados.</summary>
    private static RecipeRunWindow NovaJanelaRetomada(out AparelhoReceita aparelho, out RecipeRunJournal journal)
    {
        aparelho = new AparelhoReceita();
        journal = JournalNovo();
        var recipe = EmbeddedRecipes.LoadMaintenance();
        var deviceKey = RecipeDeviceKey.Compute(recipe.Product ?? recipe.Id, SerialReceita, "Samsung Galaxy S21");
        journal.Start("run-captura", recipe, deviceKey, new Dictionary<string, object?>(), "plano-captura");
        journal.Step("run-captura", recipe, 0, "android.df-data", "ok", null, null, null);
        journal.Step("run-captura", recipe, 1, "android.read-meminfo", "ok", null, null, null);
        // o último passo ficou a meio — a captura mostra o «Interrompido» real,
        // não um «Falhou» que induziria o técnico em erro
        journal.Step("run-captura", recipe, 6, "android.trim-caches", "started", null, null, null);
        var exec = aparelho.Exec;
        var engine = new RecipeEngine(exec, journal: journal);
        return new RecipeRunWindow(recipe, engine, journal, new RecipeRunRequest
        {
            TargetSerial = SerialReceita,
            Model = "Samsung Galaxy S21",
            Platform = RecipePlatform.Android,
        }, execFactory: () => exec);
    }

    private static RecipeRunJournal JournalNovo()
    {
        var pasta = Directory.CreateTempSubdirectory("oficinadiag-shots-");
        PastasReceitas.Add(pasta.FullName);
        return new RecipeRunJournal(Path.Combine(pasta.FullName, "recipe-runs.jsonl"));
    }

    /// <summary>Limpeza dos journals temporários das capturas — chamada no fim do corpo.</summary>
    private static void LimparPastasReceitas()
    {
        foreach (var pasta in PastasReceitas)
            try { Directory.Delete(pasta, true); } catch { }
        PastasReceitas.Clear();
    }

    /// <summary>
    /// Aparelho falso das capturas: as mesmas respostas fixas da prova de
    /// equivalência, mais a sonda `devices` com o serial presente. Com
    /// <see cref="BloquearEscritas"/>, a primeira escrita fica presa até ao
    /// cancelamento — é o que torna a captura «a correr» determinística.
    /// </summary>
    private sealed class AparelhoReceita
    {
        private readonly string _adb;
        private readonly SemaphoreSlim _porta = new(0, 1);
        private int _escritaPresa;
        private readonly SemaphoreSlim _leitura = new(0, 1);
        private int _leituraPresa;
        public bool BloquearLeituras { get; init; }
        public bool LeituraPresa => Volatile.Read(ref _leituraPresa) == 1;
        /// <summary>A primeira escrita está presa no gate — o motor não emite
        /// mais evento nenhum até ser libertada.</summary>
        public bool EscritaPresa => Volatile.Read(ref _escritaPresa) == 1;
        public void LibertarLeitura()
        {
            if (_leitura.CurrentCount == 0) _leitura.Release();
        }

        public AparelhoReceita()
        {
            var pasta = Directory.CreateTempSubdirectory("oficinadiag-shots-adb-");
            PastasReceitas.Add(pasta.FullName);
            _adb = Path.Combine(pasta.FullName, "adb.exe");
            File.WriteAllText(_adb, "fake");
        }

        public bool BloquearEscritas { get; init; }

        /// <summary>Leituras falham com erro de aparelho — a captura da falha simples.</summary>
        public bool FalharLeituras { get; init; }

        public DeviceExec Exec => new(_adb, null, Runner);

        private ToolProcessResult Runner(string exe, IReadOnlyList<string> args, int timeoutMs,
            CancellationToken ct, System.Text.Encoding? encoding)
        {
            var line = string.Join(' ', args);
            var escrita = line.Contains("trim_caches", StringComparison.Ordinal)
                || line.Contains("pm clear", StringComparison.Ordinal)
                || line.Contains("settings put", StringComparison.Ordinal)
                || line.Contains("settings delete", StringComparison.Ordinal)
                || line.Contains("am force-stop", StringComparison.Ordinal)
                || line.Contains("pm uninstall", StringComparison.Ordinal);
            if (escrita && BloquearEscritas && Interlocked.CompareExchange(ref _escritaPresa, 1, 0) == 0)
            {
                try { _porta.Wait(ct); } catch (OperationCanceledException) { }
            }

            if (BloquearLeituras && line.Contains("getprop", StringComparison.Ordinal))
            {
                Interlocked.Exchange(ref _leituraPresa, 1);
                try { _leitura.Wait(ct); } catch (OperationCanceledException) { }
                finally { Interlocked.Exchange(ref _leituraPresa, 0); }
            }

            string stdout = "";
            if (FalharLeituras && line.Contains("getprop", StringComparison.Ordinal))
                return new ToolProcessResult("", "error: device not found", 1, false, false, true);
            if (line.StartsWith("devices", StringComparison.Ordinal))
            {
                stdout = "List of devices attached\n" + SerialReceita + "\tdevice\n";
            }
            else if (line.Contains("df /data", StringComparison.Ordinal))
            {
                stdout = "Filesystem 1K-blocks Used Available Use% Mounted on\n" +
                    "/dev/block/dm-1 108567532 23456789 85106743 22% /data\n";
            }
            else if (line.Contains("cat /proc/meminfo", StringComparison.Ordinal))
            {
                stdout = "MemTotal: 3800000 kB\nMemFree: 100000 kB\nMemAvailable: 1500000 kB\n";
            }
            else if (line.Contains("cat /proc/uptime", StringComparison.Ordinal))
            {
                stdout = "12345.67 89012.34\n";
            }
            else if (line.Contains("window_animation_scale; settings get", StringComparison.Ordinal))
            {
                stdout = "1.0\n1.0\n1.0\n0\n";
            }
            else if (line.Contains("dumpsys battery", StringComparison.Ordinal))
            {
                stdout = "Current Battery Service state:\n  AC powered: false\n  status: 2\n  health: 2\n" +
                    "  present: true\n  level: 68\n  scale: 100\n  voltage: 4038\n  temperature: 286\n  technology: Li-ion\n";
            }
            else if (line.Contains("ps -A", StringComparison.Ordinal))
            {
                stdout = "142\n";
            }
            else if (line.Contains("pm clear", StringComparison.Ordinal))
            {
                stdout = "Success\n";
            }
            else if (line.Contains("am start", StringComparison.Ordinal))
            {
                stdout = "Starting: Intent { act=android.settings.IGNORE_BATTERY_OPTIMIZATION_SETTINGS }\n";
            }
            else if (line.Contains("pm list packages", StringComparison.Ordinal))
            {
                stdout = "package:com.alpha\npackage:com.beta\npackage:com.gamma\n";
            }
            return new ToolProcessResult(stdout, "", 0, false, false, true);
        }
    }
}
