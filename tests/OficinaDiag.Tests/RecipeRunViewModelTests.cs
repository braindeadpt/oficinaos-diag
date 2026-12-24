using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Recipes;
using OficinaDiag.Recipes.Ui;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// A primeira peça MVVM da app (DG-2b bloco 5): os estados da janela e as
/// transições provam-se sem WPF — o ViewModel é framework-free de propósito.
/// </summary>
public sealed class RecipeRunViewModelTests
{
    private const string DestructiveManifest = """
    {
      "schemaVersion": 1,
      "id": "test.vm.destructive",
      "version": "1.0.0",
      "product": null,
      "platforms": ["android"],
      "profiles": [],
      "inputs": [],
      "prechecks": [],
      "steps": [
        {
          "action": "android.uninstall",
          "params": { "package": "com.demo" },
          "label": "maint.act.animoff",
          "confirmKey": "recipe.confirm.destructive",
          "onFail": "stop",
          "timeoutMs": 8000
        }
      ],
      "pointOfNoReturn": 0,
      "confirmations": ["recipe.confirm.destructive"],
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 15
    }
    """;

    private const string DestructiveItemManifest = """
    {
      "schemaVersion": 1,
      "id": "test.vm.destructive.item",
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
          "action": "android.uninstall",
          "params": { "package": "{item}" },
          "label": "maint.act.clearcache",
          "confirmKey": "recipe.confirm.destructive",
          "foreach": "packages",
          "onFail": "stop",
          "timeoutMs": 8000
        }
      ],
      "pointOfNoReturn": 0,
      "confirmations": ["recipe.confirm.destructive"],
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 15
    }
    """;

    private const string PnrDepoisManifest = """
    {
      "schemaVersion": 1,
      "id": "test.vm.pnrdepois",
      "version": "1.0.0",
      "product": null,
      "platforms": ["android"],
      "profiles": [],
      "inputs": [],
      "prechecks": [],
      "steps": [
        {
          "action": "android.uninstall",
          "params": { "package": "com.demo" },
          "label": "maint.act.animoff",
          "confirmKey": "recipe.confirm.destructive",
          "onFail": "stop",
          "timeoutMs": 8000
        },
        {
          "action": "android.getprop",
          "params": { "property": "ro.teste.lento" },
          "label": "maint.snap.uptime",
          "onFail": "warn",
          "timeoutMs": 8000
        }
      ],
      "pointOfNoReturn": 0,
      "confirmations": ["recipe.confirm.destructive"],
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 15
    }
    """;

    [Fact]
    public async Task Manutencao_InputsParaPlanoParaFim()
    {
        using var harness = new Harness();
        var vm = NewVm(harness, EmbeddedRecipes.LoadMaintenance());

        await vm.InitializeAsync();
        Assert.Equal(RecipeRunViewState.Inputs, vm.State);
        Assert.NotEmpty(vm.InputRows);

        foreach (var row in vm.InputRows)
        {
            if (row.IsBoolean) row.BoolValue = false;
        }
        vm.InputRows.First(r => r.Id == "trim").BoolValue = true;

        await vm.ContinueFromInputsAsync();
        Assert.Equal(RecipeRunViewState.Plan, vm.State);
        Assert.NotEmpty(vm.StepRows);
        Assert.True(vm.CanStart);

        await vm.StartAsync();
        var deadline = Environment.TickCount64 + 5000;
        while (vm.State != RecipeRunViewState.End && Environment.TickCount64 < deadline)
            await Task.Delay(20);

        Assert.Equal(RecipeRunViewState.End, vm.State);
        Assert.NotNull(vm.Result);
        Assert.True(vm.Result!.Success, vm.Result.Error);
        Assert.Contains(vm.StepRows, r => r.Status == RecipeStepRunStatus.Ok);
    }

    [Fact]
    public async Task EscolhaLocalizada_EnviaIdCruAoMotor()
    {
        using var harness = new Harness();
        var vm = NewVm(harness, EmbeddedRecipes.LoadMaintenance());
        await vm.InitializeAsync();

        var saver = vm.InputRows.First(r => r.Id == "saver");
        // «ligar» em pt — o motor tem de receber o id «on», nunca o texto localizado
        saver.TextValue = saver.Options[1];
        Assert.Equal("on", saver.CurrentValue());

        var packages = vm.InputRows.First(r => r.Id == "packages");
        // opções dinâmicas vêm cruas do aparelho — passam como estão
        packages.Options.Add("com.alpha");
        packages.SelectedOptions.Add("com.alpha");
        Assert.Equal(["com.alpha"], Assert.IsType<List<string?>>(packages.CurrentValue(), exactMatch: false));
    }

