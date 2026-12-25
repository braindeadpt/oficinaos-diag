using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Install;
using OficinaDiag.Profiles;
using OficinaDiag.Recipes;
using OficinaDiag.Recipes.Ui;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// DG-FIX achados 23–25: pré-verificação do catálogo antes de o plano abrir,
/// erros simples com o detalhe técnico atrás do «Ver detalhes», e a ligação à
/// Coruja Família por um único código em vez dos campos manuais.
/// </summary>
public sealed class CorujaInstallUxTests
{
    // ── código de ligação da família ────────────────────────────────────

    [Fact]
    public void SetupCode_Roundtrip()
    {
        var code = CorujaFamilySetupCode.Build("https://abc.supabase.co", "chave-com-20-caracteres+", "avo-maria");
        Assert.True(CorujaFamilySetupCode.TryParse(code, out var setup));
        Assert.NotNull(setup);
        Assert.Equal("https://abc.supabase.co", setup!.CloudUrl);
        Assert.Equal("chave-com-20-caracteres+", setup.CloudKey);
        Assert.Equal("avo-maria", setup.ElderId);
    }

    [Theory]
    [InlineData("não é um código")]
    [InlineData("coruja-family://setup")]
    [InlineData("coruja-family://setup?url=https://a.co&key=curta&elder=x")] // chave curta demais
    [InlineData("coruja-family://setup?url=https://a.co&key=esta-chave-tem-tamanho-suficiente-ok&elder=")] // elder vazio
    [InlineData("coruja-family://other?url=https://a.co&key=esta-chave-tem-tamanho-suficiente-ok&elder=x")] // host errado
    [InlineData("coruja-family://setup?v=2&url=https://a.co&key=esta-chave-tem-tamanho-suficiente-ok&elder=x")] // versão nova
    public void SetupCode_RejeitaEntradasInvalidas(string code)
    {
        Assert.False(CorujaFamilySetupCode.TryParse(code, out _));
    }

    [Fact]
    public void SetupCode_RejeitaHttpForaDeLoopback()
    {
        var code = CorujaFamilySetupCode.Build("http://servidor-na-lan.local", "esta-chave-tem-tamanho-suficiente", "avo");
        Assert.False(CorujaFamilySetupCode.TryParse(code, out _));
        // loopback fica permitido para o desenvolvimento local
        var loop = CorujaFamilySetupCode.Build("http://localhost:8000", "esta-chave-tem-tamanho-suficiente", "avo");
        Assert.True(CorujaFamilySetupCode.TryParse(loop, out _));
    }

    [Fact]
    public void SetupCode_RejeitaUrlComUserinfoOuQuery()
    {
        Assert.False(CorujaFamilySetupCode.TryParse(
            "coruja-family://setup?url=" + Uri.EscapeDataString("https://user@host.co")
            + "&key=esta-chave-tem-tamanho-suficiente&elder=x", out _));
    }

    // ── pré-verificação do catálogo ─────────────────────────────────────

    private static readonly string HexA = new('a', 64);
    private static readonly string HexB = new('b', 64);

    private static RecipeArtifactEntry ValidEntry(string id) =>
        new(id, "https://cdn.example.com/" + id + ".apk", "1.0.0", HexA, HexB);

    private static LicenseClaim ClaimWith(params RecipeArtifactEntry[] entries) =>
        new("install-1",
            new SignedRecipeEnvelope("key", "{}", "sig"),
            entries);

    private static Recipe RecipeWithInstallStep(string artifactParam)
    {
        var json = """
        {
          "schemaVersion": 1,
          "id": "coruja.android",
          "version": "1.0.0",
          "product": "coruja",
          "platforms": ["android"],
          "profiles": [],
          "inputs": [],
          "prechecks": [],
          "steps": [
            {
              "action": "android.install",
              "params": { "artifactId": "__APK__" },
              "label": "maint.snap.uptime",
              "onFail": "stop",
              "timeoutMs": 8000
            }
          ],
          "title": "maint.title",
          "summary": "maint.desc",
          "estimatedSeconds": 15
        }
        """.Replace("__APK__", artifactParam, StringComparison.Ordinal);
        return RecipeLoader.Load(json);
    }

