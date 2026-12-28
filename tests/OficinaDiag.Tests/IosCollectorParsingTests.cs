using OficinaDiag.Reports;
using OficinaDiag.Presentation;
using System.Globalization;
using OficinaDiag.Devices;
using OficinaDiag.Grading;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// B-02/B-03: o plist do `ioreg AppleSmartBattery` tem a célula no dict
/// principal e a telemetria de carga em sub-dicts (AdapterDetails,
/// ChargerData). Ler o sub-dict por cima da célula trocava 4.15 V por 9 V e
/// `IsCharging` por 0 — e a capacidade só existe em `BatteryData`.
/// </summary>
public sealed class IosCollectorParsingTests
{
    // Estrutura real: muitos pares no topo (sem o embrulho key/dict do
    // ioregentry) e os sub-dicts que outrora achatavam por cima.
    private const string Plist = """
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
            <key>Voltage</key><integer>4152</integer>
            <key>IsCharging</key><true/>
            <key>NominalChargeCapacity</key><integer>2450</integer>
            <key>DesignCapacity</key><integer>4323</integer>
            <key>AverageBattSkinTemp</key><real>31.456</real>
            <key>Serial</key><string>F8Y1234567</string>
            <key>AdapterDetails</key>
            <dict>
                <key>Voltage</key><integer>9000</integer>
                <key>Watts</key><integer>20</integer>
                <key>Description</key><string>usb host</string>
                <key>Serial</key><string>ADP999</string>
            </dict>
            <key>ChargerData</key>
            <dict>
                <key>IsCharging</key><integer>0</integer>
            </dict>
        </dict>
        </plist>
        """;

