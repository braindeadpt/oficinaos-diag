using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Assistente local: só conclui com medições e só propõe o que existe.</summary>
[Collection(SerialCollection.Name)]
public sealed class AssistantGuideTests
{
    [Theory]
    [InlineData("está sempre a ficar sem bateria", AssistantTopic.BatteryDrain)]
    [InlineData("A bateria acaba muito depressa", AssistantTopic.BatteryDrain)]
    [InlineData("my battery drains fast", AssistantTopic.BatteryDrain)]
    [InlineData("la batterie se vide vite", AssistantTopic.BatteryDrain)]
    [InlineData("la batería dura muy poco", AssistantTopic.BatteryDrain)]
    [InlineData("calienta mucho", AssistantTopic.Hot)]
    [InlineData("o telemóvel AQUECE imenso", AssistantTopic.Hot)]
    [InlineData("il chauffe", AssistantTopic.Hot)]
    [InlineData("won't charge", AssistantTopic.Charging)]
    [InlineData("a bateria não carrega", AssistantTopic.Charging)]
    [InlineData("no carga", AssistantTopic.Charging)]
    [InlineData("il ne charge plus", AssistantTopic.Charging)]
    [InlineData("il est lent", AssistantTopic.Slow)]
    [InlineData("o telemóvel está muito lento", AssistantTopic.Slow)]
    [InlineData("va muy lento", AssistantTopic.Slow)]
    [InlineData("it is so slow", AssistantTopic.Slow)]
    [InlineData("o ecrã não responde ao toque", AssistantTopic.Screen)]
    [InlineData("la pantalla está rota", AssistantTopic.Screen)]
    [InlineData("o wi-fi cai", AssistantTopic.Network)]
    [InlineData("je n'ai pas de réseau", AssistantTopic.Network)]
    [InlineData("quero vender isto", AssistantTopic.Selling)]
    [InlineData("I want to sell it", AssistantTopic.Selling)]
    [InlineData("está lento e aquece", AssistantTopic.Slow)]
    [InlineData("aquece e está lento", AssistantTopic.Hot)]
    public void ReconheceAQueixa(string text, AssistantTopic topic) =>
        Assert.Equal(topic, AssistantGuide.Match(text));

    [Theory]
    [InlineData("")]
    [InlineData("bom dia")]
    [InlineData("what time is it")]
    [InlineData("sim, obrigado")]
    [InlineData("a lente está riscada")]
    public void TextoSemRelacaoNaoETema(string text) => Assert.Null(AssistantGuide.Match(text));

    [Fact]
    public void DuasQueixasNaMesmaFraseTemAsDuasRespostas()
    {
        Assert.Equal([AssistantTopic.Slow, AssistantTopic.BatteryDrain],
            AssistantGuide.MatchAll("está lento e a bateria acaba depressa"));
        Assert.Equal([AssistantTopic.Charging, AssistantTopic.Slow],
            AssistantGuide.MatchAll("carrega devagar e está muito lento"));
    }

    [Theory]
    [InlineData("o telemóvel carrega devagar")]
    [InlineData("carregamento lento")]
    [InlineData("carrega bastante devagar")]
    [InlineData("charging is slow")]
    [InlineData("slow charging")]
    [InlineData("la recharge est lente")]
    public void CarregarDevagarEUmaQueixaSo(string text) =>
        Assert.Equal([AssistantTopic.Charging], AssistantGuide.MatchAll(text));