    [Fact]
    public void Preflight_CatalogoValidoPassa()
    {
        var recipe = RecipeWithInstallStep("coruja-apk");
        var result = InstallCatalogPreflightChecker.Validate(recipe, ClaimWith(ValidEntry("coruja-apk")));
        Assert.True(result.Ok);
    }

    [Fact]
    public void Preflight_ArtefactoEmFaltaNaoAbrePlano()
    {
        var recipe = RecipeWithInstallStep("coruja-apk");
        var result = InstallCatalogPreflightChecker.Validate(recipe, ClaimWith());
        Assert.False(result.Ok);
        Assert.Equal("install.catalog.artifactmissing", result.MessageKey);
        Assert.Contains("coruja-apk", result.TechnicalDetail);
    }

    [Fact]
    public void Preflight_UrlHttpNaoLoopbackRejeitadaSemContornos()
    {
        // a validação NÃO é enfraquecida: http fora de loopback é motivo de
        // indisponibilidade, nunca um download aceite
        var recipe = RecipeWithInstallStep("coruja-apk");
        var bad = new RecipeArtifactEntry("coruja-apk", "http://cdn.example.com/apk.apk", "1.0.0", HexA, HexB);
        var result = InstallCatalogPreflightChecker.Validate(recipe, ClaimWith(bad));
        Assert.False(result.Ok);
        Assert.Equal("install.catalog.server", result.MessageKey);
        Assert.NotEqual("install.catalog.server", L10n.T("install.catalog.server"));
    }

    [Fact]
    public void Preflight_SemEnvelopeNaoAbrePlano()
    {
        var recipe = RecipeWithInstallStep("coruja-apk");
        var claim = new LicenseClaim("install-1", null, [ValidEntry("coruja-apk")]);
        var result = InstallCatalogPreflightChecker.Validate(recipe, claim);
        Assert.False(result.Ok);
        Assert.Equal("install.catalog.recipe", result.MessageKey);
    }

    [Fact]
    public void Preflight_ArtefactosPorResolverSaoIndisponibilidade()
    {
        var recipe = RecipeWithInstallStep("{input:apk}");
        var result = InstallCatalogPreflightChecker.Validate(recipe, ClaimWith(ValidEntry("coruja-apk")));
        Assert.False(result.Ok);
        Assert.Equal("install.catalog.recipe", result.MessageKey);
    }

    [Fact]
    public void Preflight_RequiredArtifactIdsListaReferenciados()
    {
        var recipe = RecipeWithInstallStep("coruja-apk");
        Assert.Equal(["coruja-apk"], InstallCatalogPreflightChecker.RequiredArtifactIds(recipe));
    }

    // ── classificação dos erros para mensagens simples ──────────────────

