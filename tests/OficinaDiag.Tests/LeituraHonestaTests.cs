using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// O que o programa diz de um telemóvel com o NFC sempre a falhar e uma bateria
/// com muitos ciclos. Valores medidos num Samsung A10.
/// </summary>
[Collection(SerialCollection.Name)]
public sealed class LeituraHonestaTests
{
    private static DeviceReport Report()
    {
        var r = new DeviceReport
        {
            Platform = "android",
            Device =
            {
                Brand = "samsung", Model = "SM-A105FN", MarketingName = "Galaxy A10",
                Os = "Android", OsVersion = "11", Serial = "SERIEFICTICIA1",
            },
        };
        r.Set("identity.model", "info", "Samsung Galaxy A10", "código: SM-A105FN");
        r.Set("identity.serial", "info", "SERIEFICTICIA1");
        r.Set("battery.level", "info", "100%");
        r.Set("battery.cycles", "warn", "837", "acima de ~800 ciclos a degradação é esperada");
        r.Set("battery.temperature", "info", "23.3 °C");
        r.Set("memory", "info", "1.7 GB RAM");
        r.Set("sensors", "info", "7 detetados");
        r.Set("device.baseband", "info", "VERSAO1,VERSAO1");
        r.Set("security.accounts", "skipped", "contas não detetáveis");
        r.Set("logs.crashes", "warn", DeviceValueText.CrashCountsText(0, 0, 873),
            $"falhas repetidas de componentes de sistema, {new CrashSource("nfc", 384, 384).Detail}");
        return r;
    }

    private static DeviceAreaView Area(DeviceReport r, DeviceArea area) =>
        Assert.Single(DeviceAreasPresenter.Build(r, DeviceStatePresenter.Build(r)), v => v.Area == area);

    [Fact]
    public void FalhasTesteGraficoEBiometriaNaoSaemComoTemperatura()
    {
        var r = Report();
        r.Set("perf.thermal", "warn", "SoC pico 62°C, célula pico 44°C");
        r.Set("test.gpu", "fail", "não");
        r.Set("checklist.biometrics", "fail", "com defeito");

        var items = DeviceStatePresenter.Build(r).Items;
        string Title(string cause) => Assert.Single(items, i => i.CauseKey == cause).Title;

        Assert.Equal(L10n.T("area.title.crashes"), Title("logs.crashes"));
        Assert.Equal(L10n.T("area.reading.test.gpu"), Title("test.gpu"));
        Assert.Equal(L10n.T("area.reading.checklist.biometrics"), Title("checklist.biometrics"));
        Assert.Equal(L10n.T("state.item.thermal"), Title("perf.thermal"));
        Assert.Equal(L10n.T("state.item.battery"), Title("battery.cycles"));
    }

    [Theory]
    [InlineData("pt")]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("fr")]
    public void DizQueENfcNasQuatroLinguas(string language)
    {
        var previous = L10n.Current;
        try
        {
            L10n.Set(language);
            var r = Report();
            var crashes = Area(r, DeviceArea.Crashes);
            var item = Assert.Single(DeviceStatePresenter.Build(r).Items, i => i.CauseKey == "logs.crashes");
            var source = Assert.Single(crashes.Readings, x => x.Key == "logs.crashes.source");

            foreach (var text in new[] { crashes.Headline, source.Value, item.Summary, item.CustomerTitle })
                Assert.Contains("NFC", text);
            Assert.Contains("873", item.Summary);
            Assert.Contains("384", source.Value);
            Assert.NotEqual("area.reading.logs.crashes.source", source.Label);
            DeviceAreasTests.AssertSafe(DeviceAreasTests.Texts(
                DeviceAreasPresenter.Build(r, DeviceStatePresenter.Build(r))));
        }
        finally { L10n.Set(previous); }
    }

    [Fact]
    public void ClienteVeOModeloEOQueSeEncontrouMesmoComVerificacoesPorFazer()
    {
        var customer = DeviceStatePresenter.BuildCustomer(DeviceStatePresenter.Build(Report()), "Loja Centro");

        Assert.Equal("Samsung Galaxy A10", customer.DeviceName);
        Assert.Equal(2, customer.Issues.Count);
        Assert.Contains(customer.Issues, i => i.Title.Contains("NFC", StringComparison.Ordinal));
        // Muitos ciclos não provam que a bateria esteja fraca.
        Assert.Contains(customer.Issues, i => i.Title == L10n.T("client.issue.cycles.title"));
        Assert.Equal(L10n.F("client.headline.found.many", 2), customer.Headline);
        Assert.Equal(L10n.T("client.subtitle.partial"), customer.Subtitle);
    }

    [Fact]
    public void ClienteNaoVeAvisosDeSeguranca()
    {
        var r = Report();
        r.Set("security.accounts", "warn", "2 conta(s)");
        var customer = DeviceStatePresenter.BuildCustomer(DeviceStatePresenter.Build(r), "Loja Centro");

        Assert.Equal(2, customer.Issues.Count);
        Assert.DoesNotContain(customer.Issues, i => i.Title.Contains("conta", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AssistenteExplicaALentidaoEDizOPassoSeguinte()
    {
        var r = Report();
        var answer = AssistantGuide.Answer(AssistantTopic.Slow, r, canApply: true);

        Assert.Contains(answer.Evidence, e => e.Text.Contains("NFC", StringComparison.Ordinal));
        Assert.Contains(answer.Evidence, e =>
            e.Text == L10n.F("assistant.evidence.memory", DeviceAreasPresenter.ValueOf(r, "memory")!));
        // Desligar o NFC resolve-se no Reparar: repor de fábrica apagava tudo sem precisar.
        Assert.Equal(AssistantAction.OpenResolver, answer.Proposal!.Action);
        Assert.Equal(L10n.T("assistant.action.savereport.connect.title"),
            AssistantGuide.Answer(AssistantTopic.Slow, r, canApply: false).Proposal!.Title);
    }

    [Fact]
    public void CargaNaoPareceSaudeENadaSaiRepetido()
    {
        var r = Report();
        r.Results.Remove("battery.cycles");

        Assert.Equal(L10n.F("area.summary.level", L10n.F("area.unit.percent", "100")), Area(r, DeviceArea.Battery).Summary);
        Assert.Equal("VERSAO1", DeviceAreasPresenter.ValueOf(r, "device.baseband"));
        var sensors = Area(r, DeviceArea.Sensors);
        Assert.Equal(L10n.F("area.headline.reading", L10n.T("area.reading.sensors"), "7"), sensors.Headline);
    }

    [Fact]
    public void OsSensoresDizemQuaisSao()
    {
        var r = Report();
        r.Set("sensors", "info", "4 detetados", AdbParsing.SensorList(
            "0000000000) LIS2DS Accelerometer      | STM | ver: 1 | type: android.sensor.accelerometer(1) | perm: n/a\n\tcontinuous | minRate=5.00Hz\n"
            + "0x00000003) GP2AP110S Proximity | SHARP | ver: 1 | type: android.sensor.proximity(8) | perm: n/a\n"
            + "0x5f617273) Screen Orientation Sensor | Samsung Electronics | ver: 3 | type:           (27) | perm: n/a\n"
            + "0x5f6d7299) Algo Novo | Marca | ver: 1 | type: com.marca.novo(70000) | perm: n/a\n"));

        Assert.Equal("movimento, proximidade, orientação do ecrã, outros do fabricante: 1",
            Area(r, DeviceArea.Sensors).Readings.Single(x => x.Key == "sensors").Note);
    }
}
