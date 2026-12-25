using System.Text.Json;
using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using OficinaDiag.Zones;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Regras puras do ecrã Estado e da vista cliente DG-UX2.</summary>
public sealed class DGUXStateTests
{
    private static DeviceReport RelatorioBase()
    {
        var r = new DeviceReport
        {
            Platform = "android",
            Device =
            {
                Brand = "Samsung", Model = "SM-G991B", MarketingName = "Galaxy S21",
                Os = "Android", OsVersion = "14", Serial = "SERIESEGREDO123",
            },
            Notes = "nota interna que nunca pode sair",
        };
        r.Set("battery.capacity", "pass", "94%", "capacidade estimada");
        r.Set("battery.serial", "info", "CELULA-SECRETA", "série da célula");
        r.Set("power.charge", "pass", "sim", "porta e cabo a carregar");
        r.Set("device.wifi", "pass", "sim", "Wi-Fi responde");
        r.Set("device.bluetooth", "pass", "sim", "Bluetooth responde");
        r.Set("storage", "info", "74 GB livres de 128 GB", "espaço livre");
        return r;
    }

    [Fact]
    public void EstadoTemAVerAntesDeEstaBemENaoTestadoComAcao()
    {
        var r = RelatorioBase();
        r.Set("perf.thermal", "warn", "41 °C", "acima do esperado em repouso");
        r.Set("checklist.sim_tray", "skipped", "não testado", "gaveta SIM");

        var state = DeviceStatePresenter.Build(r);

        var thermal = Assert.Single(state.Items, i => i.Title == L10n.T("state.item.thermal"));
        Assert.Equal("warn", thermal.Status);
        var sim = Assert.Single(state.Items, i => i.Title == L10n.T("state.item.sim"));
        Assert.Equal("skipped", sim.Status);
        Assert.True(sim.CanTest);
        var ordered = state.Items.ToList();
        Assert.True(ordered.IndexOf(thermal) < ordered.IndexOf(sim));
        Assert.Contains(state.Items, i => i.Status == "pass" && i.Title == L10n.T("state.item.battery"));
    }

    [Fact]
    public void ValorTrivialNaoAbafaODetalheNaCopia()
    {
        var r = RelatorioBase();
        var state = DeviceStatePresenter.Build(r);
        var charging = Assert.Single(state.Items, i => i.Title == L10n.T("state.item.charging"));
        // «sim, porta e cabo a carregar» não diz nada — o «sim» é resposta de
        // check, não frase. O resumo fica só com o detalhe.
        Assert.Equal("porta e cabo a carregar", charging.Summary);
    }