    [Fact]
    public async Task ExecucaoIncompleta_AbreEmRetoma()
    {
        using var harness = new Harness();
        var recipe = EmbeddedRecipes.LoadMaintenance();
        var deviceKey = RecipeDeviceKey.Compute(recipe.Product ?? recipe.Id, "SERIAL1", "modelo-teste");
        harness.Journal.Start("run-antigo", recipe, deviceKey,
            new Dictionary<string, object?>(), "plano-antigo");

        var vm = NewVm(harness, recipe);
        await vm.InitializeAsync();

        Assert.Equal(RecipeRunViewState.ResumeOffer, vm.State);
        Assert.NotNull(vm.ResumeText);
    }

    [Fact]
    public async Task Retoma_PassoInterrompidoNaoEFalha()
    {
        using var harness = new Harness();
        var recipe = EmbeddedRecipes.LoadMaintenance();
        var deviceKey = RecipeDeviceKey.Compute(recipe.Product ?? recipe.Id, "SERIAL1", "modelo-teste");
        harness.Journal.Start("run-interrompido", recipe, deviceKey,
            new Dictionary<string, object?>(), "plano-interrompido");
        // passo 1 concluído, passo 2 gravado como «started» — a execução parou a meio
        // dele e ninguém sabe se terminou: mostrá-lo como «falhou» induziria em erro
        harness.Journal.Step("run-interrompido", recipe, 0, "android.df-data", "ok", null, null, null);
        harness.Journal.Step("run-interrompido", recipe, 1, "android.read-meminfo", "started", null, null, null);

        var vm = NewVm(harness, recipe);
        await vm.InitializeAsync();
        var deadline = Environment.TickCount64 + 5000;
        while (vm.StepRows.Count == 0 && Environment.TickCount64 < deadline)
            await Task.Delay(20);

        Assert.Equal(RecipeRunViewState.ResumeOffer, vm.State);
        var rowOk = Assert.Single(vm.StepRows, r => r.DisplayIndex == 0);
        Assert.Equal(RecipeStepRunStatus.Ok, rowOk.Status);
        var rowStarted = Assert.Single(vm.StepRows, r => r.DisplayIndex == 1);
        Assert.Equal(RecipeStepRunStatus.Interrupted, rowStarted.Status);
        Assert.NotEqual(RecipeStepRunStatus.Failed, rowStarted.Status);
        Assert.Equal(L10n.T("recipe.step.interrupted"), rowStarted.StatusText);
    }

