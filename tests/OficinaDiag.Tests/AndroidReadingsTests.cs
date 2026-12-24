using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// Leituras Android que davam conclusões erradas. Os textos imitam a saída
/// real do adb, com valores fictícios.
/// </summary>
[Collection(SerialCollection.Name)]
public sealed class AndroidReadingsTests
{
    private const string BatteryDump = """
        Current Battery Service state:
          AC powered: false
          USB powered: true
          Max charging current: 500000
          Max charging voltage: 5000000
          Charge counter: 3120000
          status: 2
          health: 2
          present: true
          level: 78
          scale: 100
          voltage: 4187
          temperature: 291
          technology: Li-ion
        """;

    private static DeviceExecResult Result(string? stdout, int? exit = 0, bool completed = true) =>
        new() { Started = true, Completed = completed, ExitCode = exit, StandardOutput = stdout };

    private static async Task<DeviceReport> Scan(Func<string, ToolProcessResult> answer)
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-leituras-");
        try
        {
            var adb = Path.Combine(dir.FullName, "adb.exe");
            File.WriteAllText(adb, "fake");
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) => answer(string.Join(' ', arguments)));
            return await new AndroidCollector(exec, securityAudit: false, bugreportConsent: false)
                .CollectAsync("SERIALLEITURAS1", CancellationToken.None, null);
        }
        finally { dir.Delete(true); }
    }

    private static ToolProcessResult Ok(string stdout) => new(stdout, "", 0, false, false, true);
    private static ToolProcessResult Failed(string stdout) => new(stdout, "erro", 1, false, false, true);

    // ── tensão ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task TensaoEADaBateriaENaoADoCarregador(string newline)
    {
        var dump = BatteryDump.ReplaceLineEndings(newline);
        var report = await Scan(line => Ok(line.EndsWith("dumpsys battery", StringComparison.Ordinal) ? dump : ""));

        var volts = report.Results["battery.voltage"];
        Assert.Equal("info", volts.Status);
        Assert.Contains("19 V", volts.Value);
        Assert.Equal("78%", report.Results["battery.level"].Value);
        Assert.Equal("pass", report.Results["battery.health"].Status);
    }

    [Fact]
    public void SemLinhaDaBateriaNaoSeUsaADoCarregador() =>
        Assert.Null(AdbParsing.BatteryField("  Max charging voltage: 5000000\n", "voltage"));

    [Theory]
    [InlineData(3300, "warn")]
    [InlineData(4187, "info")]
    [InlineData(4480, "info")]
    [InlineData(4700, "warn")]
    public void TensaoAceitaCelulasAtuaisCheias(double mv, string status) =>
        Assert.Equal(status, AndroidDecisions.BatteryVoltage(mv).Status);

    // ── leitura falhada ─────────────────────────────────────────────────

    [Fact]
    public void SaidaSoContaQuandoOComandoAcabouBem()
    {
        Assert.Equal("texto", AndroidCollector.ReadableOutput(Result("texto")));
        Assert.Equal("", AndroidCollector.ReadableOutput(Result("")));
        Assert.Null(AndroidCollector.ReadableOutput(Result("texto", exit: 1)));
        Assert.Null(AndroidCollector.ReadableOutput(Result("texto", exit: null, completed: false)));
        Assert.Null(AndroidCollector.ReadableOutput(Result(
            "Accounts: 0\n*** SERVICE 'account' DUMP TIMEOUT (10000ms) EXPIRED ***\n")));
        // Núcleos desligados deixam o ciclo sair com erro: as outras linhas valem.
        Assert.Equal("1804800\n", AndroidCollector.ReadableOutput(Result("1804800\n", exit: 1), allowPartial: true));
        Assert.Null(AndroidCollector.ReadableOutput(Result("1804800\n", exit: null, completed: false), allowPartial: true));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Permission Denial: can't dump DevicePolicyManagerService\n")]
    public void SemRespostaDoServicoNaoSeSabeSeHaGestao(string? dump)
    {
        Assert.Null(AdbParsing.HasDeviceOwner(dump));
        Assert.Equal("skipped", AndroidDecisions.Mdm(AdbParsing.HasDeviceOwner(dump)).Status);
    }

    [Fact]
    public void ServicoQueRespondeSemDonoProvaQueNaoHaGestao() =>
        Assert.False(AdbParsing.HasDeviceOwner(
            "Current Device Policy Manager state:\n  Immutable state:\n    mHasFeature=true\n"));

    [Fact]
    public async Task ScanComLeiturasFalhadasNaoDaNadaComoBom()
    {
        var report = await Scan(_ => Failed("Current Device Policy Manager state:\nAccounts: 0\n"));

        foreach (var key in new[] { "security.mdm", "security.accounts", "sensors", "logs.crashes" })
            Assert.Equal("skipped", report.Results[key].Status);
        Assert.DoesNotContain(report.Results, r => r.Key != "scan" && r.Value.Status == "pass");
    }

    [Fact]
    public async Task SemLogcatAsFalhasDeAppsVemDaOutraLista()
    {
        var report = await Scan(line =>
            line.Contains("logcat") ? Failed("")
            : line.Contains("dropbox") ? Ok("   3 data_app_anr\n   2 data_app_crash\n   5 system_app_crash\n")
            : Ok(""));

        var crashes = report.Results["logs.crashes"];
        Assert.Equal("warn", crashes.Status);
        Assert.Equal(DeviceValueText.CrashCountsText(2, 3, 5), crashes.Value);
    }

    // ── cartão SIM ──────────────────────────────────────────────────────

    [Theory]
    [InlineData("LOADED,ABSENT", "info")]
    [InlineData("PIN_REQUIRED", "warn")]
    [InlineData("PERM_DISABLED", "warn")]
    [InlineData("NETWORK_LOCKED", "fail")]
    [InlineData("LOADED, CARD_RESTRICTED", "fail")]
    [InlineData("PERM_DISABLED,NETWORK_LOCKED", "fail")]
    public void SoOBloqueioDeOperadoraReprovaOTelemovel(string state, string status) =>
        Assert.Equal(status, AndroidDecisions.Sim(state, null)!.Value.Status);

    [Fact]
    public void CartaoInutilizadoNaoSeConfundeComOperadora()
    {
        Assert.Contains("trocado", AndroidDecisions.Sim("PERM_DISABLED", null)!.Value.Note);
        Assert.Equal("cartão bloqueado de vez", DeviceValueText.Simple("device.sim", "PERM_DISABLED"));
        Assert.Null(AndroidDecisions.Sim(null, "Operadora"));
        Assert.Null(AndroidDecisions.Sim(",", "Operadora"));
    }

    [Theory]
    [InlineData(",", "")]
    [InlineData("Rede A,", "operadora: Rede A")]
    [InlineData("Rede A,Rede B", "operadora: Rede A, Rede B")]
    public void OperadoraComDoisCartoesNaoFicaVazia(string carrier, string note) =>
        Assert.Equal(note, AndroidDecisions.Sim("LOADED,ABSENT", carrier)!.Value.Note);

    // ── gestão remota ───────────────────────────────────────────────────

    private static string Policy(string owner, bool organization) => $"""
        Current Device Policy Manager state:
          {owner}
            admin=ComponentInfo{"{"}com.exemplo.gestao/com.exemplo.gestao.Admin{"}"}
            isOrganizationOwnedDevice={(organization ? "true" : "false")}
        """;

    [Theory]
    [InlineData("Device Owner: ", true, "warn")]
    [InlineData("Profile Owner (User 10): ", true, "warn")]      // da empresa, com perfil pessoal
    [InlineData("Profile Owner (User 10): ", false, "skipped")]  // perfil de trabalho num pessoal
    [InlineData("Pending System Update: ", false, "pass")]
    public void GestaoDistingueEmpresaDePerfilPessoal(string owner, bool organization, string status)
    {
        var dump = Policy(owner, organization);
        Assert.Equal(status, AndroidDecisions.Mdm(
            AdbParsing.HasDeviceOwner(dump), AdbParsing.HasProfileOwner(dump)).Status);
    }

    // ── temperaturas ────────────────────────────────────────────────────

    [Theory]
    [InlineData("soc:88\ncpu-0-0:38500\n", 38.5)]
    [InlineData("socd:12\n", null)]
    [InlineData("soc:40250\n", 40.25)]
    [InlineData("soc-thermal:41000\n", 41.0)]
    public void PercentagemDeCargaNaoETemperatura(string zones, double? expected) =>
        Assert.Equal(expected, AdbParsing.ParseSocTemp(zones));

    [Theory]
    [InlineData("148", 14.8)]
    [InlineData("350", 35.0)]
    [InlineData("99", 9.9)]
    [InlineData("71", 7.1)]
    [InlineData("70", 70.0)]
    [InlineData("28", 28.0)]
    public void TemperaturaBaixaDaBateriaNaoSobeDezVezes(string raw, double expected) =>
        Assert.Equal(expected, AdbParsing.ParseBatteryProbe($"_\n_\n{raw}\n_\n_\n").TempC);

    // ── bateria cheia ───────────────────────────────────────────────────

    private static PowerSessionResult Charge(int percent, int ma, bool charging) =>
        PowerAnalyzer.Analyze(Enumerable.Range(0, 12)
            .Select(i => new PowerSample(i * 5, i < 4 ? 1 : i < 8 ? 2 : 3, ma, 4.3, 30, percent, charging, null))
            .ToList());

    [Theory]
    [InlineData(100, 0, true)]     // cheia
    [InlineData(97, 100, true)]    // a acabar de encher, já com pouca corrente
    [InlineData(98, 250, false)]   // cheia, a viver da bateria até voltar a carregar
    [InlineData(80, 0, false)]     // parada no limite de carga
    public void BateriaCheiaNaoEPortaAvariada(int percent, int ma, bool charging)
    {
        var r = Charge(percent, ma, charging);
        Assert.Equal("skipped", r.ChargeStatus);
        Assert.Equal("—", r.ChargeValue);
        Assert.Contains("bateria cheia", r.ChargeDetail);
    }

    [Theory]
    [InlineData(50, 0, false)]     // a meio e não entra carga
    [InlineData(80, 300, false)]   // no nível do limite, mas a gastar a sério
    [InlineData(50, 100, true)]    // a meio e quase não entra carga
    public void PortaFracaContinuaAAvisar(int percent, int ma, bool charging) =>
        Assert.Equal("warn", Charge(percent, ma, charging).ChargeStatus);

    [Fact]
    public void CargaNormalComBateriaQuaseCheiaContinuaMedida() =>
        Assert.Equal("info", Charge(96, 480, true).ChargeStatus);
}
