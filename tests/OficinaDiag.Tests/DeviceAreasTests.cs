using OficinaDiag.Devices;
using OficinaDiag.Grading;
using OficinaDiag.Health;
using OficinaDiag.Maintenance;
using OficinaDiag.Presentation;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Áreas do aparelho: nada se perde, nada se inventa, nada de identificadores inteiros.</summary>
[Collection(SerialCollection.Name)]
public sealed class DeviceAreasTests
{
    internal const string Imei = "000000000000004";
    internal const string Serial = "FICTICIO0001234";
    internal const string Iccid = "8900000000000000007";

    /// <summary>Todas as chaves que os coletores, testes e bancada escrevem no relatório.</summary>
    private static readonly string[] KnownKeys =
    [
        "identity.model", "identity.serial", "identity.imei", "identity.iccid", "identity.fingerprint",
        "identity.regmodel", "identity.partno", "identity.region", "identity.color", "os.version",
        "device.baseband", "device.sim", "device.wifi", "device.bluetooth", "device.telephony", "device.activation",
        "security.bootloader", "security.build", "security.root", "security.selinux", "security.crypto",
        "security.accounts", "security.mdm", "security.warranty", "security.oemunlock", "security.findmy",
        "security.password", "security.audit.sideload", "security.audit.permissions",
        "security.audit.installpackages", "security.audit.accessibility", "security.audit.disabled",
        "security.audit.verifier",
        "storage.wear", "storage", "memory", "display", "screen.specs", "sensors",
        "battery.present", "battery.level", "battery.temperature", "battery.temp", "battery.health",
        "battery.status", "battery.voltage", "battery.technology", "battery.charge_now", "battery.capacity",
        "battery.capacity_learned", "battery.cycles", "battery.current", "battery.charger", "battery.serial",
        "battery.mfg", "battery.swap",
        "power.charge", "power.resistance", "power.temp", "power.thermal", "usb.stability",
        "perf.usb", "perf.thermal", "perf.current", "perf.throttle", "perf.battery",
        "logs.crashes", "logs.panics", "logs.thermal", "logs.bugreport", "thermal.status",
        "test.screen", "test.touch", "test.edges", "test.touchrate", "test.brightness", "test.gpu", "test.gps",
        "test.camera_front", "test.camera_back",
        "sensor.multitouch", "sensor.speaker", "sensor.earpiece", "sensor.mic", "sensor.accel", "sensor.gyro",
        "sensor.orient", "sensor.light", "sensor.vibrate",
        "checklist.screen_visual", "checklist.frame", "checklist.backglass", "checklist.cameras",
        "checklist.buttons", "checklist.charge_port", "checklist.sim_tray", "checklist.liquid",
        "checklist.biometrics", "checklist.speaker", "checklist.earpiece", "checklist.mic",
        "ios.apps.count", "ios.apps.space", "ios.apps.top",
    ];

    private static readonly string[] HiddenKeys =
    [
        "scan", "power.session", "perf.session", "perf.workload", "grade.overall", "health.score",
        "health.battery", "suggest.parts", "service.delivery", "service.quote.screen", "service.template",
        "tpl.exemplo",
    ];

    private static DeviceReport Empty(string platform = "android") => new() { Platform = platform };

    internal static DeviceReport Android()
    {
        var r = new DeviceReport
        {
            Platform = "android",
            Device =
            {
                Brand = "samsung", Model = "SM-G991B", MarketingName = "Galaxy S21",
                Os = "Android", OsVersion = "14", Serial = Serial,
            },
        };
        r.Set("identity.serial", "info", Serial);
        r.Set("identity.imei", "info", Imei);
        r.Set("os.version", "info", "Android 14", "SDK 34, patch 2026-10-01");
        r.Set("device.sim", "info", "LOADED", "operadora: Operadora Exemplo");
        r.Set("battery.capacity", "pass", "87%", "Capacidade real 3480 / design 4000 mAh");
        r.Set("battery.level", "info", "55%");
        r.Set("battery.temperature", "info", "31.5°C");
        r.Set("storage", "info", "45% usado", "livre: 1000000 KB");
        r.Set("memory", "info", "7,5 GB RAM");
        r.Set("display", "info", "1080x2400");
        r.Set("sensors", "info", "20 detetados");
        r.Set("security.accounts", "pass", "sem contas");
        r.Set("logs.crashes", "info", DeviceValueText.CrashCountsText(1, 2, 0));
        r.Set("security.audit.sideload", "info", "2 app(s) fora da Play Store");
        return r;
    }

