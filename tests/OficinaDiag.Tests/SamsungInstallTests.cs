using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Firmware;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Instalar o sistema: só com o sim, só apaga se foi isso que se escolheu, e só vale com a versão lida no telemóvel.</summary>
public sealed class SamsungInstallTests : IDisposable
{
    private static readonly SamsungTarget Target =
        new("SM-A105FN", "TPH", "A105FNXXS9CWB1/A105FNOXM9CWB1/A105FNXXS9CWB1/A105FNXXS9CWB1");

    private readonly string _dir = Directory.CreateTempSubdirectory("diag-instalar-").FullName;
    private readonly List<string[]> _runs = [];
    private readonly List<string> _commands = [];
    private readonly List<SamsungInstallStep> _steps = [];
    private int _waiting;
    private string _battery = "80";
    private string _build = "A105FNXXS9CWB1";
    private bool _entersMode = true;
    // Como num telemóvel real: não é o número que o Android mostra.
    private const string Unit = "CUG100TESTE";
    private string _detected = Unit;

    public SamsungInstallTests()
    {
        var exe = Path.Combine(_dir, PackagePaths.SamsungToolRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllText(exe, "");
        var folder = Path.Combine(_dir, "systems", Target.Version.Replace('/', '_') + "_TPH");
        Directory.CreateDirectory(folder);
        foreach (var part in SamsungDownload.Parts) File.WriteAllText(Path.Combine(folder, part + "_X.tar.md5"), "x");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static ToolProcessResult Exit(int code, string output = "", string error = "") => new(output, error, code, false, false, true);

    private Task<DeviceExecResult> Phone(DeviceCommand command, int ms, CancellationToken ct)
    {
        var line = string.Join(' ', command.Arguments);
        // Como no programa: um comando pedido depois de parar não chega a correr.
        if (ct.IsCancellationRequested) return Task.FromResult(new DeviceExecResult { Started = true, Cancelled = true });
        _commands.Add(line);
        if (line.Contains("boot_completed") && _refusals-- > 0)
            return Task.FromResult(new DeviceExecResult { Started = true, Completed = true, ExitCode = 1, StandardOutput = "", StandardError = "adb.exe: device unauthorized." });
        if (line == "reboot download" && _entersMode) _waiting++;
        var text = line.Contains("battery") ? $"  level: {_battery}\n" : line.Contains("boot_completed") ? "1\n" : _build + "\n";
        return Task.FromResult(new DeviceExecResult { Started = true, Completed = true, ExitCode = 0, StandardOutput = text });
    }

    private SamsungInstall Install(Func<ToolProcessResult>? flash = null, string model = "SM-A105FN") =>
        new(_dir, Phone, Path.Combine(_dir, "systems"))
        {
            InDownloadMode = () => _waiting,
            Clock = () => _time,
            Wait = async (time, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                if (_waitTakesTime) Interlocked.Add(ref _time, (long)time.TotalMilliseconds);
                await Task.Yield();
            },
            Run = (arguments, _, pulse) =>
            {
                lock (_runs) _runs.Add([.. arguments]);
                return arguments[0] == "detect" ? Exit(0, $$"""{"modelName":"{{model}}","serialNumber":"{{_detected}}"}""")
                    : _pulses is { } check ? check(pulse!) : flash?.Invoke() ?? Exit(0, "Beginning session...");
            },
        };

    private Task<SamsungInstallOutcome> Go(SamsungInstall install, SamsungTarget? target, bool yes = true, bool? same = null, CancellationToken ct = default) =>
        install.RunAsync(target, (_, _) => Task.FromResult(yes),
            (_, _) => Task.FromResult(same ?? throw new Xunit.Sdk.XunitException("o modelo leu-se ou acabou de se reiniciar")), now => { if (!_steps.Contains(now.Step)) _steps.Add(now.Step); _seen.Add(now); }, ct);

    private Func<Func<ToolPulse, bool>, ToolProcessResult>? _pulses;
    private long _time;
    private int _refusals;
    private bool _waitTakesTime;
    private readonly List<SamsungInstallProgress> _seen = [];

    private bool Flashed => _runs.Any(r => r[0] == "flash");

    [Fact]
    public async Task ComOSim_InstalaAsQuatroPartes_ELeAVersaoNoFim()
    {
        var install = Install();
        Assert.Equal(SamsungInstallOutcome.Installed, await Go(install, Target));
        Assert.False(install.Pending);
        var flash = _runs.Single(r => r[0] == "flash");
        Assert.Equal(["flash", "-b", "-a", "-c", "-s"], flash.Where(a => a == "flash" || a.StartsWith('-')));
        Assert.StartsWith("BL_", Path.GetFileName(flash[2]));
        Assert.StartsWith("AP_", Path.GetFileName(flash[4]));
        Assert.StartsWith("CP_", Path.GetFileName(flash[6]));
        // A outra parte com este nome apaga os dados.
        Assert.StartsWith("HOME_CSC_", Path.GetFileName(flash[8]));
        Assert.Equal([SamsungInstallStep.EnteringDownloadMode, SamsungInstallStep.Checking, SamsungInstallStep.Starting], _steps);
    }

    [Fact]
    public async Task ApagarTudo_TrocaAUltimaParte_ConfirmaAFerramenta_ENaoDizQueLeuAVersao()
    {
        var install = Install();
        Assert.Equal(SamsungInstallOutcome.Erased, await Go(install, Target with { Erase = true }));
        Assert.False(install.Pending);
        Assert.False(install.PendingErase);
        var flash = _runs.Single(r => r[0] == "flash");
        // Sem «--force» a ferramenta fica a perguntar numa consola que ninguém vê (visto no A10 real).
        Assert.Equal(["flash", "-b", "-a", "-c", "-s", "--force"], flash.Where(a => a == "flash" || a.StartsWith('-')));
        Assert.StartsWith("CSC_", Path.GetFileName(flash[8]));
        Assert.DoesNotContain(_commands, c => c.Contains("boot_completed"));
    }

    [Theory]
    [InlineData(true, "CSC_")]
    [InlineData(false, "HOME_CSC_")]
    public async Task Continuar_FicaComAEscolhaQueTeveOSim(bool erase, string part)
    {
        _entersMode = false;
        var install = Install();
        Assert.Equal(SamsungInstallOutcome.NoDownloadMode, await Go(install, Target with { Erase = erase }));
        Assert.Equal(erase, install.PendingErase);
        _waiting = 1;
        await Go(install, null, yes: false);
        var flash = _runs.Single(r => r[0] == "flash");
        Assert.StartsWith(part, Path.GetFileName(flash[8]));
        Assert.Equal(erase, flash.Contains("--force"));
    }

    [Fact]
    public async Task SemOSim_OuComPoucaBateria_NemReinicia()
    {
        Assert.Equal(SamsungInstallOutcome.Declined, await Go(Install(), Target, yes: false));
        _battery = "49";
        Assert.Equal(SamsungInstallOutcome.LowBattery, await Go(Install(), Target));
        _battery = "";
        Assert.Equal(SamsungInstallOutcome.LowBattery, await Go(Install(), Target));
        Assert.DoesNotContain("reboot download", _commands);
        Assert.Empty(_runs);
    }

    [Fact]
    public async Task SemFicheiros_NaoPergunta()
    {
        Directory.Delete(Path.Combine(_dir, "systems"), recursive: true);
        Assert.Equal(SamsungInstallOutcome.NoFiles, await Go(Install(), Target));
        Assert.Empty(_commands);
    }

    [Fact]
    public async Task OutroTelemovelAEspera_OuDeOutroModelo_NaoLevaOSistemaDeste()
    {
        _waiting = 1;
        Assert.Equal(SamsungInstallOutcome.OtherPhone, await Go(Install(), Target));
        _waiting = 0;
        Assert.Equal(SamsungInstallOutcome.WrongPhone, await Go(Install(model: "SM-A515F"), Target));
        Assert.False(Flashed);
    }

    [Fact]
    public async Task OutroSamsungDuranteOPedidoDeConfirmacao_NaoReiniciaNemAutorizaContinuar()
    {
        var install = Install();
        var result = await install.RunAsync(Target, (_, _) =>
        {
            _waiting = 1;
            return Task.FromResult(true);
        }, (_, _) => throw new InvalidOperationException(), _ => { }, default);
        Assert.Equal(SamsungInstallOutcome.OtherPhone, result);
        Assert.False(install.Pending);
        Assert.DoesNotContain("reboot download", _commands);
        Assert.Empty(_runs);
    }

    [Fact]
    public async Task ContinuarComOutroDoMesmoModelo_NaoEscreve_EComOPrimeiroAcaba()
    {
        var interrupted = true;
        var install = Install(() => interrupted ? Exit(1, "Beginning session...", "ERROR: Transfer timed out") : Exit(0, "Beginning session..."));
        Assert.Equal(SamsungInstallOutcome.Interrupted, await Go(install, Target));
        _runs.Clear();
        _detected = "CUG200OUTRO";
        Assert.Equal(SamsungInstallOutcome.UnverifiedPhone, await Go(install, null));
        Assert.False(Flashed);
        Assert.True(install.Pending);
        _detected = Unit;
        interrupted = false;
        Assert.Equal(SamsungInstallOutcome.Installed, await Go(install, null));
    }

    [Fact]
    public async Task SemNumeroNoModoDeInstalacao_InstalaEContinuaPeloModelo()
    {
        _detected = "";
        var interrupted = true;
        var install = Install(() => interrupted ? Exit(1, "Beginning session...", "ERROR: Transfer timed out") : Exit(0, "Beginning session..."));
        Assert.Equal(SamsungInstallOutcome.Interrupted, await Go(install, Target));
        interrupted = false;
        Assert.Equal(SamsungInstallOutcome.Installed, await Go(install, null));
    }

    [Fact]
    public async Task TrocaDuranteAConfirmacaoDaContinuacao_NaoEscreve()
    {
        _entersMode = false;
        var install = Install(model: "");
        Assert.Equal(SamsungInstallOutcome.NoDownloadMode, await Go(install, Target));
        _waiting = 1;
        var result = await install.RunAsync(null, (_, _) => throw new InvalidOperationException(), (_, _) =>
        {
            _detected = "CUG200OUTRO";
            return Task.FromResult(true);
        }, _ => { }, default);
        Assert.Equal(SamsungInstallOutcome.UnverifiedPhone, result);
        Assert.False(Flashed);
    }

    [Fact]
    public async Task SemEntrarNoModo_NaoInstala_EContinuaSemOutroSim()
    {
        _entersMode = false;
        var install = Install();
        Assert.Equal(SamsungInstallOutcome.NoDownloadMode, await Go(install, Target));
        Assert.False(Flashed);
        Assert.True(install.Pending);
        // A pessoa entrou à mão, com os botões.
        _waiting = 1;
        Assert.Equal(SamsungInstallOutcome.Installed, await Go(install, null, yes: false));
    }

    [Fact]
    public async Task ModeloPorLer_SoNumaContinuacaoPerguntaSeEOMesmo()
    {
        // Acabado de reiniciar por nós, era o único: não há dúvida de qual é.
        Assert.Equal(SamsungInstallOutcome.Installed, await Go(Install(model: ""), Target));

        _runs.Clear();
        _waiting = 0;
        _entersMode = false;
        var install = Install(model: "");
        Assert.Equal(SamsungInstallOutcome.NoDownloadMode, await Go(install, Target));
        _waiting = 1;
        Assert.Equal(SamsungInstallOutcome.Declined, await Go(install, null, same: false));
        Assert.False(Flashed);
        Assert.Equal(SamsungInstallOutcome.Installed, await Go(install, null, same: true));
    }

    [Fact]
    public async Task SemNadaAMeio_ContinuarNaoFazNada()
    {
        _waiting = 1;
        Assert.Equal(SamsungInstallOutcome.NoFiles, await Go(Install(), null));
        Assert.Empty(_runs);
    }

    [Theory]
    [InlineData("Beginning session...", "ERROR: Transfer timed out", SamsungInstallOutcome.Interrupted)]
    [InlineData("Beginning session...", "ERROR: failure (FAIL! Auth) [code: -5]", SamsungInstallOutcome.Refused)]
    [InlineData("", "ERROR: MD5 verification failed", SamsungInstallOutcome.NotStarted)]
    public async Task Falhar_DizAteOndeChegou_EDeixaRepetir(string output, string error, SamsungInstallOutcome expected)
    {
        var install = Install(() => Exit(1, output, error));
        Assert.Equal(expected, await Go(install, Target));
        Assert.True(install.Pending);
        Assert.DoesNotContain(_commands, c => c.Contains("boot_completed"));
    }

    [Fact]
    public async Task SemRespostaDaFerramenta_ContaComoInterrompida() =>
        Assert.Equal(SamsungInstallOutcome.Interrupted,
            await Go(Install(() => new(null, "", null, true, false, true)), Target));

    [Fact]
    public async Task PararAMeioDaEscrita_NaoAInterrompe()
    {
        using var stop = new CancellationTokenSource();
        var finished = false;
        var install = Install(() =>
        {
            stop.Cancel();
            Thread.Sleep(50);
            finished = true;
            return Exit(0, "Beginning session...");
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Go(install, Target, ct: stop.Token));
        Assert.True(finished);
        Assert.False(install.Pending);
    }

    [Fact]
    public async Task ArrancarComOutraVersao_NaoContaComoInstalado()
    {
        _build = "A105FNXXS8CVK1";
        Assert.Equal(SamsungInstallOutcome.OtherVersion, await Go(Install(), Target));
    }

    [Fact]
    public async Task DepoisDeArrancar_SePedeAutorizacao_DizSeLogo_EConfirmaQuandoEDada()
    {
        // Visto no A10: a reinstalação esqueceu este computador, e a conversa só dizia que esperava.
        _refusals = 3;
        Assert.Equal(SamsungInstallOutcome.Installed, await Go(Install(), Target));
        Assert.Equal([true, false], _seen.Where(now => now.Step == SamsungInstallStep.Starting).Select(now => now.NeedsPermission));
    }

    [Fact]
    public async Task SeOTelemovelNuncaResponde_AEsperaAcabaNoLimiteDito()
    {
        (_refusals, _waitTakesTime) = (int.MaxValue, true);
        Assert.Equal(SamsungInstallOutcome.NotConfirmed, await Go(Install(), Target));
        Assert.Equal(SamsungInstall.StartMinutes - 1, _seen.Where(now => now.Step == SamsungInstallStep.Starting).Max(now => now.Minutes));
    }

    [Fact]
    public async Task EncravadaAntesDeGravar_EParada_ENaoContaComoInterrompida()
    {
        _pulses = pulse =>
        {
            Assert.True(pulse(new("", 1)));
            _time += SamsungInstallMeter.StuckMs;
            Assert.False(pulse(new("", 1)));
            return Exit(1, "Initializing protocol...");
        };
        Assert.Equal(SamsungInstallOutcome.NotStarted, await Go(Install(), Target));
    }

    [Fact]
    public async Task OPassoAGravar_ChegaAQuemOMostra()
    {
        _pulses = pulse =>
        {
            pulse(new("Beginning session...", 4));
            var limit = DateTime.UtcNow.AddSeconds(10);
            while (!_steps.Contains(SamsungInstallStep.Installing) && DateTime.UtcNow < limit) Thread.Sleep(5);
            return Exit(0, "Beginning session...");
        };
        Assert.Equal(SamsungInstallOutcome.Installed, await Go(Install(), Target));
        Assert.Contains(_seen, now => now is { Step: SamsungInstallStep.Installing, Part: 1, Percent: 0 });
    }

    [Fact]
    public void Medidor_VerificaPrimeiro_DepoisGravaPorPartes_ENuncaDiz100()
    {
        var meter = new SamsungInstallMeter([10, 80, 5, 5], [10, 70, 5, 5], () => _time);
        Assert.True(meter.Read(new("", 50)));
        Assert.Equal(new(SamsungInstallStep.Checking, Percent: 50), meter.Now);
        const string open = "Beginning session...";
        void At(long read, int part, int percent)
        {
            Assert.True(meter.Read(new(open, read)));
            Assert.Equal(new(SamsungInstallStep.Installing, Part: part, Percent: percent), meter.Now);
        }
        At(100, 1, 0);
        At(110, 2, 11);
        At(145, 2, 50);
        At(180, 3, 88);
        At(186, 4, 95);
        At(500, 4, 99);
        // A gravar nunca se corta, nem parada há uma hora.
        _time += 3_600_000;
        At(500, 4, 99);
    }

    [Fact]
    public void Medidor_SemSaberQuantoSeLeu_NaoInventaPercentagem_NemPara()
    {
        var meter = new SamsungInstallMeter([10], [10], () => _time);
        Assert.True(meter.Read(new("", -1)));
        _time += 3_600_000;
        Assert.True(meter.Read(new("", -1)));
        Assert.Null(meter.Now.Percent);
        Assert.True(meter.Read(new("Beginning session...", -1)));
        Assert.Equal(new(SamsungInstallStep.Installing), meter.Now);
    }

    [Fact]
    public void OQueVaiNoPacoteSemSerGravado_NaoContaParaAPercentagem()
    {
        string Pack(string file, params (string Name, byte[] Data)[] entries)
        {
            var path = Path.Combine(_dir, file);
            using (var tar = new System.Formats.Tar.TarWriter(File.Create(path), System.Formats.Tar.TarEntryFormat.Ustar))
                foreach (var (name, data) in entries)
                    tar.WriteEntry(new System.Formats.Tar.UstarTarEntry(System.Formats.Tar.TarEntryType.RegularFile, name)
                    {
                        DataStream = new MemoryStream(data),
                    });
            // Os pacotes oficiais trazem a soma de verificação depois do fim.
            File.AppendAllText(path, "d41d8cd98f00b204e9800998ecf8427e  pacote.tar");
            return path;
        }
        var system = Pack("AP.tar.md5", ("boot.img.lz4", new byte[700]), ("userdata.img.lz4", new byte[2000]),
            ("meta-data/fota.zip", new byte[5000]), ("system.img.lz4", new byte[300]));
        var erase = Pack("CSC.tar.md5", ("cache.img.lz4", new byte[50]));
        var keep = Pack("HOME.tar.md5", ("cache.img.lz4", new byte[50]),
            ("meta-data/download-list.txt", "boot.img\nsystem.img\ncache.img\n"u8.ToArray()));
        Assert.Equal([3000, 50], SamsungInstallMeter.ImageBytes([system, erase]));
        // Ao manter os dados, a parte dos dados não se grava e a percentagem tem de chegar ao fim na mesma.
        Assert.Equal([1000, 50], SamsungInstallMeter.ImageBytes([system, keep]));
    }

    [Fact]
    public void OMesmoTelemovelVistoDuasVezesPeloWindows_EUmSo()
    {
        Assert.Equal(1, SamsungInstall.Phones([@"USB\VID_04E8&PID_685D\1", @"USB\VID_04E8&PID_685D&MI_00\2"]));
        Assert.Equal(1, SamsungInstall.Phones([@"USB\VID_04E8&PID_685D&MI_00\2", @"USB\VID_04E8&PID_685D&MI_01\2"]));
        Assert.Equal(2, SamsungInstall.Phones([@"USB\VID_04E8&PID_685D\1", @"USB\VID_04E8&PID_685D\3"]));
        Assert.Equal(0, SamsungInstall.Phones([]));
    }
}