    [Fact]
    public async Task PassoDestrutivo_PedeConfirmacaoENaoCorreSeRecusado()
    {
        using var harness = new Harness();
        var vm = NewVm(harness, RecipeLoader.Load(DestructiveManifest));
        await vm.InitializeAsync();
        Assert.Equal(RecipeRunViewState.Plan, vm.State);

        var run = vm.StartAsync();
        var deadline = Environment.TickCount64 + 5000;
        while (!vm.HasPendingConfirmation && Environment.TickCount64 < deadline)
            await Task.Delay(20);
        Assert.True(vm.HasPendingConfirmation);
        Assert.True(vm.PendingConfirmation!.IsDestructive);

        vm.ResolveConfirmation(false);
        while (vm.State != RecipeRunViewState.End && Environment.TickCount64 < deadline)
            await Task.Delay(20);
        await run;

        // recusado — o settings put nunca saiu para o aparelho
        Assert.DoesNotContain(harness.Calls, c => c.Contains("pm uninstall", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FecharEmPlano_NaoPedeConfirmacao()
    {
        using var harness = new Harness();
        var vm = NewVm(harness, RecipeLoader.Load(DestructiveManifest));
        await vm.InitializeAsync();
        Assert.Equal(RecipeRunViewState.Plan, vm.State);
        Assert.True(await vm.ConfirmCloseAsync());
    }

    [Fact]
    public async Task FecharACorrer_PerguntaAoUtilizador()
    {
        using var harness = new Harness();
        harness.BlockWrites = true;
        var ui = new FakeUi();
        var vm = NewVm(harness, RecipeLoader.Load(DestructiveManifest), ui);
        await vm.InitializeAsync();
        var run = vm.StartAsync();
        var deadline = Environment.TickCount64 + 5000;
        while (!vm.HasPendingConfirmation && Environment.TickCount64 < deadline)
            await Task.Delay(20);
        // confirma o passo — fica a correr dentro do write bloqueado
        vm.ResolveConfirmation(true);
        while (vm.State != RecipeRunViewState.Running || harness.WriteStarted == 0)
        {
            if (Environment.TickCount64 >= deadline) break;
            await Task.Delay(20);
        }

        ui.AnswerStop = false;
        Assert.False(await vm.ConfirmCloseAsync());
        ui.AnswerStop = true;
        Assert.True(await vm.ConfirmCloseAsync());
        harness.ReleaseWrites();
        try { await run; } catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task FimDaManutencao_MostraAntesDepoisComDelta()
    {
        using var harness = new Harness();
        var vm = NewVm(harness, EmbeddedRecipes.LoadMaintenance());
        await vm.InitializeAsync();
        foreach (var row in vm.InputRows)
            if (row.IsBoolean) row.BoolValue = false;
        vm.InputRows.First(r => r.Id == "trim").BoolValue = true;
        await vm.ContinueFromInputsAsync();

        await vm.StartAsync();
        var deadline = Environment.TickCount64 + 5000;
        while (vm.State != RecipeRunViewState.End && Environment.TickCount64 < deadline)
            await Task.Delay(20);

        Assert.Equal(RecipeRunViewState.End, vm.State);
        Assert.True(vm.Result!.Success, vm.Result.Error);
        // o antes→depois que a janela antiga mostrava: «rótulo: antes X, agora Y (delta)»
        Assert.True(vm.HasEndDeltas);
        var ram = Assert.Single(vm.EndDeltaLines, l => l.StartsWith("RAM disponível:", StringComparison.Ordinal));
        Assert.Contains("antes ", ram);
        Assert.Contains(", agora ", ram);
        Assert.DoesNotContain("→", ram);
        Assert.Contains("(", ram);
        // o aparelho falso mede 1200000 kB antes e 1500000 kB depois — o delta é real
        Assert.DoesNotContain("(+0", ram);
    }

    [Fact]
    public async Task FimDaManutencao_NuncaMostraDirecaoInterna()
    {
        using var harness = new Harness();
        var vm = NewVm(harness, EmbeddedRecipes.LoadMaintenance());
        await vm.InitializeAsync();
        foreach (var row in vm.InputRows)
            if (row.IsBoolean) row.BoolValue = false;
        vm.InputRows.First(r => r.Id == "trim").BoolValue = true;
        await vm.ContinueFromInputsAsync();

        await vm.StartAsync();
        var deadline = Environment.TickCount64 + 5000;
        while (vm.State != RecipeRunViewState.End && Environment.TickCount64 < deadline)
            await Task.Delay(20);

        Assert.Equal(RecipeRunViewState.End, vm.State);
        Assert.True(vm.HasEndDeltas);
        // auditoria T3: nenhum nome de código no ecrã — a direção interna
        // («up-good»/«down-good») traduz-se para palavras ou omite-se
        foreach (var line in vm.EndDeltaLines)
        {
            Assert.DoesNotContain("-good", line, StringComparison.Ordinal);
            Assert.DoesNotContain("-bad", line, StringComparison.Ordinal);
        }
        // e a tradução existe mesmo: a RAM do aparelho falso sobe — «melhorou»
        var ram = Assert.Single(vm.EndDeltaLines, l => l.StartsWith("RAM disponível:", StringComparison.Ordinal));
        Assert.Contains(L10n.T("recipe.end.improved"), ram);
    }

    [Fact]
    public async Task ConfirmacaoDestrutiva_NomeiaOAlvo()
    {
        using var harness = new Harness();
        var presets = new Dictionary<string, object?> { ["packages"] = new List<string> { "com.exemplo.app" } };
        var vm = NewVm(harness, RecipeLoader.Load(DestructiveItemManifest), presets: presets);
        await vm.InitializeAsync();
        Assert.Equal(RecipeRunViewState.Plan, vm.State);

        var run = vm.StartAsync();
        var deadline = Environment.TickCount64 + 5000;
        while (!vm.HasPendingConfirmation && Environment.TickCount64 < deadline)
            await Task.Delay(20);
        Assert.True(vm.HasPendingConfirmation);

        // título e botão levam a ação + o item — nunca a ação sozinha
        Assert.EndsWith(" com.exemplo.app", vm.PendingConfirmation!.Label);
        // irreversibilidade uma só vez: o texto da confirmação já a diz,
        // a linha «não pode desfazer-se» não se repete debaixo
        Assert.Null(vm.PendingConfirmation.CanUndoText);

        vm.ResolveConfirmation(false);
        while (vm.State != RecipeRunViewState.End && Environment.TickCount64 < deadline)
            await Task.Delay(20);
        await run;
    }

    [Fact]
    public async Task Retoma_MostraPassosConcluidosEFecharExplicaGuarda()
    {
        using var harness = new Harness();
        var recipe = EmbeddedRecipes.LoadMaintenance();
        var deviceKey = RecipeDeviceKey.Compute(recipe.Product ?? recipe.Id, "SERIAL1", "modelo-teste");
        var inputs = new Dictionary<string, object?> { ["trim"] = true };
        harness.Journal.Start("run-interrompido", recipe, deviceKey, inputs, "plano-x");
        harness.Journal.Step("run-interrompido", recipe, 1, "android.settings.put", "ok");

        var vm = NewVm(harness, recipe);
        await vm.InitializeAsync();

        Assert.Equal(RecipeRunViewState.ResumeOffer, vm.State);
        // os passos concluídos veem-se por baixo do aviso
        Assert.True(vm.ShowSteps);
        Assert.NotEmpty(vm.StepRows);
        Assert.Contains(vm.StepRows, r => r.Status == RecipeStepRunStatus.Ok);
        // fechar não perde nada — o texto diz que a execução fica guardada
        Assert.Contains("guardada", vm.ResumeText);
    }

    [Fact]
    public async Task PararDepoisDoPontoSemRetorno_ESoParar()
    {
        using var harness = new Harness();
        harness.BlockWrites = true;
        harness.BlockReads = true;
        var vm = SemContexto(() => NewVm(harness, RecipeLoader.Load(PnrDepoisManifest)));
        await vm.InitializeAsync();
        Assert.Equal(RecipeRunViewState.Plan, vm.State);
        // antes do ponto sem retorno: parar desfaz o que foi feito
        Assert.Equal(L10n.T("recipe.stop.undo"), vm.StopText);

        // Sem contexto de sincronização no construtor e no arranque: o VM
        // captura-o nos dois sítios e, sem ele, os eventos do motor deixam de
        // depender da bomba de mensagens do xunit — era ela que, sob a carga
        // da suite completa no CI, atrasava a entrega além de qualquer
        // deadline de relógio sem nada estar errado no produto.
        var run = SemContexto(() => vm.StartAsync());
        await AteQue(vm, () => vm.HasPendingConfirmation);
        vm.ResolveConfirmation(true);
        harness.ReleaseWrites(); // o destrutivo completa — PNR atravessado
        // a execucao continua na leitura bloqueada — ja nao ha reversao
        // automatica: o botao e so «Parar». A espera é acordada pelos eventos
        // do próprio VM — convergência real em vez de deadline de relógio.
        await AteQue(vm, () => vm.StopText == L10n.T("recipe.stop"));
        await harness.LeituraArrancou.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(1, harness.ReadStarted);

        harness.ReleaseReads();
        try { await run; } catch (OperationCanceledException) { }
    }

    /// <summary>Corre a ação sem contexto de sincronização — o VM e o
    /// <c>Progress&lt;T&gt;</c> capturam-no à nascença; com null as
    /// atualizações deixam de passar pela bomba do xunit.</summary>
    private static T SemContexto<T>(Func<T> acao)
    {
        var anterior = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try { return acao(); }
        finally { SynchronizationContext.SetSynchronizationContext(anterior); }
    }

    /// <summary>
    /// Espera que a condição se torne verdadeira, acordado pelos PropertyChanged
    /// do VM e das linhas de passos — sem polling nem relógio de parede na via de
    /// sincronização. O backstop de 30 s existe só para um hang não virar espera
    /// infinita; em condições normais a condição cumpre-se em milissegundos.
    /// </summary>
    private static async Task AteQue(RecipeRunViewModel vm, Func<bool> condicao)
    {
        if (condicao()) return;
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (condicao()) tcs.TrySetResult();
        }
        vm.PropertyChanged += Handler;
        foreach (var row in vm.StepRows) row.PropertyChanged += Handler;
        try
        {
            if (condicao()) return;
            using var backstop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var registo = backstop.Token.Register(() => tcs.TrySetCanceled());
            try { await tcs.Task; }
            catch (OperationCanceledException)
            {
                throw new TimeoutException("AteQue: a condição não convergiu em 30 s");
            }
        }
        finally
        {
            vm.PropertyChanged -= Handler;
            foreach (var row in vm.StepRows) row.PropertyChanged -= Handler;
        }
    }

    private static RecipeRunViewModel NewVm(Harness harness, Recipe recipe, FakeUi? ui = null,
        IReadOnlyDictionary<string, object?>? presets = null) =>
        new(recipe, harness.Engine, harness.Journal, harness.Request, ui ?? new FakeUi(),
            presetInputs: presets);

    private sealed class FakeUi : IRecipeRunUi
    {
        public bool AnswerStop { get; set; } = true;
        public int StopQuestions { get; private set; }

        public Task<bool> ConfirmStopWhileRunningAsync(bool beforePointOfNoReturn)
        {
            StopQuestions++;
            return Task.FromResult(AnswerStop);
        }

        public void OpenAuditLog() { }
    }

    private sealed class Harness : IDisposable
    {
        private readonly DirectoryInfo _dir;
        private readonly SemaphoreSlim _writeGate = new(0, 1);
        private int _writeStarted;
        private int _memReads;
        private readonly SemaphoreSlim _readGate = new(0, 1);
        private int _readStarted;
        private readonly TaskCompletionSource _readStartedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Harness()
        {
            _dir = Directory.CreateTempSubdirectory("oficinadiag-vm-");
            var adb = Path.Combine(_dir.FullName, "adb.exe");
            File.WriteAllText(adb, "fake");
            Journal = new RecipeRunJournal(Path.Combine(_dir.FullName, "recipe-runs.jsonl"));
            Exec = new DeviceExec(adb, null, Runner);
            Engine = new RecipeEngine(Exec, journal: Journal, probe: new Probe());
            Request = new RecipeRunRequest
            {
                TargetSerial = "SERIAL1",
                Model = "modelo-teste",
                Platform = RecipePlatform.Android,
            };
        }

        public DeviceExec Exec { get; }
        public RecipeEngine Engine { get; }
        public RecipeRunJournal Journal { get; }
        public RecipeRunRequest Request { get; }
        public List<string> Calls { get; } = [];
        public bool BlockWrites { get; set; }
        public int WriteStarted => _writeStarted;
        public bool BlockReads { get; set; }
        public int ReadStarted => _readStarted;
        /// <summary>Completa quando a primeira leitura arranca no aparelho falso —
        /// sinal direto em vez de polling do contador.</summary>
        public Task LeituraArrancou => _readStartedTcs.Task;
        public void ReleaseReads() => _readGate.Release();

        public void ReleaseWrites() => _writeGate.Release();

        private ToolProcessResult Runner(string exe, IReadOnlyList<string> args, int timeoutMs,
            CancellationToken ct, System.Text.Encoding? encoding)
        {
            var line = string.Join(' ', args);
            Calls.Add(line);
            if (BlockWrites && line.Contains("pm uninstall", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _writeStarted);
                _writeGate.Wait(ct);
            }
            if (BlockReads && line.Contains("ro.teste.lento", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _readStarted);
                _readStartedTcs.TrySetResult();
                _readGate.Wait(ct);
            }
            string stdout = "";
            if (line.Contains("window_animation_scale; settings get", StringComparison.Ordinal))
                stdout = "1.0\n1.0\n1.0\n0\n";
            else if (line.Contains("pm list packages", StringComparison.Ordinal))
                stdout = "package:com.alpha\npackage:com.beta\n";
            else if (line.Contains("cat /proc/meminfo", StringComparison.Ordinal))
                // a primeira leitura é o «antes», as seguintes o «depois» —
                // valores diferentes provam que o delta mede a execução real
                stdout = Interlocked.Increment(ref _memReads) == 1
                    ? "MemAvailable: 1200000 kB\n" : "MemAvailable: 1500000 kB\n";
            return new ToolProcessResult(stdout, "", 0, false, false, true);
        }

        public void Dispose()
        {
            try { _dir.Delete(true); } catch { }
        }
    }

    private sealed class Probe : IRecipeDeviceProbe
    {
        public Task<string?> GetPresentTargetAsync(string expectedTarget, CancellationToken ct = default) =>
            Task.FromResult<string?>(expectedTarget);
    }
}