    private static void WithCulture(string name, Action body)
    {
        var old = CultureInfo.CurrentCulture;
        var oldUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(name);
            CultureInfo.CurrentUICulture = new CultureInfo(name);
            body();
        }
        finally
        {
            CultureInfo.CurrentCulture = old;
            CultureInfo.CurrentUICulture = oldUi;
        }
    }

    [Fact]
    public void SubDictsNaoPisamACelula() => WithCulture("pt-PT", () =>
    {
        var io = IosCollector.ParsePlistDict(Plist);

        // 4.152 V da célula, nunca os 9 V do carregador.
        Assert.Equal("4152", io["Voltage"]);
        Assert.NotEqual("9000", io["Voltage"]);
        // `ChargeData.IsCharging = 0` não pode ganhar ao `true` do topo.
        Assert.Equal("true", io["IsCharging"]);
        Assert.Equal("F8Y1234567", io["Serial"]);
        // O sub-dict não desaparece: os watts só existem lá.
        Assert.Equal("20", io["AdapterDetails.Watts"]);
        // ChargerData não entra de todo — é exactamente o valor que pisava a célula.
        Assert.False(io.ContainsKey("ChargerData.IsCharging"),
            "ChargerData.IsCharging jamais pode ser lido");
        // Real com ponto decimal lido independentemente da cultura.
        Assert.Equal("31.456", io["AverageBattSkinTemp"]);
    });

    [Fact]
    public void UsoDoIdevicediagnostics_NaoEViraPlist()
    {
        // exit 0 + usage no stdout: sem a guarda `<plist` isto passava por
        // plist vazio e a bateria era saltada em silêncio.
        var io = IosCollector.ParsePlistDict("Usage: idevicediagnostics [OPTIONS] COMMAND");
        Assert.Empty(io);
    }

    [Fact]
    public void FixtureRealDoIphone13_3_TemCapacidadeDoBatteryData()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures",
            "apple-smart-battery-iphone13_3.plist");
        Assert.True(File.Exists(path), $"fixture ausente: {path}");

        var io = IosCollector.ParsePlistDict(File.ReadAllText(path));
        Assert.NotEmpty(io);
        Assert.True(io.ContainsKey("BatteryData.DesignCapacity"),
            "a capacidade de design vive em BatteryData");
        Assert.True(io.ContainsKey("AdapterDetails.Watts"),
            "os watts do carregador vivem em AdapterDetails");
    }

    /// <summary>Fixture real do iPhone 12 Pro (iPhone13,3), serial da célula trocado.</summary>
    private static Dictionary<string, string> Fixture()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures",
            "apple-smart-battery-iphone13_3.plist");
        Assert.True(File.Exists(path), $"fixture ausente: {path}");
        return IosCollector.ParsePlistDict(File.ReadAllText(path));
    }

    [Fact]
    public void FixtureRealDoIphone13_3_WattsDoCarregadorResolvem13W()
    {
        var io = Fixture();
        // O `ChargerData` traz Watts 0; quem vale é o `AdapterDetails`.
        var watts = int.Parse(io["AdapterDetails.Watts"], CultureInfo.InvariantCulture);

        Assert.Equal(13, watts);
        var charger = IosDecisions.ChargerWatts(true, watts, "usb");
        Assert.NotNull(charger);
        Assert.Equal("13 W", charger!.Value.Value);
    }

    [Fact]
    public void WattsSemCarregadorLigadoNaoViramPotencia() =>
        Assert.Null(IosDecisions.ChargerWatts(false, 13, null));

    [Fact]
    public void FixtureRealDoIphone13_3_NaoEmiteTemperaturaZero()
    {
        var io = Fixture();
        // `AverageBattSkinTemp: 0` é ausência de leitura — 0 °C não é medível.
        Assert.False(io.TryGetValue("AverageBattSkinTemp", out var raw));
        Assert.Null(IosDecisions.Temperature(raw is null
            ? null
            : double.Parse(raw, CultureInfo.InvariantCulture)));
        Assert.Null(IosDecisions.Temperature(0));
        // Escala antiga em centésimos continua a converter, e um 0 real não.
        Assert.Equal(31.5, IosDecisions.Celsius(3150));
        Assert.Null(IosDecisions.Celsius(0));
    }

    [Fact]
    public void TemperaturaNegativaEContinuaAMedicao()
    {
        // Bancada ao frio: -5 °C é leitura, não ausência. Antes da extração o
        // `0` era o único valor descartado; o relatório só escreve acima de 0.
        Assert.Equal(-5, IosDecisions.Celsius(-5));
        Assert.Null(IosDecisions.Temperature(-5));
        Assert.NotNull(IosDecisions.Temperature(31.5));
    }

    [Fact]
    public void IdentityModelNaoExpoeODeviceNamePessoal()
    {
        // O lockdownd devolve o nome pessoal junto com o ProductType; só o
        // segundo pode chegar ao relatório (é o que o histórico arquiva).
        const string lockdown = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0"><dict>
              <key>DeviceName</key><string>iPhone de Maria</string>
              <key>ProductType</key><string>iPhone13,3</string>
            </dict></plist>
            """;
        var io = IosCollector.ParsePlistDict(lockdown);

        var identity = IosDecisions.IdentityModel(io.GetValueOrDefault("ProductType"));

        Assert.Equal("iPhone 12 Pro (iPhone13,3)", identity.Value);
        Assert.Equal("iPhone13,3", identity.Note);
        Assert.DoesNotContain("Maria", identity.Value);
        Assert.DoesNotContain("Maria", identity.Note);
        // Código fora da tabela cai no ProductType, nunca no DeviceName.
        Assert.Equal("ZZ-NAO-EXISTE", IosDecisions.IdentityModel("ZZ-NAO-EXISTE").Value);
        Assert.Null(IosDecisions.IdentityModel(null).Value);
    }

    [Fact]
    public void TemperaturaDoIos27VemDoPack()
    {
        // iPhone 12 Pro com iOS 27.3.1: o AppleSmartBattery já não traz a temperatura.
        const string pack = """
            <plist version="1.0"><dict><key>IORegistry</key><dict>
              <key>BatteryData</key><dict><key>Temperature</key><integer>2679</integer></dict>
            </dict></dict></plist>
            """;

        Assert.Equal(26.79, IosDecisions.CelsiusFrom(IosCollector.TemperatureRaw(Fixture(), () => pack)));
        Assert.Null(IosCollector.TemperatureRaw(Fixture(), () => null));
        // Com leitura no sítio antigo não se faz a segunda pergunta ao iPhone.
        Assert.Equal("3150", IosCollector.TemperatureRaw(
            new Dictionary<string, string> { ["Temperature"] = "3150" },
            () => throw new InvalidOperationException("leitura desnecessária")));
    }

    [Fact]
    public void MobileGestaltRecusadoNaoApagaOsDadosDoLockdownd()
    {
        var r = new DeviceReport { Platform = "ios" };
        var lockdownd = new Dictionary<string, string>
        {
            ["RegulatoryModelNumber"] = "A2341", ["ModelNumber"] = "MGJV3",
            ["RegionInfo"] = "LL/A", ["TelephonyCapability"] = "true",
        };

        IosCollector.ApplySpecs(r, key => lockdownd.GetValueOrDefault(key));
        IosCollector.ApplySpecs(r, _ => null); // MobileGestaltDeprecated

        Assert.Equal("A2341", r.Results["identity.regmodel"].Value);
        Assert.Equal("MGJV3", r.Results["identity.partno"].Value);
        Assert.Equal("LL/A", r.Results["identity.region"].Value);
        Assert.Equal("SIM/móvel", r.Results["device.telephony"].Value);
    }

    [Fact]
    public void TemperaturaDoPlistPassaPeloMesmoFiltro()
    {
        // O valor chega como texto do plist; a conversão vive num sítio só.
        var quente = IosDecisions.TemperatureFrom("3150");
        Assert.NotNull(quente);
        Assert.StartsWith("31", quente!.Value.Value);
        Assert.Null(IosDecisions.TemperatureFrom("0"));
        Assert.Null(IosDecisions.TemperatureFrom("-5"));
        Assert.Null(IosDecisions.TemperatureFrom(null));
        Assert.Equal(-5, IosDecisions.CelsiusFrom("-5"));
    }

    [Fact]
    public void FixtureRealDoIphone13_3_CapacidadeE100PorCento()
    {
        var io = Fixture();
        // As duas capacidades vivem em BatteryData (daí o prefixo).
        var max = int.Parse(io["BatteryData.NominalChargeCapacity"], CultureInfo.InvariantCulture);
        var design = int.Parse(io["BatteryData.DesignCapacity"], CultureInfo.InvariantCulture);

        Assert.Equal(2790, max);
        Assert.Equal(2798, design);
        var cap = IosDecisions.Capacity(max, design);
        Assert.NotNull(cap);
        Assert.Equal("pass", cap!.Value.Status);
        Assert.Equal("100%", cap.Value.Value);
        Assert.Contains("2790/2798", cap.Value.Note);
    }

    [Fact]
    public void BateriaA57PorCento_EDGrauDSugereBateria() => WithCulture("pt-PT", () =>
    {
        var report = new DeviceReport { Platform = "ios" };
        report.Device.Serial = "00008101-CAFEBABEDEADBEEF";
        report.Set("battery.capacity", "fail", "57%", "2450 / 4323 mAh");
        report.Set("scan", "pass", "completo");

        var grade = Grader.Apply(report);

        Assert.Equal("D", grade.Grade);
        Assert.Contains("bateria", grade.Parts);
    });

    [Theory]
    [InlineData("00008101-CAFEBABEDEADBEEF", true)]
    [InlineData("00008027-001F4D123456789A", true)]
    [InlineData("0123456789abcdef0123456789abcdef01234567", true)]
    [InlineData("udid-que-nao-e-udid", false)]
    [InlineData("abc\" &calc", false)]
    [InlineData("-u outro", false)]
    [InlineData("", false)]
    public void UdidRejeitaTudoOQueNaoEHexPlausivel(string udid, bool esperado) =>
        Assert.Equal(esperado, IosCollector.IsValidUdid(udid));

    [Fact]
    public void Storage_CapacidadeTotalPorLer_CheckAusente()
    {
        // Sem total não há leitura de todo — o check fica ausente (neutro),
        // nunca se inventa um valor.
        Assert.Null(IosDecisions.Storage(null, "137438953472"));
        Assert.Null(IosDecisions.Storage("0", "137438953472"));
    }

    [Fact]
    public void Storage_EspacoLivrePorLer_EhSkipped()
    {
        // Regressão Devin Review: TotalDataAvailable por ler caía no
        // TryParse falhado e free ficava 0 — o relatório dizia
        // "0 GB livres de 128 GB" e o health score lia disco cheio num
        // iPhone saudável. Agora é skipped: a falta de medição é neutra.
        var s = IosDecisions.Storage("137438953472", null);
        Assert.NotNull(s);
        Assert.Equal("skipped", s!.Value.Status);
        Assert.DoesNotContain("GB livres", s.Value.Value);
    }

    [Fact]
    public void Storage_LivreZero_Lido_EhMedicaoReal()
    {
        // 0 bytes livres LIDOS é disco cheio a sério — fica info e o
        // score desconta, como deve ser. O que muda é a origem do zero.
        var s = IosDecisions.Storage("137438953472", "0");
        Assert.NotNull(s);
        Assert.Equal("info", s!.Value.Status);
        Assert.Equal("0 GB livres de 128 GB", s.Value.Value);
    }

    [Fact]
    public void Storage_LeituraNormal_FormataGB()
    {
        var s = IosDecisions.Storage("137438953472", "68719476736");
        Assert.NotNull(s);
        Assert.Equal("info", s!.Value.Status);
        Assert.Equal("64 GB livres de 128 GB", s.Value.Value);
    }

    [Fact]
    public void ProductTypeIphone8_2_ResolveParaIphone6sPlus()
    {
        Assert.Equal("iPhone 6s Plus", ModelNameTable.Lookup("iPhone8,2"));

        var identity = IosDecisions.IdentityModel("iPhone8,2");
        Assert.Equal("iPhone 6s Plus (iPhone8,2)", identity.Value);
        Assert.Equal("iPhone8,2", identity.Note);

        var report = new DeviceReport
        {
            Platform = "ios",
            Device =
            {
                Brand = "Apple",
                Model = "iPhone8,2",
                MarketingName = ModelNameTable.Lookup("iPhone8,2"),
            },
        };
        Assert.Equal("iPhone 6s Plus", DeviceStatePresenter.Build(report).DeviceName);

        // Relatórios antigos guardados no histórico sem MarketingName também resolvem pelo catálogo.
        Assert.Equal("iPhone 6s Plus",
            DeviceNames.Full(new DeviceIdentity { Brand = "Apple", Model = "iPhone8,2" }));
    }

    // Valores lidos num iPhone com iOS 27: o InstantAmperage não mexia com a bateria a descer.
    private static readonly Dictionary<string, string> Ios27 = new()
    {
        ["InstantAmperage"] = "2800", ["Amperage"] = "0", ["CurrentCapacity"] = "24", ["IsCharging"] = "true",
        ["ExternalConnected"] = "true", ["AdapterDetails.Current"] = "500", ["PowerTelemetryData.SystemCurrentIn"] = "470",
    };

    [Theory]
    [InlineData("2800", "0", null)]
    [InlineData("-412", "-390", 412L)]
    [InlineData("950", null, null)] // sem a média não há como confirmar o valor
    [InlineData(null, "0", null)]
    public void Corrente_SoComValorDeConfianca(string? instant, string? average, long? esperado)
    {
        var io = new Dictionary<string, string>();
        if (instant is not null) io["InstantAmperage"] = instant;
        if (average is not null) io["Amperage"] = average;
        Assert.Equal(esperado, IosCollector.BatteryCurrent(io));
    }

    [Fact]
    public void BateriaEmDireto_MostraAEntradaEAvisaQueNaoMedeOCarregador()
    {
        var r = new DeviceReport { Platform = "ios" };
        r.Set("battery.temp", "info", "31°C");
        r.Set("battery.serial", "info", "FICTICIO123");
        var text = IosCollector.LiveBatteryText(r, Ios27);
        Assert.Contains("nível: 24%", text);
        Assert.Contains("entrada medida: 470 mA", text);
        Assert.Contains("a porta oferece: 500 mA", text);
        Assert.Contains("31°C", text);
        Assert.Contains("não o carregador da pessoa", text);
        Assert.DoesNotContain("2800", text);
        Assert.DoesNotContain("FICTICIO123", text);

        var off = IosCollector.LiveBatteryText(new DeviceReport(), new Dictionary<string, string>
            { ["CurrentCapacity"] = "24", ["ExternalConnected"] = "false", ["AdapterDetails.Current"] = "500" });
        Assert.Contains("a receber energia: não", off);
        Assert.DoesNotContain("500 mA", off);
    }

    [Theory]
    [InlineData(null, "sem leitura")]
    [InlineData("true", "sim")]
    [InlineData("false", "não")]
    public void BateriaEmDireto_CampoEmFaltaNaoEUmNao(string? value, string esperado)
    {
        var io = new Dictionary<string, string> { ["CurrentCapacity"] = "24" };
        if (value is not null) io["ExternalConnected"] = io["IsCharging"] = value;
        var lines = IosCollector.LiveBatteryText(new DeviceReport(), io).Split('\n');
        Assert.Contains("a receber energia: " + esperado, lines);
        Assert.Contains("diz que está a carregar: " + esperado, lines);
    }

    [Fact]
    public void Falhas_CopiaAMeioMostraOQueTrouxeEAvisa()
    {
        var dir = Directory.CreateTempSubdirectory("diag-ips").FullName;
        try
        {
            void Log(string name, string type, string body = "") =>
                File.WriteAllText(Path.Combine(dir, name), "{\"bug_type\":\"" + type + "\"}\n" + body);
            DeviceReport Read()
            {
                var r = new DeviceReport { Platform = "ios" };
                IosCollector.ApplyCrashLogs(r, dir, complete: false);
                return r;
            }
            Log("Analytics-2026-12-27-010101.ips", "313");
            Assert.Empty(Read().Results); // nenhuma falha conhecida: não se diz «0»

            Log("Jogo-2026-12-20-101010.ips", "309");
            var apps = Read();
            Assert.False(apps.Results.ContainsKey("logs.panics"));
            Assert.Equal(DeviceValueText.IosCrashCountsText(1, 0), apps.Results["logs.crashes"].Value);
            Assert.Contains("pode estar incompleta", apps.Results["logs.crashes"].Detail);

            Log("panic-full-2026-12-01-101010.000.ips", "210", "\"panicString\" : \"recente\"");
            var panic = Read().Results["logs.panics"];
            Assert.Equal("1", panic.Value);
            Assert.Contains("recente", panic.Detail);
            Assert.Contains("pode estar incompleta", panic.Detail);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Falhas_NaoContamAsEstatisticasDaApple()
    {
        var dir = Directory.CreateTempSubdirectory("diag-ips").FullName;
        try
        {
            void Log(string name, string type, string body = "") =>
                File.WriteAllText(Path.Combine(dir, name), "{\"bug_type\":\"" + type + "\",\"x\":1}\n" + body);
            for (var i = 0; i < 100; i++) Log($"Analytics-2026-12-27-0101{i:00}.ips", "313");
            Log("Jogo-2026-12-20-101010.ips", "309");
            Log("JetsamEvent-2026-12-21-101010.ips", "298");
            Log("panic-full-2026-11-01-101010.000.ips", "210", "\"panicString\" : \"antigo\"");
            Log("panic-full-2026-12-01-101010.000.ips", "210", "\"panicString\" : \"recente\"");
            var r = new DeviceReport { Platform = "ios" };
            IosCollector.ApplyCrashLogs(r, dir, complete: true);
            Assert.Equal("2", r.Results["logs.panics"].Value);
            Assert.Contains("recente", r.Results["logs.panics"].Detail);
            Assert.Equal(DeviceValueText.IosCrashCountsText(1, 1), r.Results["logs.crashes"].Value);
            Assert.DoesNotContain("Analytics", r.LogsText);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Falhas_ContaTodasMesmoAposLimiteDeDetalhes()
    {
        var dir = Directory.CreateTempSubdirectory("diag-ips").FullName;
        try
        {
            void Log(string name, string type) =>
                File.WriteAllText(Path.Combine(dir, name), "{\"bug_type\":\"" + type + "\"}\n");
            for (var i = 0; i < 65; i++)
            {
                Log($"panic-{i:000}.ips", "210");
                Log($"app-{i:000}.ips", "309");
                Log($"jetsam-{i:000}.ips", "298");
                Log($"analytics-{i:000}.ips", "313");
            }
            var r = new DeviceReport { Platform = "ios" };
            IosCollector.ApplyCrashLogs(r, dir, complete: false);
            Assert.Equal("65", r.Results["logs.panics"].Value);
            Assert.Equal(DeviceValueText.IosCrashCountsText(65, 65), r.Results["logs.crashes"].Value);
            Assert.Contains("pode estar incompleta", r.Results["logs.crashes"].Detail);
        }
        finally { Directory.Delete(dir, true); }
    }
}