    private static DeviceReport AndroidWithFaults()
    {
        var r = Android();
        r.Set("battery.capacity", "fail", "52%");
        r.Set("power.charge", "warn", "0 mA", "não entra carga pela porta");
        r.Set("perf.thermal", "warn", "SoC pico 82°C, célula pico 46,5°C");
        r.Set("storage", "info", "93% usado");
        r.Set("test.touch", "fail", "20 de 40 zonas");
        r.Set("security.accounts", "warn", "2 conta(s)");
        r.Set("checklist.frame", "fail", "defeito");
        r.ChecklistNotes["checklist.frame"] = $"risco — canto! IMEI {Imei} 🙂";
        return r;
    }

    private static DeviceReport Iphone()
    {
        var r = new DeviceReport
        {
            Platform = "ios",
            Device = { Brand = "Apple", Model = "iPhone14,2", Os = "iOS", OsVersion = "18.1", Serial = Serial },
        };
        r.Set("identity.serial", "info", Serial);
        r.Set("identity.imei", "info", Imei);
        r.Set("identity.iccid", "info", Iccid);
        r.Set("device.activation", "pass", "Activated");
        r.Set("device.wifi", "info", "02:00:00:00:00:01");
        r.Set("storage", "info", "74,5 GB livres de 128 GB");
        r.Set("battery.capacity", "warn", "78%", "2400/3095 mAh");
        r.Set("battery.temp", "info", "29.5 °C");
        r.Set("battery.serial", "info", "CELULAFICTICIA99");
        r.Set("battery.swap", "info", "CELULAFICTICIA11", "série diferente");
        r.Set("security.findmy", "skipped", "indeterminado");
        r.Set("logs.panics", "pass", "0");
        r.Set("ios.apps.top", "info", "Exemplo — 1,2 GB");
        return r;
    }

    private static IReadOnlyList<DeviceAreaView> Build(DeviceReport r) =>
        DeviceAreasPresenter.Build(r, DeviceStatePresenter.Build(r));

    private static DeviceAreaView Area(DeviceReport r, DeviceArea area) =>
        Assert.Single(Build(r), v => v.Area == area);

    internal static IEnumerable<string> Texts(IEnumerable<DeviceAreaView> views) => views.SelectMany(v =>
        new[] { v.Title, v.Summary, v.Headline, v.Explanation }
            .Concat(v.Readings.SelectMany(x => new[] { x.Label, x.Value, x.Note }))
            .Concat(v.Chart?.Parts.SelectMany(p => new[] { p.Label, p.Value }) ?? []));

    internal static void AssertSafe(IEnumerable<string> texts)
    {
        foreach (var text in texts)
        {
            Assert.DoesNotContain(Imei, text);
            Assert.DoesNotContain(Serial, text);
            Assert.DoesNotContain(Iccid, text);
            Assert.DoesNotContain("CELULAFICTICIA", text);
            Assert.DoesNotContain("02:00:00:00:00:01", text);
            foreach (var bad in new[] { "—", "–", "·", "→", "↔", "✓", "✕", "⚠", "•", "!" })
                Assert.DoesNotContain(bad, text);
            Assert.DoesNotContain(text, char.IsSurrogate);
        }
    }

    [Fact]
    public void CadaChaveConhecidaApareceExatamenteUmaVez()
    {
        var r = Empty();
        foreach (var key in KnownKeys.Concat(HiddenKeys)) r.Set(key, "info", "1");
        r.Set("chave.desconhecida", "info", "1");

        var shown = Build(r).SelectMany(v => v.Readings).Select(x => x.Key).ToList();

        foreach (var key in KnownKeys.Append("chave.desconhecida"))
        {
            Assert.Single(shown, k => k == key);
            Assert.NotNull(DeviceAreasPresenter.AreaOf(key));
        }
        foreach (var key in HiddenKeys)
        {
            Assert.DoesNotContain(key, shown);
            Assert.Null(DeviceAreasPresenter.AreaOf(key));
        }
    }