    [Fact]
    public void NaoVistoDoChecklistNaoAbafaODetalheNaCopia()
    {
        var r = RelatorioBase();
        r.Set("checklist.sim_tray", "skipped", "não visto", "Gaveta SIM");
        var state = DeviceStatePresenter.Build(r);
        var sim = Assert.Single(state.Items, i => i.Title == L10n.T("state.item.sim"));
        Assert.Equal("Gaveta SIM", sim.Summary);
        Assert.DoesNotContain("não visto", sim.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DetalheIgualAoResumoNaoSeRepeteNaExpansao()
    {
        var r = RelatorioBase();
        r.Set("test.touch", "fail", "zona sem resposta", "canto inferior direito não responde ao toque");
        var state = DeviceStatePresenter.Build(r);
        var screen = Assert.Single(state.Items, i => i.Title == L10n.T("state.item.screen"));
        Assert.Equal("fail", screen.Status);
        Assert.NotEmpty(screen.Summary);
        Assert.Equal("", screen.Detail);
    }

    [Fact]
    public void DetalheComVariasAnomaliasMantemAsLinhasTodas()
    {
        var r = RelatorioBase();
        r.Set("test.touch", "fail", "zona sem resposta", "canto inferior direito não responde ao toque");
        r.Set("test.edges", "warn", "margens fracas", "borda esquerda perde toques");
        var state = DeviceStatePresenter.Build(r);
        var screen = Assert.Single(state.Items, i => i.Title == L10n.T("state.item.screen"));
        Assert.Contains("zona sem resposta", screen.Detail);
        Assert.Contains("margens fracas", screen.Detail);
    }

    [Fact]
    public void TituloDizAAreaDaFalha()
    {
        var r = RelatorioBase();
        r.Set("test.touch", "fail", "zona sem resposta", "canto inferior direito não responde ao toque");
        var state = DeviceStatePresenter.Build(r);
        Assert.Single(state.Items, i => i.Title == L10n.T("state.item.screen"));
        Assert.Equal(L10n.F("state.summary.failOne", L10n.T("state.summary.area.screen")), state.Headline);
        Assert.True(char.IsUpper(state.Headline[0]) || !char.IsLetter(state.Headline[0]));
    }

    [Fact]
    public void TituloSemProblemasMantemFraseDeEstado()
    {
        // Sem o teste interativo do ecrã a leitura fica sempre provisória —
        // o «está bem» completo só aparece com a cobertura inteira.
        var r = RelatorioBase();
        Assert.Equal(L10n.T("state.headline.provisional"), DeviceStatePresenter.Build(r).Headline);
        r.Set("test.touch", "pass", "9/9 zonas", "grelha de toque preenchida");
        Assert.Equal(L10n.T("state.headline.ok"), DeviceStatePresenter.Build(r).Headline);
    }

    [Fact]
    public void ResumoContaFalhasEAtençõesPorArea()
    {
        var r = RelatorioBase();
        r.Set("test.touch", "fail", "zona sem resposta", "canto inferior direito");
        Assert.Equal(L10n.F("state.summary.failOne", L10n.T("state.summary.area.screen")),
            DeviceStatePresenter.Build(r).Headline);
        r.Set("battery.capacity", "fail", "30%", "capacidade reduzida");
        Assert.Equal(L10n.F("state.summary.failMany", 2), DeviceStatePresenter.Build(r).Headline);
        r.Set("battery.capacity", "warn", "70%", "capacidade reduzida");
        Assert.Equal(L10n.F("state.summary.failOne", L10n.T("state.summary.area.screen")),
            DeviceStatePresenter.Build(r).Headline);

        r.Set("test.touch", "warn", "toque irregular", "margens");
        r.Set("battery.capacity", "warn", "70%", "capacidade reduzida");
        Assert.Equal(L10n.F("state.summary.warnMany", 2), DeviceStatePresenter.Build(r).Headline);
        r.Set("test.touch", "pass", "ok", "ecrã responde");
        Assert.Equal(L10n.T("state.summary.warnOne"), DeviceStatePresenter.Build(r).Headline);
    }

    [Fact]
    public void SemResultadosNaoPrometeBomFuncionamento()
    {
        var report = new DeviceReport();
        var state = DeviceStatePresenter.Build(report);
        Assert.Equal(L10n.T("state.headline.empty"), state.Headline);
        Assert.Equal(L10n.T("state.summary.remainingOne"), state.Subtitle);

        report.Set("test.touch", "pass", "9/9 zonas", "toque concluído");
        state = DeviceStatePresenter.Build(report);
        Assert.Equal(L10n.T("state.headline.ok"), state.Headline);
        Assert.Equal(L10n.T("state.subtitle.one"), state.Subtitle);
    }

    [Fact]
    public void ResumoIndicaTestesPendentesNoSingularENoPlural()
    {
        var r = RelatorioBase();
        Assert.Contains(L10n.T("state.summary.remainingOne"), DeviceStatePresenter.Build(r).Subtitle);
        r.Set("checklist.sim_tray", "skipped", "não testado", "gaveta SIM");
        Assert.Contains(L10n.F("state.summary.remainingMany", 2), DeviceStatePresenter.Build(r).Subtitle);
    }

    [Theory]
    [InlineData("battery.capacity", "state.summary.area.battery", "Há um problema na bateria")]
    [InlineData("power.charge", "state.summary.area.charging", "Há um problema no carregamento")]
    public void ResumoUmaFalhaUsaArtigoDaArea(string key, string area, string pt)
    {
        var r = RelatorioBase();
        r.Set("test.touch", "pass", "ok", "ecrã responde");
        r.Set(key, "fail", "falha", "falha");
        Assert.Equal(L10n.F("state.summary.failOne", L10n.T(area)), DeviceStatePresenter.Build(r).Headline);
        if (L10n.Current == "pt") Assert.Equal(pt, DeviceStatePresenter.Build(r).Headline);
    }

    [Fact]
    public void ResumoNaoRepeteDetalheDaLista()
    {
        var r = RelatorioBase();
        r.Set("test.touch", "fail", "zona sem resposta", "canto inferior direito");
        var state = DeviceStatePresenter.Build(r);
        var screen = Assert.Single(state.Items, i => i.Title == L10n.T("state.item.screen"));
        Assert.Contains("zona sem resposta", screen.Summary + screen.Detail);
        Assert.DoesNotContain("zona sem resposta", state.Headline);
        Assert.DoesNotContain("zona sem resposta", state.Subtitle);
    }

    [Fact]
    public void DuasFalhasNaMesmaAreaContamUmaVezNoResumo()
    {
        var r = RelatorioBase();
        r.Set("test.touch", "fail", "zona sem resposta", "canto inferior direito");
        r.Set("test.edges", "fail", "margens sem resposta", "borda esquerda");
        Assert.Equal(L10n.F("state.summary.failOne", L10n.T("state.summary.area.screen")),
            DeviceStatePresenter.Build(r).Headline);
    }

    [Fact]
    public void EstadoUsaSomenteChavesReaisNosDetalhesTecnicos()
    {
        var r = RelatorioBase();
        var state = DeviceStatePresenter.Build(r);
        Assert.Contains(state.TechnicalLines, l => l.StartsWith("battery.capacity", StringComparison.Ordinal));
        Assert.DoesNotContain(state.TechnicalLines, l => l.StartsWith("thermal.soc", StringComparison.Ordinal));
        Assert.DoesNotContain(state.TechnicalLines, l => l.StartsWith("screen.deadpixels", StringComparison.Ordinal));
    }

    [Fact]
    public void MarcadoresDoMapaSeguemProblemasFisicosPorOrdem()
    {
        var r = RelatorioBase();
        r.Set("test.touch", "fail", "zona sem resposta", "canto inferior direito");
        r.Set("perf.thermal", "warn", "41 °C", "acima do esperado");

        var state = DeviceStatePresenter.Build(r);

        Assert.Equal(2, state.Markers.Count);
        Assert.Equal(DeviceZone.Screen, state.Markers[0].Zone);
        Assert.Equal(1, state.Markers[0].Number);
        Assert.Equal(DeviceZone.Interior, state.Markers[1].Zone);
        Assert.Equal(2, state.Markers[1].Number);
    }

    [Fact]
    public void MarcadorComSitioVaiParaEsseLadoDaZona()
    {
        var r = RelatorioBase();
        r.Set("test.touch", "fail", "zona sem resposta", "canto inferior direito não responde ao toque");

        var marker = Assert.Single(DeviceStatePresenter.Build(r).Markers);

        Assert.Equal(DeviceZone.Screen, marker.Zone);
        Assert.NotNull(marker.X);
        Assert.NotNull(marker.Y);
        Assert.True(marker.X > 0.75, $"x={marker.X} devia estar à direita");
        Assert.True(marker.Y > 0.70, $"y={marker.Y} devia estar em baixo");
    }

    [Fact]
    public void MarcadorSemSitioFicaSemCoordenadasParaOCentroDaZona()
    {
        var r = RelatorioBase();
        r.Set("test.touch", "fail", "zona sem resposta", "não responde ao toque");

        var marker = Assert.Single(DeviceStatePresenter.Build(r).Markers);

        Assert.Null(marker.X);
        Assert.Null(marker.Y);
    }

    [Theory]
    [InlineData("canto inferior direito", true, true)]
    [InlineData("upper left corner", false, false)]
    [InlineData("parte superior esquerda", false, false)]
    [InlineData("sem indicação de lugar", null, null)]
    public void ZoneLocationParserLePosicoesEmVariasLinguas(
        string texto, bool? direita, bool? emBaixo)
    {
        var ok = ZoneLocationParser.TryParse(DeviceZone.Screen, texto, out var x, out var y);

        Assert.Equal(direita.HasValue, ok);
        if (!ok) return;
        if (direita == true) Assert.True(x > 0.75);
        if (direita == false) Assert.True(x < 0.35);
        if (emBaixo == true) Assert.True(y > 0.70);
        if (emBaixo == false) Assert.True(y < 0.35);
    }

    [Fact]
    public void ZoneLocationParserRecusaDirecoesContraditorias()
    {
        Assert.False(ZoneLocationParser.TryParse(DeviceZone.Screen,
            "canto inferior e superior direito", out _, out _));
    }

    [Fact]
    public void CoberturaIncompletaMantemNotaProvisoria()
    {
        var r = RelatorioBase();
        var state = DeviceStatePresenter.Build(r); // o teste interativo do ecrã é sintetizado como em falta
        Assert.True(state.FunctionalGrade.Provisional);
        Assert.NotEqual("A", state.FunctionalGrade.Letter);
        Assert.Contains(L10n.T("state.summary.remainingOne"), state.Subtitle);
    }

    [Fact]
    public void LeituraIndisponivelNesteAparelhoNaoContaComoTesteEmFalta()
    {
        // Cenário real do Samsung A10 (scan de 2026-12-19): battery.cycles e
        // storage.wear são «unavailable» porque o hardware não os expõe — nunca
        // vão poder ser testados neste aparelho. Se contassem para a
        // cobertura, a nota ficava provisória para sempre e o cartão da
        // bateria dizia «Não testado» apesar de a bateria ter sido testada.
        var r = RelatorioBase();
        r.Set("battery.cycles", "unavailable", "não disponível neste aparelho",
            "este aparelho não expõe contagem de ciclos ao shell");
        r.Set("storage.wear", "unavailable", "não disponível neste aparelho",
            "UFS e a maioria dos eMMC modernos não expõem life_time ao shell");

        var state = DeviceStatePresenter.Build(r);

        // O grupo da bateria fica com o veredicto do que foi mesmo medido.
        var battery = Assert.Single(state.Items, i => i.Title == L10n.T("state.item.battery"));
        Assert.Equal("pass", battery.Status);
        Assert.False(battery.CanTest);
        Assert.DoesNotContain("Não testado", battery.Summary);

        // Cobertura: base = capacity, charge, wifi, bluetooth (4 testados)
        // + test.screen sintetizado (1 em falta) = «4 de 5». As leituras
        // indisponíveis não entram no denominador — antes do fix era «4 de 7».
        Assert.Contains("4 de 5", state.Subtitle);

        Assert.Contains(L10n.T("state.summary.remainingOne"), state.Subtitle);

        // A linha técnica continua disponível para o técnico — só a camada
        // de veredicto é que não a trata como falta.
        Assert.Contains(state.TechnicalLines, l => l.StartsWith("battery.cycles", StringComparison.Ordinal));

        // Cobertura completável: feito o teste do ecrã, o denominador fecha
        // e a nota deixa de ser provisória — mesmo com ciclos/desgaste
        // para sempre indisponíveis neste aparelho.
        r.Set("test.touch", "pass", "ok", "ecrã responde em toda a área");
        var completo = DeviceStatePresenter.Build(r);
        Assert.False(completo.FunctionalGrade.Provisional);
    }

    [Fact]
    public void GrupoSoComLeiturasIndisponiveisNaoApareceComoNaoTestado()
    {
        // Se um grupo só tiver leituras indisponíveis neste aparelho, não há
        // nada para mostrar — nem «está bem» nem «não testado».
        var r = RelatorioBase();
        r.Set("power.resistance", "unavailable", "não disponível neste aparelho",
            "o medidor de resistência da célula não existe neste hardware");
        var semFake = DeviceStatePresenter.Build(r);
        Assert.Equal("pass", Assert.Single(semFake.Items,
            i => i.Title == L10n.T("state.item.battery")).Status);

        // Sem a leitura boa da capacidade, o grupo da bateria ficaria vazio —
        // e grupos vazios não se mostram como «por testar».
        var r2 = new DeviceReport { Platform = "android" };
        r2.Set("power.resistance", "unavailable", "não disponível neste aparelho", "sem hardware");
        r2.Set("device.wifi", "pass", "sim", "Wi-Fi responde");
        var state2 = DeviceStatePresenter.Build(r2);
        Assert.DoesNotContain(state2.Items, i => i.Title == L10n.T("state.item.battery"));
    }

    [Fact]
    public void SaltoTestavelContinuaAContarComoEmFalta()
    {
        // A exceção não engole os testes que o utilizador pode mesmo correr:
        // checklist e testes interativos continuam «por testar».
        var r = RelatorioBase();
        r.Set("checklist.sim_tray", "skipped", "não testado", "gaveta SIM");
        r.Set("battery.cycles", "unavailable", "não disponível neste aparelho", "sem contador");
        var state = DeviceStatePresenter.Build(r);
        var sim = Assert.Single(state.Items, i => i.Title == L10n.T("state.item.sim"));
        Assert.Equal("skipped", sim.Status);
        Assert.True(sim.CanTest);
    }

    [Fact]
    public void IphoneFindmyIndeterminadoMantemNotaProvisoriaEMotivoVisivel()
    {
        // Find My / Activation Lock nunca é consultável por USB — todo o
        // iPhone sai do scan com security.findmy «skipped» (indeterminado).
        // Não é limitação permanente no sentido do «unavailable»: o técnico
        // consegue verificar manualmente com o cliente. Por isso conta para
        // a cobertura, segura a nota provisória e aparece como motivo —
        // uma falha de leitura nunca pode dar nota definitiva.
        var r = new DeviceReport
        {
            Platform = "ios",
            Device = { Brand = "Apple", Model = "iPhone12,1", MarketingName = "iPhone 11" },
        };
        r.Set("battery.capacity", "pass", "91%", "saúde boa");
        r.Set("power.charge", "pass", "sim", "a carregar");
        r.Set("device.wifi", "pass", "sim", "Wi-Fi responde");
        r.Set("test.touch", "pass", "ok", "ecrã responde em toda a área");
        r.Set("security.mdm", "pass", "sem supervisão", "sem perfil de gestão");
        r.Set("security.findmy", "skipped", "indeterminado",
            "Find My / Activation Lock não é consultável por USB — verificar com o cliente");

        var state = DeviceStatePresenter.Build(r);

        Assert.True(state.FunctionalGrade.Provisional);
        var security = Assert.Single(state.Items,
            i => i.Title == L10n.T("state.item.security") && i.Status == "skipped");
        Assert.Contains("Find My", security.Summary + security.Detail + security.Title,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(L10n.T("state.confirm.findmy"), security.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain("Activation Lock", security.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void SegurancaVerdeNaoApareceComoEstaBem()
    {
        var r = RelatorioBase();
        r.Set("security.mdm", "pass", "não", "sem gestão remota");
        var state = DeviceStatePresenter.Build(r);
        Assert.DoesNotContain(state.Items, i => i.Key == "security.mdm");

        r.Set("security.mdm", "warn", "sim", "perfil de gestão detetado");
        state = DeviceStatePresenter.Build(r);
        Assert.Contains(state.Items, i => i.Key == "security.mdm" && i.Status == "warn");
    }

    [Fact]
    public void OfertaIaSempreDisponivelMesmoSemAvisosDeBateriaTemperaturaOuArmazenamento()
    {
        var semProblema = DeviceStatePresenter.Build(RelatorioBase());
        Assert.Equal(L10n.T("state.ai.general.title"), semProblema.AiOfferTitle);
        Assert.Equal(L10n.T("state.ai.general.desc"), semProblema.AiOfferDescription);

        var rTermico = RelatorioBase();
        rTermico.Set("perf.thermal", "warn", "41 °C", "acima do esperado");
        Assert.Equal(L10n.T("state.ai.thermal.title"), DeviceStatePresenter.Build(rTermico).AiOfferTitle);

        var rBateria = RelatorioBase();
        rBateria.Set("battery.capacity", "warn", "72%", "abaixo do esperado");
        Assert.Equal(L10n.T("state.ai.battery.title"), DeviceStatePresenter.Build(rBateria).AiOfferTitle);

        var rEspaco = RelatorioBase();
        rEspaco.Set("storage", "warn", "95% usado", "pouco espaço livre");
        Assert.Equal(L10n.T("state.ai.storage.title"), DeviceStatePresenter.Build(rEspaco).AiOfferTitle);
    }

    [Fact]
    public void OfertaIaEBotoesIaFicamDesativadosDuranteBusyEAtivosAoSair()
    {
        var cloud = Repo.Read("src", "OficinaDiag", "MainWindow.Cloud.cs");
        var busy = Repo.Read("src", "OficinaDiag", "MainWindow.Busy.cs");
        var main = Repo.Read("src", "OficinaDiag", "MainWindow.xaml.cs");

        var updateAi = BlocoDoMetodo(cloud, "private void UpdateAiButtons()");
        Assert.Contains("_report is not null && !_aiBusy && !_busy", updateAi);
        Assert.Contains("AiButton.IsEnabled = can;", updateAi);
        Assert.Contains("MaintenanceAiButton.IsEnabled = can;", updateAi);
        Assert.Contains("AssistantScreen.SetAiEnabled(can);", updateAi);

        var beginBusy = BlocoDoMetodo(busy, "private void BeginBusy(");
        var setBusyTrue = beginBusy.IndexOf("_busy = true;", StringComparison.Ordinal);
        var updateOnEnter = beginBusy.IndexOf("UpdateAiButtons();", StringComparison.Ordinal);
        Assert.True(setBusyTrue >= 0 && updateOnEnter > setBusyTrue,
            "BeginBusy tem de chamar UpdateAiButtons() depois de definir _busy = true.");

        var endBusy = BlocoDoMetodo(busy, "private void EndBusy()");
        var setBusyFalse = endBusy.IndexOf("_busy = false;", StringComparison.Ordinal);
        var syncOnExit = endBusy.IndexOf("SyncReportButtons();", StringComparison.Ordinal);
        Assert.True(setBusyFalse >= 0 && syncOnExit > setBusyFalse,
            "EndBusy tem de chamar SyncReportButtons() depois de definir _busy = false.");

        var syncButtons = BlocoDoMetodo(main, "private void SyncReportButtons()");
        Assert.Contains("UpdateAiButtons();", syncButtons);

        // Transições diretas de _busy fora de BeginBusy/EndBusy também sincronizam os botões IA.
        foreach (var ficheiro in new[]
                 {
                     "MainWindow.TestBench.cs",
                     "MainWindow.Perf.cs",
                     "MainWindow.Maintenance.cs",
                     "MainWindow.CorujaInstall.cs",
                 })
        {
            var src = Repo.Read("src", "OficinaDiag", ficheiro);
            var enterIdx = src.IndexOf("_busy = true;", StringComparison.Ordinal);
            Assert.True(enterIdx >= 0, $"{ficheiro}: esperado _busy = true");
            var afterEnter = src[enterIdx..Math.Min(src.Length, enterIdx + 120)];
            Assert.Contains("UpdateAiButtons();", afterEnter);

            var exitIdx = src.IndexOf("_busy = false;", StringComparison.Ordinal);
            Assert.True(exitIdx >= 0, $"{ficheiro}: esperado _busy = false");
            var afterExit = src[exitIdx..Math.Min(src.Length, exitIdx + 400)];
            Assert.True(
                afterExit.Contains("UpdateAiButtons();", StringComparison.Ordinal)
                || afterExit.Contains("SyncReportButtons();", StringComparison.Ordinal),
                $"{ficheiro}: saída de _busy tem de reativar os botões IA");
        }
    }

    private static string BlocoDoMetodo(string source, string assinatura)
    {
        var start = source.IndexOf(assinatura, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Método não encontrado: {assinatura}");
        var open = source.IndexOf('{', start);
        Assert.True(open >= 0, $"Corpo não encontrado: {assinatura}");
        var depth = 0;
        for (var i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0)
                return source[start..(i + 1)];
        }
        throw new InvalidOperationException($"Bloco por fechar: {assinatura}");
    }

    [Fact]
    public void VistaClienteSoExpoeCamposDaListaBranca()
    {
        var permitidas = new[]
        {
            nameof(CustomerPresentation.ShopName),
            nameof(CustomerPresentation.DeviceName),
            nameof(CustomerPresentation.Headline),
            nameof(CustomerPresentation.Subtitle),
            nameof(CustomerPresentation.Issues),
            nameof(CustomerPresentation.BatteryPercent),
            nameof(CustomerPresentation.BatterySummary),
            nameof(CustomerPresentation.Markers),
            nameof(CustomerPresentation.ReportQrPayload),
        };
        var reais = typeof(CustomerPresentation).GetProperties().Select(p => p.Name).Order().ToArray();
        Assert.Equal(permitidas.Order().ToArray(), reais);
    }

    [Fact]
    public void VistaClienteNaoRevelaSerieImeiNotasPrecosCodigosOuUrl()
    {
        var r = RelatorioBase();
        r.Set("identity.imei", "info", "351234567890123", "IMEI");
        r.Set("security.mdm", "fail", "ativo", "perfil de gestão interno");
        r.Set("perf.thermal", "warn", "41 °C", "acima do esperado em repouso");
        r.Raw["internal.note"] = "cliente antigo ABC12345";
        var state = DeviceStatePresenter.Build(r);
        var customer = DeviceStatePresenter.BuildCustomer(state, "Loja Centro");

        var json = JsonSerializer.Serialize(customer);
        Assert.DoesNotContain("SERIESEGREDO123", json);
        Assert.DoesNotContain("351234567890123", json);
        Assert.DoesNotContain("CELULA-SECRETA", json);
        Assert.DoesNotContain("nota interna", json);
        Assert.DoesNotContain("cliente antigo", json);
        Assert.DoesNotContain("cloud.oficinaos", json);
        Assert.DoesNotContain("http://", json);
        Assert.DoesNotContain("https://", json);
        Assert.DoesNotContain("preço", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(customer.ShopName, "SERIESEGREDO", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void VistaClienteEscondeSegurancaMesmoQuandoEFalha()
    {
        var r = RelatorioBase();
        r.Set("security.mdm", "fail", "ativo", "perfil de gestão interno");
        var customer = DeviceStatePresenter.BuildCustomer(DeviceStatePresenter.Build(r), "Loja Centro");
        Assert.Empty(customer.Issues);
        Assert.Empty(customer.Markers);
        Assert.Equal(L10n.T("client.headline.validation"), customer.Headline);
    }

    [Fact]
    public void VistaClienteComCoberturaIncompletaNaoGaranteFuncionamento()
    {
        var r = new DeviceReport();
        r.Set("battery.health", "pass", "100%");
        var customer = DeviceStatePresenter.BuildCustomer(DeviceStatePresenter.Build(r), "Loja Centro");
        Assert.Equal(L10n.T("client.headline.completed"), customer.Headline);
    }


    [Fact]
    public void TesteInterativoEmFaltaNaoDuplicaAEtiquetaDoEcra()
    {
        var r = RelatorioBase();
        r.Set("display", "info", "1080 × 2400", "ecrã principal");

        var state = DeviceStatePresenter.Build(r);

        var screen = Assert.Single(state.Items, i => i.Title == L10n.T("state.item.screen"));
        Assert.Equal("skipped", screen.Status);
        Assert.True(screen.CanTest);
        Assert.DoesNotContain("—", screen.Summary);
        if (L10n.Current == "pt")
            Assert.Equal("Ainda não foi feito o teste interativo do ecrã", screen.Summary);
    }

    [Fact]
    public void VistaClienteNaoRevelaIdentificadorMesmoQueEleEstejaNoProblema()
    {
        var r = RelatorioBase();
        r.Set("battery.serial", "fail", "CELULA-SECRETA", "série da célula");

        var customer = DeviceStatePresenter.BuildCustomer(DeviceStatePresenter.Build(r), "Loja Centro");

        var json = JsonSerializer.Serialize(customer);
        Assert.DoesNotContain("CELULA-SECRETA", json);
        Assert.All(customer.Issues, issue =>
        {
            Assert.DoesNotContain("CELULA-SECRETA", issue.Title);
            Assert.DoesNotContain("CELULA-SECRETA", issue.Summary);
        });
    }

    [Fact]
    public void VistaClienteNaoRevelaUrlOuPrecoDoTextoTecnico()
    {
        var r = RelatorioBase();
        r.Set("perf.thermal", "warn", "ver https://cloud.oficinaos.app/x", "41 °C");
        var customer = DeviceStatePresenter.BuildCustomer(DeviceStatePresenter.Build(r), "Loja Centro");
        Assert.DoesNotContain("https://", JsonSerializer.Serialize(customer));

        r = RelatorioBase();
        r.Set("perf.thermal", "warn", "reparação estimada 120 €", "41 °C");
        customer = DeviceStatePresenter.BuildCustomer(DeviceStatePresenter.Build(r), "Loja Centro");
        Assert.DoesNotContain("120 €", JsonSerializer.Serialize(customer));
    }

    [Fact]
    public void GrauFuncionalContaCadaCheckENaoOGrupoVisual()
    {
        // Duas falhas no mesmo grupo visual (Wi-Fi + Bluetooth são as duas
        // «Interior»/conectividade). Se o grau contasse grupos, seria uma
        // falha só e saía C; a regra Blancco conta checks reais — duas
        // falhas funcionais são D.
        var r = RelatorioBase();
        r.Set("device.wifi", "fail", "não responde", "sem Wi-Fi");
        r.Set("device.bluetooth", "fail", "não responde", "sem Bluetooth");

        var state = DeviceStatePresenter.Build(r);

        Assert.Equal("D", state.FunctionalGrade.Letter);
    }

    [Fact]
    public void FalhaCriticaDeSegurancaContaParaOGrauMesmoSemAparecerVerde()
    {
        var r = RelatorioBase();
        r.Set("security.mdm", "fail", "ativo", "perfil de gestão interno");

        var state = DeviceStatePresenter.Build(r);

        Assert.Equal("D", state.FunctionalGrade.Letter);
    }

    [Fact]
    public void VistaClienteMostraBateriaEmPercentagemQuandoExiste()
    {
        var customer = DeviceStatePresenter.BuildCustomer(
            DeviceStatePresenter.Build(RelatorioBase()), "Loja Centro");
        Assert.Equal(94, customer.BatteryPercent);
        Assert.Equal(L10n.T("client.battery.good"), customer.BatterySummary);
    }

    [Theory]
    [InlineData("SM-A105F")]
    [InlineData("SM-A105FN")]
    [InlineData("SM-A105G")]
    [InlineData("SM-A105M")]
    public void TabelaResolveGalaxyA10NasVariantesDoAparelhoDoDono(string codigo)
    {
        Assert.Equal("Galaxy A10", ModelNameTable.Lookup(codigo));
    }

    [Theory]
    [InlineData("good", "Boa")]
    [InlineData("warm", "Boa")]
    [InlineData("cool", "Boa")]
    [InlineData("overheat", "Sobreaquecida")]
    [InlineData("hot", "Sobreaquecida")]
    [InlineData("dead", "Avariada")]
    [InlineData("over-voltage", "Tensão excessiva")]
    [InlineData("cold", "Fria")]
    [InlineData("failure", "Falha")]
    [InlineData("unknown", "Desconhecida")]
    [InlineData("valor-que-o-kernel-inventou", "Desconhecida")]
    public void EstadosDeBateriaEmInglesTemTraducaoSimples(string cru, string esperado)
    {
        Assert.Equal(esperado, DeviceValueText.Simple("battery.health", cru));
    }

    [Fact]
    public void PercentagemDeBateriaIosNaoViraDesconhecida()
    {
        Assert.Equal("74%", DeviceValueText.Simple("battery.health", "74%"));
    }

    [Theory]
    [InlineData("battery.status", "charging", "a carregar")]
    [InlineData("battery.status", "valor-inventado", "desconhecido")]
    [InlineData("battery.technology", "Li-ion", "iões de lítio")]
    [InlineData("battery.technology", "valor-inventado", "desconhecida")]
    public void EnumsDeBateriaForaDaTabelaCaemNaReserva(string key, string cru, string esperado)
    {
        Assert.Equal(esperado, DeviceValueText.Simple(key, cru));
    }

    [Fact]
    public void ValoresCruEmInglesNaoChegamAoPerfilSimples()
    {
        var r = RelatorioBase();
        r.Device.Brand = "samsung";
        r.Device.Model = "SM-A105FN";
        r.Device.MarketingName = "Galaxy A10";
        r.Set("battery.health", "warn", "overheat");
        r.Set("device.sim", "fail", "NETWORK_LOCKED", "operadora: MEO");
        r.Set("security.bootloader", "warn", "orange",
            "Bootloader verification state (green = stock, locked)");
        r.Set("security.build", "warn", "test-keys", "Test-keys build — software modificado");
        r.Set("security.selinux", "warn", "Permissive", "SELinux desativado — software modificado");
        r.Set("logs.crashes", "warn", "2 app crashes, 5 ANRs, 8 de sistema",
            "falhas repetidas de componentes de sistema — investigar");
        r.Set("security.audit.permissions", "warn", "2 apps com permissões sensíveis",
            "com.exemplo.loja: android.permission.SEND_SMS — SMS/contactos fora da loja oficial: rever instalação");

        var state = DeviceStatePresenter.Build(r);
        var visivel = string.Join('\n',
            new[] { state.DeviceName, state.Headline, state.Subtitle }
                .Concat(state.Facts.Select(f => f.Label + " " + f.Value))
                .Concat(state.Items.SelectMany(i => new[] { i.Title, i.Summary, i.Detail })));

        foreach (var cru in new[]
        {
            "overheat", "NETWORK_LOCKED", "Bootloader verification state", "test-keys",
            "Permissive", "app crashes", "ANRs", "SM-A105FN", "android.permission", "SEND_SMS", "com.exemplo",
        })
            Assert.DoesNotContain(cru, visivel, StringComparison.OrdinalIgnoreCase);

        Assert.Equal("Samsung Galaxy A10", state.DeviceName);
        Assert.Contains("Sobreaquecida", visivel);
        Assert.Contains("bloqueado à operadora", visivel);
        Assert.Contains("desbloqueado", visivel);
        Assert.Contains("compilação de teste", visivel);
        Assert.Contains("modo permissivo", visivel);
        Assert.Contains("falhas de aplicações: 2", visivel);
        Assert.Contains("app “exemplo loja”", visivel);
        Assert.Contains("enviar SMS", visivel);
        Assert.Contains("SMS/contactos fora da loja oficial", visivel);
    }

    [Fact]
    public void AuditoriaSimplesMantemAppPermissaoEOrigemLegiveis()
    {
        var detail = DeviceValueText.Detail("security.audit.permissions",
            "com.exemplo.loja: READ_CONTACTS, SEND_SMS (via com.android.vending), " +
            "com.outra.app: READ_SMS (via origem desconhecida) — rever com o cliente");

        Assert.Equal(
            "app “exemplo loja”: ler contactos, enviar SMS (origem: Play Store), " +
            "app “outra app”: ler SMS (origem desconhecida) — rever com o cliente",
            detail);
        Assert.DoesNotContain("com.exemplo", detail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("READ_CONTACTS", detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AuditoriaSemInventarioMantemSoOrientacaoSimples()
    {
        var detail = DeviceValueText.Detail("security.audit.permissions",
            "dumpsys package ilegível — permissões sensíveis não auditadas");

        Assert.Equal("permissões sensíveis não auditadas", detail);
    }

    [Fact]
    public void IdentificadoresDeRedeInfoFicamSoNoPerfilTecnico()
    {
        var r = RelatorioBase();
        r.Set("device.wifi", "info", "AA:BB:CC:DD:EE:FF");
        r.Set("device.bluetooth", "info", "11:22:33:44:55:66");
        r.Set("device.baseband", "info", "A105FXXU3CVD2");

        var state = DeviceStatePresenter.Build(r);
        var visivel = string.Join('\n', state.Items.SelectMany(i => new[] { i.Title, i.Summary, i.Detail }));

        Assert.DoesNotContain("AA:BB:CC:DD:EE:FF", visivel);
        Assert.DoesNotContain("11:22:33:44:55:66", visivel);
        Assert.DoesNotContain("A105FXXU3CVD2", visivel);
        Assert.Contains(state.TechnicalLines, l => l.Contains("AA:BB:CC:DD:EE:FF", StringComparison.Ordinal));
    }

    [Fact]
    public void LinhasTecnicasPodemManterCodigoETokenCru()
    {
        var r = RelatorioBase();
        r.Device.Model = "SM-A105FN";
        r.Device.MarketingName = "Galaxy A10";
        r.Set("security.bootloader", "warn", "orange", "nota técnica");

        var state = DeviceStatePresenter.Build(r);

        Assert.Contains(state.TechnicalLines,
            l => l.StartsWith("security.bootloader", StringComparison.Ordinal) && l.Contains("orange", StringComparison.Ordinal));
    }

    [Fact]
    public void NaoTestadoUsaODetalheSemTextoGeradoRedundante()
    {
        var r = RelatorioBase();
        r.Set("checklist.sim_tray", "skipped", "não testado", "Ainda não foi verificada a gaveta SIM");

        var state = DeviceStatePresenter.Build(r);
        var sim = Assert.Single(state.Items, i => i.Title == L10n.T("state.item.sim"));

        Assert.Equal("Ainda não foi verificada a gaveta SIM", sim.Summary);
        Assert.DoesNotContain("Não testado,", sim.Summary, StringComparison.OrdinalIgnoreCase);
    }
}
