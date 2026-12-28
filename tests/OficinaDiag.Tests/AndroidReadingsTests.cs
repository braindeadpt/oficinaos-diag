using System.IO.Compression;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Health;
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

    private static Task<DeviceReport> Scan(Func<string, ToolProcessResult> answer) =>
        WithCollector(answer, c => c.CollectAsync("SERIALLEITURAS1", CancellationToken.None, null));

    private static async Task<T> WithCollector<T>(
        Func<string, ToolProcessResult> answer, Func<AndroidCollector, Task<T>> run)
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-leituras-");
        try
        {
            var adb = Path.Combine(dir.FullName, "adb.exe");
            File.WriteAllText(adb, "fake");
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) => answer(string.Join(' ', arguments)));
            return await run(new AndroidCollector(exec, securityAudit: false, bugreportConsent: false));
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
    public void OPrimeiroSensor_SemPrefixo_TambemConta() => Assert.Equal(2, AdbParsing.CountSensors(
        "Total 2 h/w sensors:\nSensor List:\n0000000000) LIS2DS Accelerometer | STM | ver: 1\n\tcontinuous | minRate=5.00Hz\n0x00000003) GP2AP110S Proximity | SHARP | ver: 1\n0x00000003) active-count = 1; sampling_period(ms) = {66.7}\n\t 1 (ts=53466.05, wall=12-25) -0.5, 9.9,"));

    [Fact]
    public void AProtecaoDaCoruja_NaoEGestaoDeEmpresa()
    {
        Assert.Equal("pass", AndroidDecisions.Mdm(true, owner: "pt.oficinaos.coruja").Status);
        Assert.Equal("warn", AndroidDecisions.Mdm(true, owner: "com.empresa.mdm").Status);
        Assert.Equal("warn", AndroidDecisions.Mdm(true).Status);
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

    [Theory]
    [InlineData("    893 SYSTEM_TOMBSTONE \n", 0, 893, "warn")]    // A10 real, o NFC a falhar
    [InlineData("   5 data_app_native_crash\n   6 SYSTEM_TOMBSTONE \n", 5, 1, "info")]
    [InlineData("   4 system_app_native_crash\n   4 SYSTEM_TOMBSTONE \n", 0, 4, "warn")]
    public async Task ComponenteDeSistemaACairNaoSaiComoZero(string drop, int apps, int system, string status)
    {
        var report = await Scan(line => Ok(line.Contains("dropbox") ? drop : ""));

        var crashes = report.Results["logs.crashes"];
        Assert.Equal(status, crashes.Status);
        Assert.Equal(DeviceValueText.CrashCountsText(apps, 0, system), crashes.Value);
    }

    [Theory]
    [InlineData("    384 >>> com.android.nfc <<<\n", "nfc", 384, 384)]                      // A10 real
    [InlineData("  5 >>> /vendor/bin/hw/android.hardware.nfc@1.2-service <<<\n  2 >>> com.android.nfc <<<\n", "nfc", 7, 7)]
    [InlineData("  6 >>> /system/bin/cameraserver <<<\n  5 >>> /system/bin/surfaceflinger <<<\n", "camera", 6, 11)]
    [InlineData("  5 >>> com.android.nfc <<<\n  5 >>> com.android.bluetooth <<<\n", null, 0, 0)] // sem maioria
    [InlineData("  3 >>> com.android.nfc <<<\n", null, 0, 0)]                               // poucas
    [InlineData("  90 >>> com.exemplo.privada <<<\n", null, 0, 0)]                          // nunca se nomeia
    [InlineData("", null, 0, 0)]
    [InlineData(null, null, 0, 0)]
    public void SoNomeiaUmComponenteConhecidoComMaioria(string? output, string? id, int count, int read)
    {
        var source = CrashSource.FromProcesses(output);

        Assert.Equal(id is null ? null : new CrashSource(id, count, read), source);
        if (source is not null) Assert.Equal(source, CrashSource.Parse($"falhas repetidas, {source.Detail}"));
    }

    [Fact]
    public async Task FalhasRepetidasDizemQueComponenteFalha()
    {
        var asked = 0;
        var system = 893;
        Task<DeviceReport> Read() => Scan(line =>
        {
            if (line.Contains("dumpsys nfc")) return Ok("State: off\n");
            if (!line.Contains("dropbox") || line.Contains("KMSG")) return Ok("");
            if (line.Contains("tail -n 1")) return Ok("2026-12-25 04:27:52\n2026-12-25 04:32:45\n");
            if (!line.Contains("--print")) return Ok($"    {system} SYSTEM_TOMBSTONE \n");
            asked++;
            return Ok("    384 >>> com.android.nfc <<<\n");
        });

        var report = await Read();
        Assert.Equal("warn", report.Results["logs.crashes"].Status);
        Assert.Equal(new CrashSource("nfc", 384, 384) { MinutesSinceLast = 4, Off = true }, CrashSource.Of(report));
        Assert.Equal(1, asked);

        // Sem falhas repetidas não se gasta tempo com a leitura demorada.
        system = 3;
        Assert.Null(CrashSource.Of(await Read()));
        Assert.Equal(1, asked);
    }

    [Theory]
    [InlineData("battery/cycle_count:missing\nbattery/battery_cycle:value:837\n", "", "837", "warn")]
    [InlineData("battery/cycle_count:value:999999999\nbattery/battery_cycle:value:837\n", "", "837", "warn")]
    [InlineData("battery/cycle_count:value:0\nbattery/battery_cycle:value:120\n", "", "120", "info")]
    [InlineData("battery/cycle_count:value:412\nbattery/battery_cycle:value:837\n", "", "412", "info")]
    [InlineData("battery/cycle_count:missing\n", "  mSavedBatteryUsage: 83718\n", "837", "warn")]
    [InlineData("battery/cycle_count:missing\n", "  mSavedBatteryUsage: -1\n", null, "unavailable")]
    public async Task CiclosDaSamsungSaoLidos(string sysfs, string dump, string? cycles, string status)
    {
        var report = await Scan(line => Ok(
            line.EndsWith("dumpsys battery", StringComparison.Ordinal) ? BatteryDump + "\n" + dump
            : line.Contains("cycle_count") ? sysfs : ""));

        var read = report.Results["battery.cycles"];
        Assert.Equal(status, read.Status);
        if (cycles is not null) Assert.Equal(cycles, read.Value);
    }

    [Theory]
    [InlineData("2\n", "warn", "2")]
    [InlineData("0\n", null, null)]        // sem marca não prova que está bom
    [InlineData(null, "skipped", "não lido")]
    public async Task ParagensDoSistemaVemDaLeituraNormal(string? output, string? status, string? value)
    {
        var report = await Scan(line => !line.Contains("SYSTEM_LAST_KMSG") ? Ok("")
            : output is null ? Failed("") : Ok(output));

        var read = report.Results.GetValueOrDefault("logs.panics");
        Assert.Equal(status, read?.Status);
        Assert.Equal(value, read?.Value);
    }

    [Fact]
    public async Task BloqueiosQueSairamDaListaContamPelosFicheiros()
    {
        // A10 real: 965 falhas do NFC empurraram os três bloqueios para fora da lista.
        var report = await Scan(line => Ok(line.Contains("/data/anr") ? "3\n"
            : line.Contains("dropbox") && !line.Contains("KMSG") ? "    965 SYSTEM_TOMBSTONE \n" : ""));

        Assert.Equal(DeviceValueText.CrashCountsText(0, 3, 965), report.Results["logs.crashes"].Value);
    }

    [Fact]
    public async Task BloqueiosDeSistemaNaoContamDuasVezes()
    {
        var report = await Scan(line => line.Contains("dropbox")
            ? Ok("   4 system_app_anr\n   1 system_server_watchdog\n   2 data_app_native_crash\n") : Ok(""));

        var crashes = report.Results["logs.crashes"];
        Assert.Equal("info", crashes.Status);
        Assert.Equal(DeviceValueText.CrashCountsText(2, 4, 1), crashes.Value);
    }

    [Fact]
    public void RelatorioTecnicoContaAsFalhasComDataEHora()
    {
        const string text = """
            2026-12-20 10:11:12 system_server_crash (text, 1200 bytes)
            Process: system_server
            2026-12-20 10:11:12 system_server_crash (text, 1200 bytes)
            2026-12-21 09:00:00 system_app_crash (compressed text, 900 bytes)
            """;
        Assert.Equal((1, 1), Crashes(("bugreport-x.txt", text)));
        // Samsung: o texto principal tem outro nome, dito em main_entry.txt.
        Assert.Equal((1, 1), Crashes(("main_entry.txt", "dumpstate-x.txt\n"), ("dumpstate-x.txt", text)));
        // Com os ficheiros no zip, o texto repete as mesmas falhas.
        Assert.Equal((1, 0), Crashes(("bugreport-x.txt", text),
            ("FS/data/system/dropbox/system_server_crash@1766225472000.txt.gz", "")));
    }

    private static (int System, int Apps) Crashes(params (string Name, string Text)[] files)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        using var read = new ZipArchive(buffer, ZipArchiveMode.Read);
        var counts = BugreportCrashes.CountEntries(read);
        return (counts.SystemCrashes, counts.AppCrashes);
    }

    // ── capacidade, ciclos e corrente ───────────────────────────────────

    [Theory]
    [InlineData("  Estimated battery capacity: 4000 mAh\n", null)]
    [InlineData("  Estimated battery capacity: 4000 mAh\n  Last learned battery capacity: 3120 mAh\n", 3120.0)]
    // Samsung A10 real: o kernel devolve sempre o valor de fábrica.
    [InlineData("  Estimated battery capacity: 3000 mAh\n  Min learned battery capacity: 3300 mAh\n  Max learned battery capacity: 3300 mAh\n", null)]
    [InlineData("  Min learned battery capacity: 3000 mAh\n  Max learned battery capacity: 3200 mAh\n", 3200.0)]
    public void CapacidadeDeFabricaNaoEAprendida(string dump, double? expected) =>
        Assert.Equal(expected, AdbParsing.ParseLearnedCapacity(dump));

    [Fact]
    public async Task ContadorDeCiclosAZeroNaoEBateriaNova()
    {
        var report = await Scan(line => Ok(
            line.EndsWith("dumpsys battery", StringComparison.Ordinal) ? BatteryDump
            : line.Contains("cycle_count") ? "battery/cycle_count:value:0\n" : ""));

        Assert.Equal("unavailable", report.Results["battery.cycles"].Status);
        Assert.Equal("fonte: USB", report.Results["battery.status"].Detail);
    }

    [Fact]
    public async Task CorrentePequenaMantemAUnidadeDoAparelho()
    {
        var current = "-850000";
        var readings = await WithCollector(_ => Ok($"{current}\n4300000\n300\nCharging\n98\n"), async c =>
        {
            var first = await c.ProbeAsync("SERIALCORRENTE1");
            current = "-15000";
            return (first, second: await c.ProbeAsync("SERIALCORRENTE1"), other: await c.ProbeAsync("SERIALCORRENTE2"));
        });

        Assert.Equal(850, readings.first!.Milliamps);
        Assert.Equal(15, readings.second!.Milliamps);
        Assert.Equal(15000, readings.other!.Milliamps); // sem prova da unidade, fica como veio
    }

    [Fact]
    public void SemAvariaNaoEMedidaDeDesgaste()
    {
        Assert.Null(BatteryScore("pass", "good"));
        Assert.Equal(25, BatteryScore("warn", "dead"));

        static int? BatteryScore(string status, string value)
        {
            var report = new DeviceReport { Platform = "android" };
            report.Set("battery.health", status, value);
            return HealthScore.Compute(report).Categories.Single(c => c.Key == "battery").Score;
        }
    }

    // ── identificação ───────────────────────────────────────────────────

    [Theory]
    [InlineData("12345678901234", null)]
    [InlineData("123456789012345", "123456789012345")]
    [InlineData("1234567890123456", "123456789012345")]
    public void ImeiIncompletoNaoRebentaALeitura(string digits, string? expected) =>
        Assert.Equal(expected, AndroidCollector.ParseImei($"0x00000000: 00000000 '{digits}'"));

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