    [Fact]
    public void CadaChaveConhecidaTemNomeSimples()
    {
        var r = Empty();
        foreach (var key in KnownKeys) r.Set(key, "info", "1");

        foreach (var reading in Build(r).SelectMany(v => v.Readings).Where(x => x.Key != "checklist"))
        {
            Assert.NotEqual(L10n.T("area.reading.other"), reading.Label);
            Assert.NotEqual("area.reading." + reading.Key, reading.Label);
        }
    }

    [Theory]
    [InlineData("battery.temperature", DeviceArea.Thermal)]
    [InlineData("power.temp", DeviceArea.Thermal)]
    [InlineData("power.charge", DeviceArea.Battery)]
    [InlineData("usb.stability", DeviceArea.Battery)]
    [InlineData("logs.panics", DeviceArea.Crashes)]
    [InlineData("security.audit.verifier", DeviceArea.Apps)]
    [InlineData("security.bootloader", DeviceArea.Security)]
    [InlineData("checklist.liquid", DeviceArea.Exterior)]
    [InlineData("checklist.screen_visual", DeviceArea.Screen)]
    [InlineData("checklist.mic", DeviceArea.CameraAudio)]
    public void ChavesVaoParaAAreaCerta(string key, DeviceArea area) =>
        Assert.Equal(area, DeviceAreasPresenter.AreaOf(key));

    [Fact]
    public void RelatorioVazioSoMostraEcraEExteriorPorTestar()
    {
        var views = Build(Empty());

        Assert.Equal([DeviceArea.Screen, DeviceArea.Exterior], views.Select(v => v.Area));
        Assert.All(views, v => Assert.Equal("skipped", v.Status));
        Assert.All(views, v => Assert.True(v.CanTest));
        Assert.All(views, v => Assert.Null(v.Chart));
        Assert.Empty(DeviceAreasPresenter.Identity(Empty()));
    }

    [Fact]
    public void AndroidCompletoTemMedicoesGraficosEFicha()
    {
        var r = Android();
        var battery = Area(r, DeviceArea.Battery);

        Assert.Equal("pass", battery.Status);
        Assert.Contains("87", battery.Headline);
        Assert.Equal("stack", battery.Chart!.Kind);
        Assert.Equal(1, battery.Chart.Parts.Sum(p => p.Share), 6);
        Assert.Equal(0.87, battery.Chart.Parts[0].Share, 6);
        Assert.Equal(0.45, Area(r, DeviceArea.Storage).Chart!.Parts[0].Share, 6);
        Assert.Equal("bars", Area(r, DeviceArea.Thermal).Chart!.Kind);
        var identity = DeviceAreasPresenter.Identity(r);
        Assert.Contains(identity, f => f.Value == "Samsung Galaxy S21");
        Assert.Contains(identity, f => f.Value == "2026-10-01");
        Assert.Contains(identity, f => f.Value == "Operadora Exemplo");
        AssertSafe(identity.Select(f => f.Value).Concat(Texts(Build(r))));
    }

    [Fact]
    public void IdentificadoresMostramSoOsUltimosQuatro()
    {
        var readings = Area(Iphone(), DeviceArea.System).Readings;

        Assert.Equal(L10n.F("area.value.endswith", "0004"), readings.Single(x => x.Key == "identity.imei").Value);
        Assert.Equal(L10n.F("area.value.endswith", "1234"), readings.Single(x => x.Key == "identity.serial").Value);
        Assert.Equal(L10n.F("area.value.endswith", "0007"), readings.Single(x => x.Key == "identity.iccid").Value);
    }