    [Theory]
    [InlineData("pt")]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("fr")]
    public void OsTextosDosTemasSaoReconhecidosERespostasEstaoTraduzidas(string language)
    {
        var previous = L10n.Current;
        try
        {
            L10n.Set(language);
            var report = DeviceAreasTests.Android();
            report.Set("battery.capacity", "fail", "52%");
            report.Set("security.accounts", "warn", "2 conta(s)");
            foreach (var topic in Enum.GetValues<AssistantTopic>())
            {
                foreach (var personal in new[] { true, false })
                    Assert.Equal(topic, AssistantGuide.Match(AssistantGuide.TopicText(topic, personal)));
                foreach (var r in new[] { report, new DeviceReport() })
                {
                    var answer = AssistantGuide.Answer(topic, r, canApply: true);
                    var texts = answer.Evidence.Select(e => e.Text).Append(answer.Text).Concat(
                        answer.Proposal is { } p ? [p.Title, p.Explanation, p.ButtonText] : []).ToList();
                    DeviceAreasTests.AssertSafe(texts);
                    Assert.All(texts, t => Assert.False(t.StartsWith("assistant.", StringComparison.Ordinal), t));
                }
            }
        }
        finally { L10n.Set(previous); }
    }

    [Fact]
    public void SemMedicoesDizQueNaoSabeEPropoeTestar()
    {
        var answer = AssistantGuide.Answer(AssistantTopic.Hot, new DeviceReport { Platform = "android" }, canApply: true);

        Assert.Empty(answer.Evidence);
        Assert.Equal(L10n.T("assistant.answer.unknown"), answer.Text);
        Assert.Equal(AssistantAction.RunTests, answer.Proposal!.Action);
    }

    [Fact]
    public void CadaProvaCitaUmaMedicaoEAArea()
    {
        var r = DeviceAreasTests.Android();
        r.Set("battery.capacity", "fail", "52%");

        var answer = AssistantGuide.Answer(AssistantTopic.BatteryDrain, r, canApply: true);

        var evidence = Assert.Single(answer.Evidence);
        Assert.Contains("52", evidence.Text);
        Assert.Equal(DeviceArea.Battery, evidence.Area);
        Assert.Equal(AssistantAction.AddBatteryToQuote, answer.Proposal!.Action);
    }

    [Fact]
    public void ResolverSoComAparelhoAndroidLigadoEAcaoDeSoftware()
    {
        var r = DeviceAreasTests.Android();
        r.Set("storage", "info", "93% usado");

        Assert.Equal(AssistantAction.OpenResolver,
            AssistantGuide.Answer(AssistantTopic.Slow, r, canApply: true).Proposal!.Action);
        Assert.NotEqual(AssistantAction.OpenResolver,
            AssistantGuide.Answer(AssistantTopic.Slow, r, canApply: false).Proposal?.Action);
        r.Platform = "ios";
        Assert.NotEqual(AssistantAction.OpenResolver,
            AssistantGuide.Answer(AssistantTopic.Slow, r, canApply: true).Proposal?.Action);
    }

    [Fact]
    public void VenderEnumeraOQueFalta()
    {
        var r = new DeviceReport { Platform = "ios" };
        r.Set("security.findmy", "skipped", "indeterminado");

        var answer = AssistantGuide.Answer(AssistantTopic.Selling, r, canApply: false);

        Assert.Contains(answer.Evidence, e => e.Area == DeviceArea.Security);
        Assert.Contains(answer.Evidence, e => e.Area == DeviceArea.Screen);
        Assert.Contains(answer.Evidence, e => e.Area == DeviceArea.Exterior);
        Assert.Equal(AssistantAction.RunTests, answer.Proposal!.Action);
    }

    [Theory]
    [InlineData("android", "device.sim", "fail", "NETWORK_LOCKED", true)]
    [InlineData("android", "device.sim", "warn", "PIN_REQUIRED", false)]
    [InlineData("ios", "device.sim", "warn", "NetworkLocked", true)]
    [InlineData("android", "security.root", "warn", "sim", true)]
    [InlineData("android", "security.bootloader", "warn", "unlocked", true)]
    [InlineData("android", "logs.panics", "warn", "3", true)]
    [InlineData("android", "security.bootloader", "skipped", "prop ausente", true)]
    [InlineData("android", "security.mdm", "skipped", "indeterminado", true)]
    public void VenderNaoDizProntoComBloqueiosOuFalhasGraves(string platform, string key, string status, string value, bool blocked)
    {
        L10n.Set("pt");
        var r = new DeviceReport { Platform = platform };
        r.Set("test.touch", "pass", "ok");
        r.Set("test.screen", "pass", "ok");
        r.Set("checklist.frame", "pass", "ok");
        r.Set(key, status, value);

        var answer = AssistantGuide.Answer(AssistantTopic.Selling, r, canApply: true);

        Assert.Equal(blocked, answer.Text != L10n.T("assistant.answer.selling.ready"));
        Assert.Equal(blocked ? 1 : 0, answer.Evidence.Count);
    }

    [Fact]
    public void SemTelemovelLigadoNaoOfereceComecarOsTestes()
    {
        L10n.Set("pt");
        var r = new DeviceReport { Platform = "android" };

        var offline = AssistantGuide.Answer(AssistantTopic.Screen, r, canApply: false, canTest: false).Proposal!;

        Assert.Equal("", offline.ButtonText);
        Assert.Equal(L10n.T("assistant.action.runtests.connect.explain"), offline.Explanation);
        Assert.NotEqual("", AssistantGuide.Answer(AssistantTopic.Screen, r, canApply: false).Proposal!.ButtonText);
    }

    [Theory]
    [InlineData("checklist.charge_port", AssistantTopic.Charging)]
    [InlineData("power.charge", AssistantTopic.Charging)]
    [InlineData("battery.capacity", AssistantTopic.BatteryDrain)]
    public void AreaBateriaPerguntaPelaFalhaQueMostra(string key, AssistantTopic expected)
    {
        var r = new DeviceReport { Platform = "android" };
        r.Set("battery.health", "pass", "Good");
        r.Set(key, "fail", "62%");

        var area = DeviceAreasPresenter.Build(r, DeviceStatePresenter.Build(r)).Single(a => a.Area == DeviceArea.Battery);

        Assert.Equal(expected, AssistantGuide.TopicFor(area));
    }

    [Fact]
    public void SugereNoMaximoTresTemasComOsProvaveisPrimeiro()
    {
        var r = DeviceAreasTests.Android();
        r.Set("power.charge", "warn", "0 mA");

        var topics = AssistantGuide.SuggestedTopics(r);

        Assert.Equal(AssistantTopic.Charging, topics[0]);
        Assert.Equal(3, topics.Distinct().Count());
        Assert.Equal(3, AssistantGuide.SuggestedTopics(new DeviceReport()).Count);
    }

    [Fact]
    public void AquecimentoSemTelemovelLigadoPedeParaOLigar()
    {
        L10n.Set("pt");
        var report = new DeviceReport { Platform = "android" };
        report.Set("perf.thermal", "warn", "SoC pico 62°C, célula pico 44°C");
        var offline = AssistantGuide.Answer(AssistantTopic.Hot, report, canApply: false).Proposal!;
        Assert.Equal(L10n.T("assistant.action.savereport.connect.title"), offline.Title);
        Assert.Equal(AssistantAction.OpenResolver,
            AssistantGuide.Answer(AssistantTopic.Hot, report, canApply: true).Proposal!.Action);
    }

    [Theory]
    [InlineData(AssistantTopic.BatteryDrain, "battery.capacity", AssistantAction.AddBatteryToQuote)]
    [InlineData(AssistantTopic.BatteryDrain, "battery.health", AssistantAction.AddBatteryToQuote)]
    [InlineData(AssistantTopic.Charging, "power.charge", AssistantAction.AddPortToQuote)]
    [InlineData(AssistantTopic.Charging, "usb.stability", AssistantAction.AddPortToQuote)]
    [InlineData(AssistantTopic.Charging, "perf.usb", AssistantAction.AddPortToQuote)]
    [InlineData(AssistantTopic.Charging, "checklist.charge_port", AssistantAction.AddPortToQuote)]
    [InlineData(AssistantTopic.Screen, "test.touch", AssistantAction.AddScreenToQuote)]
    [InlineData(AssistantTopic.Screen, "test.screen", AssistantAction.AddScreenToQuote)]
    [InlineData(AssistantTopic.Screen, "test.edges", AssistantAction.AddScreenToQuote)]
    [InlineData(AssistantTopic.Screen, "checklist.screen_visual", AssistantAction.AddScreenToQuote)]
    public void PecaNoOrcamentoTrazSempreAProva(AssistantTopic topic, string key, AssistantAction action)
    {
        L10n.Set("pt");
        foreach (var (status, proposed) in new[] { ("fail", true), ("pass", false), ("skipped", false) })
        {
            var report = new DeviceReport { Platform = "android" };
            report.Set(key, status, "valor lido");
            var answer = AssistantGuide.Answer(topic, report, canApply: true);
            Assert.Equal(proposed, answer.Proposal?.Action == action);
            if (proposed) Assert.NotEmpty(answer.Evidence);
        }
    }

    [Fact]
    public void ListaDizOQueSeMediuEmVezDeRepetirONomeDaArea()
    {
        L10n.Set("pt");
        var report = new DeviceReport { Platform = "android" };
        report.Set("perf.thermal", "warn", "SoC pico 62°C, célula pico 44°C");
        report.Set("sensor.speaker", "pass", "sim");
        var areas = DeviceAreasPresenter.Build(report, DeviceStatePresenter.Build(report));
        Assert.Equal("processador até 62 °C, bateria até 44 °C", areas.Single(a => a.Area == DeviceArea.Thermal).Summary);
        Assert.Equal(L10n.T("area.value.ok"), areas.Single(a => a.Area == DeviceArea.CameraAudio).Summary);
        Assert.Null(DeviceAreasPresenter.ValueOf(report, "battery.level"));
    }
}