    [Theory]
    [InlineData("SHA-256 do artefacto diferente do catálogo", "recipe.error.catalog")]
    [InlineData("url-not-https: o artefacto tem de vir por https", "recipe.error.catalog")]
    [InlineData("certificado do APK diferente do catálogo", "recipe.error.catalog")]
    [InlineData("A receita recebida falhou a assinatura", "recipe.error.catalog")]
    [InlineData("HttpRequestException: timeout ao descarregar", "recipe.error.network")]
    [InlineData("A ligação à rede falhou", "recipe.error.network")]
    [InlineData("device not found", "recipe.error.device")]
    [InlineData("adb: device offline", "recipe.error.device")]
    [InlineData("o aparelho ligado não é o mesmo", "recipe.error.device")]
    [InlineData("qualquer outra coisa inesperada", "recipe.error.generic")]
    public void Classificacao_CadaErroTemFraseSimples(string tecnico, string chaveEsperada)
    {
        Assert.Equal(chaveEsperada, RecipeRunViewModel.CorujaSimpleErrorKey(tecnico));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void EstimativaSemDuracaoFicaVazia(int segundos) =>
        Assert.Equal("", RecipeRunViewModel.CorujaEstimate(segundos));

    [Theory]
    [InlineData(1)]
    [InlineData(59)]
    public void EstimativaCurtaUsaMenosDeUmMinuto(int segundos) =>
        Assert.Equal(L10n.T("coruja.run.short"), RecipeRunViewModel.CorujaEstimate(segundos));

    [Theory]
    [InlineData(60, 1)]
    [InlineData(61, 2)]
    [InlineData(119, 2)]
    [InlineData(120, 2)]
    [InlineData(121, 3)]
    public void EstimativaArredondaMinutosParaCima(int segundos, int minutos) =>
        Assert.Equal(L10n.F("coruja.run.minutes", minutos), RecipeRunViewModel.CorujaEstimate(segundos));
    // ── ViewModel: campos manuais só no Técnico, código no resto ────────

    private const string CorujaCloudManifest = """
    {
      "schemaVersion": 1,
      "id": "test.vm.coruja.cloud",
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
          "params": { "property": "ro.teste" },
          "label": "maint.snap.uptime",
          "onFail": "stop",
          "timeoutMs": 8000
        }
      ],
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 15
    }
    """;

    private const string CorujaFailingWriteManifest = """
    {
      "schemaVersion": 1,
      "id": "test.vm.coruja.writefail",
      "version": "1.0.0",
      "product": "coruja",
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

    [Fact]
    public async Task Balcao_VeCodigoEmVezDosCamposManuais()
    {
        using var harness = new Harness();
        var vm = harness.NewVm(CorujaCloudManifest, profile: UserProfile.Balcao);

        Assert.True(vm.UsesFamilySetupCode);
        // os três campos manuais saíram da lista — fica só o booleano
        Assert.DoesNotContain(vm.InputRows, r => r.Input.LabelKey == "coruja.input.cloud.url");
        Assert.DoesNotContain(vm.InputRows, r => r.Input.LabelKey == "coruja.input.cloud.key");
        Assert.DoesNotContain(vm.InputRows, r => r.Input.LabelKey == "coruja.input.cloud.elder");
        Assert.Contains(vm.InputRows, r => r.Input.LabelKey == "coruja.input.cloud.enabled");
        await vm.InitializeAsync();
    }

    [Fact]
    public async Task Tecnico_MantemCamposManuais()
    {
        using var harness = new Harness();
        var vm = harness.NewVm(CorujaCloudManifest, profile: UserProfile.Tecnico);

        Assert.False(vm.UsesFamilySetupCode);
        Assert.Contains(vm.InputRows, r => r.Input.LabelKey == "coruja.input.cloud.url");
        Assert.Contains(vm.InputRows, r => r.Input.LabelKey == "coruja.input.cloud.key");
        Assert.Contains(vm.InputRows, r => r.Input.LabelKey == "coruja.input.cloud.elder");
        await vm.InitializeAsync();
    }

    [Fact]
    public async Task CodigoEmFaltaComNuvemLigadaBloqueiaComMotivoSimples()
    {
        using var harness = new Harness();
        var vm = harness.NewVm(CorujaCloudManifest, profile: UserProfile.Balcao);
        await vm.InitializeAsync();

        await vm.ContinueFromInputsAsync();
        Assert.Equal(RecipeRunViewState.Inputs, vm.State); // não avançou
        Assert.Equal(L10n.T("coruja.input.cloud.setupcode.missing"), vm.FamilySetupCodeError);
    }

    [Fact]
    public async Task CodigoInvalidoBloqueiaComMotivoSimples()
    {
        using var harness = new Harness();
        var vm = harness.NewVm(CorujaCloudManifest, profile: UserProfile.Balcao);
        await vm.InitializeAsync();

        vm.FamilySetupCode = "isto não é um código";
        await vm.ContinueFromInputsAsync();
        Assert.Equal(RecipeRunViewState.Inputs, vm.State);
        Assert.Equal(L10n.T("coruja.input.cloud.setupcode.invalid"), vm.FamilySetupCodeError);
    }

    [Fact]
    public async Task CodigoValidoPassaParaOPlano()
    {
        using var harness = new Harness();
        var vm = harness.NewVm(CorujaCloudManifest, profile: UserProfile.Balcao);
        await vm.InitializeAsync();

        vm.FamilySetupCode = CorujaFamilySetupCode.Build(
            "https://abc.supabase.co", "esta-chave-tem-tamanho-suficiente", "avo-maria");
        await vm.ContinueFromInputsAsync();
        Assert.Null(vm.FamilySetupCodeError);
        Assert.Equal(RecipeRunViewState.Plan, vm.State);
    }

    [Fact]
    public async Task NuvemDesligadaNaoPedeCodigo()
    {
        using var harness = new Harness();
        var vm = harness.NewVm(CorujaCloudManifest, profile: UserProfile.Balcao);
        await vm.InitializeAsync();

        foreach (var row in vm.InputRows.Where(r => r.Input.LabelKey == "coruja.input.cloud.enabled"))
            row.BoolValue = false;
        await vm.ContinueFromInputsAsync();
        Assert.Null(vm.FamilySetupCodeError);
        Assert.Equal(RecipeRunViewState.Plan, vm.State);
    }

    // ── erros do fim da execução: simples por fora, técnico no detalhe ──

    [Fact]
    public async Task FalhaNaLeitura_MensagemSimplesComDetalheERetentativa()
    {
        using var harness = new Harness { FailGetprop = true };
        var vm = harness.NewVm(CorujaCloudManifest, profile: UserProfile.Balcao);
        vm.FamilySetupCode = CorujaFamilySetupCode.Build(
            "https://abc.supabase.co", "esta-chave-tem-tamanho-suficiente", "avo-maria");
        await vm.InitializeAsync();
        await vm.ContinueFromInputsAsync();
        await vm.StartAsync();
        // a entrega dos eventos é assíncrona — esperar a convergência
        await WaitFor(() => vm.State == RecipeRunViewState.End);

        Assert.Equal(RecipeRunStatus.Failed, vm.Result?.Status);
        Assert.Equal(L10n.T("recipe.end.failed.simple"), vm.EndSummary);
        Assert.NotNull(vm.EndErrorSimple);
        Assert.DoesNotContain("exit", vm.EndErrorSimple, StringComparison.OrdinalIgnoreCase);
        // o texto técnico existe mas fica no detalhe
        Assert.NotNull(vm.EndErrorDetail);
        // só leitura falhada — a repetição é segura
        Assert.True(vm.CanRetryFailure);
        vm.RequestRetry();
        Assert.True(vm.RetryRequested);
    }

    [Fact]
    public async Task FalhaNaEscrita_NuncaGanhaBotaoDeRepetir()
    {
        using var harness = new Harness { FailUninstall = true };
        var vm = harness.NewVm(CorujaFailingWriteManifest, profile: UserProfile.Balcao);
        await vm.InitializeAsync();
        await vm.ContinueFromInputsAsync();
        var run = vm.StartAsync();
        var deadline = Environment.TickCount64 + 8000;
        while (!vm.HasPendingConfirmation && Environment.TickCount64 < deadline)
            await Task.Delay(20);
        vm.ResolveConfirmation(true);
        try { await run; } catch (OperationCanceledException) { }
        await WaitFor(() => vm.State == RecipeRunViewState.End);

        Assert.Equal(RecipeRunStatus.Failed, vm.Result?.Status);
        Assert.False(vm.CanRetryFailure);
        vm.RequestRetry();
        Assert.False(vm.RetryRequested); // sem efeito — a escrita falhou a meio
        Assert.NotNull(vm.EndErrorSimple);
    }

    [Fact]
    public async Task ReceitaNaoCoruja_MantemResumoAntigo()
    {
        using var harness = new Harness { FailGetprop = true };
        var manifest = CorujaCloudManifest.Replace("\"product\": \"coruja\"", "\"product\": null", StringComparison.Ordinal)
            .Replace("\"id\": \"test.vm.coruja.cloud\"", "\"id\": \"test.vm.nao.coruja\"", StringComparison.Ordinal);
        var vm = harness.NewVm(manifest, profile: UserProfile.Balcao);
        await vm.InitializeAsync();
        await vm.ContinueFromInputsAsync();
        await vm.StartAsync();
        await WaitFor(() => vm.State == RecipeRunViewState.End);

        Assert.Null(vm.EndErrorSimple);
        Assert.StartsWith(L10n.T("recipe.end.failed").Split("{0}")[0], vm.EndSummary);
    }

    [Fact]
    public async Task RegistoLegivelListaPassosEEstados()
    {
        using var harness = new Harness();
        var vm = harness.NewVm(CorujaCloudManifest, profile: UserProfile.Balcao);
        vm.FamilySetupCode = CorujaFamilySetupCode.Build(
            "https://abc.supabase.co", "esta-chave-tem-tamanho-suficiente", "avo-maria");
        await vm.InitializeAsync();
        await vm.ContinueFromInputsAsync();
        await vm.StartAsync();
        await WaitFor(() => vm.State == RecipeRunViewState.End);

        var log = vm.BuildReadableLog();
        Assert.Contains(log, l => l.Contains("ro.teste") || l.Contains("uptime") || l.Contains("01."));
        // nunca expõe a chave da nuvem — o registo legível não lista inputs
        Assert.DoesNotContain(log, l => l.Contains("esta-chave-tem-tamanho-suficiente"));
    }

    private static async Task WaitFor(Func<bool> condition, int timeoutMs = 8000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition() && Environment.TickCount64 < deadline)
            await Task.Delay(20);
        Assert.True(condition(), "a condição não convergiu no tempo esperado");
    }

    // ── harness mínimo no padrão do RecipeRunViewModelTests ─────────────

    private sealed class FakeUi : IRecipeRunUi
    {
        public Task<bool> ConfirmStopWhileRunningAsync(bool beforePointOfNoReturn) => Task.FromResult(true);
        public void OpenAuditLog() { }
    }

    private sealed class Harness : IDisposable
    {
        private readonly DirectoryInfo _dir;

        public Harness()
        {
            _dir = Directory.CreateTempSubdirectory("oficinadiag-ux-");
            var adb = Path.Combine(_dir.FullName, "adb.exe");
            File.WriteAllText(adb, "fake");
            Journal = new RecipeRunJournal(Path.Combine(_dir.FullName, "recipe-runs.jsonl"));
            var exec = new DeviceExec(adb, null, Runner);
            Engine = new RecipeEngine(exec, licenseGate: new TestLicenseGate(), journal: Journal, probe: new Probe());
            Request = new RecipeRunRequest
            {
                TargetSerial = "SERIAL1",
                Model = "modelo-teste",
                Platform = RecipePlatform.Android,
            };
        }

        public RecipeEngine Engine { get; }
        public RecipeRunJournal Journal { get; }
        public RecipeRunRequest Request { get; }
        public bool FailGetprop { get; set; }
        public bool FailUninstall { get; set; }

        public RecipeRunViewModel NewVm(string manifest, UserProfile profile)
        {
            var recipe = RecipeLoader.Load(manifest);
            return new RecipeRunViewModel(recipe, Engine, Journal, Request, new FakeUi(), profile: profile);
        }

        private ToolProcessResult Runner(string exe, IReadOnlyList<string> args, int timeoutMs,
            CancellationToken ct, System.Text.Encoding? encoding)
        {
            var line = string.Join(' ', args);
            if (FailUninstall && line.Contains("pm uninstall", StringComparison.Ordinal))
                return new ToolProcessResult("", "Failure [DELETE_FAILED_INTERNAL_ERROR]", 1, false, false, true);
            if (FailGetprop && line.Contains("ro.teste", StringComparison.Ordinal))
                return new ToolProcessResult("", "error: device not found", 1, false, false, true);
            return new ToolProcessResult("", "", 0, false, false, true);
        }

        public void Dispose()
        {
            try { _dir.Delete(true); } catch { }
        }
    }

    /// <summary>As receitas pagas de teste passam no claim sem Cloud — o que
    /// se prova aqui é a apresentação dos erros, não o licenciamento.</summary>
    private sealed class TestLicenseGate : ILicenseGate
    {
        public Task<LicenseClaim> ClaimAsync(Recipe recipe, string deviceKey, CancellationToken ct = default) =>
            Task.FromResult(new LicenseClaim("install-teste", null, [], Free: true));
        public Task CompleteAsync(LicenseClaim claim, CancellationToken ct = default) => Task.CompletedTask;
        public Task AbortAsync(LicenseClaim claim, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Probe : IRecipeDeviceProbe
    {
        public Task<string?> GetPresentTargetAsync(string expectedTarget, CancellationToken ct = default) =>
            Task.FromResult<string?>(expectedTarget);
    }
}