    [Fact]
    public void QuemEstaAoComputadorVeOIdentificadorInteiro()
    {
        var r = Iphone();
        var readings = Area(r, DeviceArea.System).Readings;

        Assert.Equal(Imei, readings.Single(x => x.Key == "identity.imei").FullIdentifier);
        Assert.Equal(Serial, readings.Single(x => x.Key == "identity.serial").FullIdentifier);
        Assert.Equal(Iccid, readings.Single(x => x.Key == "identity.iccid").FullIdentifier);
        Assert.Null(Area(r, DeviceArea.Storage).Readings.Single(x => x.Key == "storage").FullIdentifier);
        // Um IMEI que não se leu não é um número a mostrar.
        r.Set("identity.imei", "unavailable", null);
        Assert.Null(Area(r, DeviceArea.System).Readings.Single(x => x.Key == "identity.imei").FullIdentifier);
    }

    [Theory]
    [InlineData("device.wifi")]
    [InlineData("device.bluetooth")]
    public void RedeMostraOFimDoEnderecoOuOResultadoQuandoNaoHaEndereco(string key)
    {
        var r = Empty();
        r.Set(key, "info", "02:00:00:00:ab:cd");
        Assert.Equal(L10n.F("area.value.endswith", "b:cd"), DeviceAreasPresenter.ValueOf(r, key));

        r.Set(key, "pass", "sim");
        Assert.Equal(L10n.T("area.value.ok"), DeviceAreasPresenter.ValueOf(r, key));
    }

    [Fact]
    public void FalhasDaoOEstadoPiorENotasSaemLimpas()
    {
        var r = AndroidWithFaults();
        var views = Build(r);

        Assert.Equal("fail", Area(r, DeviceArea.Battery).Status);
        Assert.Equal("fail", Area(r, DeviceArea.Screen).Status);
        Assert.Equal("warn", Area(r, DeviceArea.Security).Status);
        Assert.Equal("warn", Area(r, DeviceArea.Thermal).Status);
        Assert.Equal("fail", Area(r, DeviceArea.Exterior).Status);
        Assert.Equal(2, Area(r, DeviceArea.Thermal).Chart!.Parts.Count(p => p.Tone == "warn"));
        AssertSafe(Texts(views));
    }

    [Fact]
    public void MarcadoresSaoOsDoEcraEstado()
    {
        var r = AndroidWithFaults();
        var state = DeviceStatePresenter.Build(r);

        var numbers = DeviceAreasPresenter.Build(r, state).Where(v => v.Marker is not null)
            .Select(v => v.Marker!.Value).ToList();

        Assert.NotEmpty(numbers);
        Assert.Equal(numbers.Count, numbers.Distinct().Count());
        Assert.All(numbers, n => Assert.Contains(state.Markers, m => m.Number == n));
        Assert.Null(Area(r, DeviceArea.System).Marker);
    }

    [Fact]
    public void IphoneMostraSoOQueLeu()
    {
        var r = Iphone();
        var views = Build(r);

        Assert.DoesNotContain(views, v => v.Area is DeviceArea.Performance or DeviceArea.Sensors);
        Assert.Equal(2, Area(r, DeviceArea.Storage).Chart!.Parts.Count);
        Assert.Equal("warn", Area(r, DeviceArea.Battery).Status);
        AssertSafe(Texts(views).Concat(DeviceAreasPresenter.Identity(r).Select(f => f.Value)));
    }

    [Fact]
    public void UnavailableNaoPioraAArea()
    {
        var r = Android();
        r.Set("battery.cycles", "unavailable", "requer root");

        var battery = Area(r, DeviceArea.Battery);

        Assert.Equal("pass", battery.Status);
        var cycles = battery.Readings.Single(x => x.Key == "battery.cycles");
        Assert.Equal("info", cycles.Status);
        Assert.Equal(L10n.T("area.value.notshown"), cycles.Value);
    }

    [Theory]
    [InlineData("87 %", true)]
    [InlineData("87,5%", true)]
    [InlineData("87.5%", true)]
    [InlineData("boa", false)]
    [InlineData("cerca de 87% talvez", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void GraficoDaBateriaSoComPercentagemMedida(string? value, bool chart)
    {
        var r = Empty();
        r.Set("battery.capacity", "fail", value);

        Assert.Equal(chart, Area(r, DeviceArea.Battery).Chart is not null);
    }

    [Theory]
    [InlineData("muito cheio")]
    [InlineData("90% livre")]
    [InlineData("usado")]
    [InlineData("200 GB livres de 128 GB")]
    public void FormatosInesperadosNaoDaoGraficoNemRebentam(string value)
    {
        var r = Empty();
        r.Set("storage", "info", value);
        r.Set("battery.temperature", "info", "sem número");

        Assert.Null(Area(r, DeviceArea.Storage).Chart);
        Assert.Null(Area(r, DeviceArea.Thermal).Chart);
    }

    [Theory]
    [InlineData("device.activation")]
    [InlineData("security.root")]
    [InlineData("security.oemunlock")]
    [InlineData("security.warranty")]
    [InlineData("security.selinux")]
    [InlineData("security.crypto")]
    public void SemTesteNaoHaConclusaoDeSeguranca(string key)
    {
        L10n.Set("pt");
        var r = Empty();
        r.Set(key, "skipped", "não exposto por USB");

        Assert.Equal(L10n.T("area.value.untested"), DeviceAreasPresenter.Value(r, key, r.Results[key], []));

        r.Set(key, "warn", "valor lido");
        Assert.NotEqual(L10n.T("area.value.untested"), DeviceAreasPresenter.Value(r, key, r.Results[key], []));
    }

    [Theory]
    [InlineData("pt")]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("fr")]
    public void QuatroLinguasSemChavesPorTraduzir(string language)
    {
        var previous = L10n.Current;
        try
        {
            L10n.Set(language);
            foreach (var r in new[] { Android(), AndroidWithFaults(), Iphone(), Empty() })
            {
                var texts = Texts(Build(r)).Concat(DeviceAreasPresenter.Identity(r)
                    .SelectMany(f => new[] { f.Label, f.Value })).ToList();
                AssertSafe(texts);
                Assert.All(texts, t => Assert.False(t.StartsWith("area.", StringComparison.Ordinal), t));
                Assert.All(Build(r), v => Assert.NotEmpty(v.Headline));
            }
            Assert.Contains("87", Area(Android(), DeviceArea.Battery).Headline);
        }
        finally { L10n.Set(previous); }
    }

    [Fact]
    public void RaioXDaBateriaMostraACargaEDizQuandoSoTemACapacidade()
    {
        L10n.Set("pt");
        var r = Empty();
        r.Set("battery.capacity", "pass", "87%");
        var inside = Area(r, DeviceArea.Battery).XRay!;
        Assert.Equal(0.87, inside.Charge!.Share, 3);
        Assert.Equal(L10n.T("area.xray.capacity"), inside.ChargeCaption);

        r.Set("battery.level", "info", "42%");
        inside = Area(r, DeviceArea.Battery).XRay!;
        Assert.Equal(0.42, inside.Charge!.Share, 3);
        Assert.Contains("42", inside.Charge.Text);
        Assert.Equal(L10n.T("area.xray.charge"), inside.ChargeCaption);
        Assert.Null(inside.ProcessorHeat);
        Assert.Null(inside.BatteryHeat);
    }

    [Fact]
    public void RaioXDaTemperaturaUsaOsPicosEAqueceConformeOValor()
    {
        L10n.Set("pt");
        var r = Empty();
        r.Set("perf.thermal", "warn", "SoC pico 62°C, célula pico 44°C");
        var warm = Area(r, DeviceArea.Thermal).XRay!;
        Assert.Null(warm.Charge);
        Assert.Contains("62", warm.ProcessorHeat!.Text);
        Assert.Contains("44", warm.BatteryHeat!.Text);

        r.Set("perf.thermal", "pass", "SoC pico 30°C, célula pico 25°C");
        var cool = Area(r, DeviceArea.Thermal).XRay!;
        Assert.Equal(0, cool.ProcessorHeat!.Share);
        Assert.Equal(0, cool.BatteryHeat!.Share);

        r.Set("perf.thermal", "fail", "SoC pico 95°C, célula pico 70°C");
        var hot = Area(r, DeviceArea.Thermal).XRay!;
        Assert.Equal(1, hot.ProcessorHeat!.Share);
        Assert.Equal(1, hot.BatteryHeat!.Share);
        Assert.InRange(warm.ProcessorHeat.Share, 0.01, 0.99);
    }

    [Fact]
    public void RaioXDaTemperaturaEmRepousoSoAqueceABateria()
    {
        var r = Empty();
        r.Set("battery.temperature", "pass", "31.4 °C");
        var inside = Area(r, DeviceArea.Thermal).XRay!;
        Assert.Null(inside.ProcessorHeat);
        Assert.Contains("31", inside.BatteryHeat!.Text);
    }

    [Theory]
    [InlineData("unavailable")]
    [InlineData("skipped")]
    public void SemMedicaoNaoHaRaioX(string status)
    {
        var r = Empty();
        r.Set("battery.level", status, "42%");
        r.Set("battery.capacity", status, "87%");
        r.Set("battery.temperature", status, "31 °C");
        r.Set("perf.thermal", status, "SoC pico 62°C, célula pico 44°C");
        r.Set("storage", "info", "42% usado");
        Assert.Null(Area(r, DeviceArea.Battery).XRay);
        Assert.Null(Area(r, DeviceArea.Thermal).XRay);
        Assert.Null(Area(r, DeviceArea.Storage).XRay);
    }

    [Theory]
    [InlineData("checklist.charge_port", DeviceArea.Battery, true)]
    [InlineData("checklist.cameras", DeviceArea.CameraAudio, true)]
    [InlineData("test.camera_back", DeviceArea.CameraAudio, false)]
    public void OQueSeVeAOlhoAbreAInspecao(string key, DeviceArea area, bool inspection)
    {
        var r = new DeviceReport { Platform = "android" };
        r.Set(key, "skipped", "não visto");

        var view = DeviceAreasPresenter.Build(r, DeviceStatePresenter.Build(r)).Single(a => a.Area == area);

        Assert.True(view.CanTest);
        Assert.Equal(inspection, view.NeedsInspection);
    }

    [Theory]
    [InlineData("pt")]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("fr")]
    public void CorrenteDaBateriaMostraSeEmTodasAsLinguas(string language)
    {
        L10n.Set(language);
        try
        {
            var r = new DeviceReport { Platform = "ios" };
            r.Set("battery.current", "info", "420 mA");
            Assert.Equal("420 mA", DeviceAreasPresenter.ValueOf(r, "battery.current"));
            r.Set("battery.current", "info", "412 mA — a descarregar");
            Assert.Equal("412 mA, " + L10n.T("area.value.discharging"), DeviceAreasPresenter.ValueOf(r, "battery.current"));
        }
        finally { L10n.Set("pt"); }
    }

    [Theory]
    [InlineData("pt")]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("fr")]
    public void ChecklistEPontuacoesTemNomeEmTodasAsLinguas(string language)
    {
        L10n.Set(language);
        try
        {
            foreach (var item in Grader.ChecklistItems)
            {
                var key = "chk.item." + item.Key["checklist.".Length..];
                Assert.NotEqual(key, L10n.T(key));
            }
            foreach (var category in HealthScore.Compute(new DeviceReport()).Categories)
                Assert.NotEqual(L10n.T("area.reading.other"), DeviceAreasPresenter.Label("health." + category.Key));
            var snapshot = new MaintenanceSnapshot
            {
                StorageFreeBytes = 1, MemAvailableBytes = 1, RunningProcesses = 1, Animations = new AnimationScales(1, 1, 1),
                BatteryLevelPct = 1, BatteryTempC = 1, UptimeSeconds = 1, LowPowerMode = 1,
            };
            var deltas = MaintenanceDiff.Compute(snapshot, snapshot);
            Assert.Equal(10, deltas.Count);
            foreach (var delta in deltas)
                Assert.NotEqual("maint.delta." + delta.Key, L10n.T("maint.delta." + delta.Key));
        }
        finally { L10n.Set("pt"); }
    }
}
