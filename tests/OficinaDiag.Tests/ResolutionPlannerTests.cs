using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Regras puras do separador Resolver DG-UX3.</summary>
public sealed class ResolutionPlannerTests
{
    [Fact]
    public void EstadoVazioDistingueScanFeitoDeScanPorFazer()
    {
        // Um telemóvel são mostrava «execute um scan primeiro» logo a seguir
        // ao scan — as duas situações têm de dizer coisas diferentes.
        var (semScanTitulo, semScanDesc) = ResolutionPlanner.EmptyStateCopy(false);
        var (comScanTitulo, comScanDesc) = ResolutionPlanner.EmptyStateCopy(true);

        Assert.NotEqual(semScanTitulo, comScanTitulo);
        Assert.NotEqual(semScanDesc, comScanDesc);
        // As chaves existem mesmo no dicionário — uma chave em falta caía
        // para o texto da chave crua no ecrã.
        foreach (var key in new[] { semScanTitulo, semScanDesc, comScanTitulo, comScanDesc })
            Assert.NotEqual(key, L10n.T(key));
        Assert.Contains("scan", L10n.T(semScanDesc), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ProblemaSemPassosNaoSaiComoTelemovelSemProblemas()
    {
        var report = new DeviceReport { Platform = "android" };
        report.Set("logs.crashes", "warn", DeviceValueText.CrashCountsText(0, 0, 873));

        Assert.False(ResolutionPlanner.Build(report).HasSteps);
        var (title, desc) = ResolutionPlanner.EmptyStateCopy(true, hasProblems: true);
        Assert.NotEqual(ResolutionPlanner.EmptyStateCopy(true), (title, desc));
        Assert.NotEqual(title, L10n.T(title));
        Assert.NotEqual(desc, L10n.T(desc));
        // Sem scan não há problemas conhecidos, mesmo que alguém o diga.
        Assert.Equal(ResolutionPlanner.EmptyStateCopy(false), ResolutionPlanner.EmptyStateCopy(false, hasProblems: true));
    }

    private static DeviceReport ComFalhasDe(string id)
    {
        var report = new DeviceReport { Platform = "android" };
        report.Set("logs.crashes", "warn", DeviceValueText.CrashCountsText(0, 0, 873),
            new CrashSource(id, 384, 384).Detail);
        return report;
    }

    [Fact]
    public void NfcQueFalhaSemPararTemUmPassoQueSeDesfaz()
    {
        var plan = ResolutionPlanner.Build(ComFalhasDe("nfc"));

        var finding = Assert.Single(plan.Software);
        Assert.Contains("NFC", finding.Title);
        Assert.Equal(ResolverAction.DisableNfc, Assert.Single(finding.Actions).Action);
        Assert.Equal(true, ResolutionPlanner.RecipeInputs([ResolverAction.DisableNfc])["nfcoff"]);
        Assert.Equal(false, ResolutionPlanner.RecipeInputs([ResolverAction.TrimCaches])["nfcoff"]);
        var step = Assert.Single(Recipes.EmbeddedRecipes.LoadMaintenance().Steps, s => s.Action == "android.set-nfc");
        Assert.NotNull(step.Undo);
        Assert.NotEmpty(step.When);
    }

    [Fact]
    public void NfcJaDesligado_NaoSePropoeDesligar()
    {
        var report = ComFalhasDe("nfc");
        var off = CrashSource.Of(report)! with { MinutesSinceLast = 120, Off = true };
        report.Set("logs.crashes", "warn", DeviceValueText.CrashCountsText(0, 0, 873), off.Detail);

        Assert.Equal(off, CrashSource.Of(report));
        var finding = Assert.Single(ResolutionPlanner.Build(report).Software);
        Assert.Empty(finding.Actions);
        Assert.Equal("resolver.nfc.off", finding.SummaryKey);
        var step = AssistantGuide.Answer(AssistantTopic.Slow, report, canApply: true).Proposal!;
        Assert.Equal(L10n.T("assistant.action.savereport.nfcoff.title"), step.Title);
    }

    [Fact]
    public void OQueFoiVerificadoContaOsCiclosEATemperatura()
    {
        var report = ComFalhasDe("nfc");
        report.Set("battery.temperature", "info", "23,3 °C");
        report.Set("battery.health", "pass", "Boa");
        report.Set("battery.cycles", "warn", "837");
        var checks = ResolutionPlanner.Build(report).Checks;
        Assert.Equal("pass", checks.Single(c => c.TitleKey == "resolver.check.thermal").Status);
        Assert.Equal("warn", checks.Single(c => c.TitleKey == "resolver.check.battery").Status);
    }

    [Fact]
    public void OQueNaoSeDesfazNaoDizQueSeDesfaz() =>
        Assert.All(ResolutionPlanner.Build(ComFalhasDe("nfc")).Maintenance, a => Assert.False(a.Reversible));

    [Theory]
    [InlineData("2026-12-25 04:27:52\n2026-12-25 04:32:45\n", 4)]
    [InlineData("2026-12-25 04:32:45\n", null)]                      // nenhuma falha guardada
    [InlineData("2026-12-25 04:32:45\n2026-12-25 04:27:52\n", null)] // relógio acertado para trás
    [InlineData(null, null)]
    public void AHoraDaUltimaFalhaSobreviveAoRelatorio(string? output, int? minutes)
    {
        Assert.Equal(minutes, CrashSource.MinutesBetween(output));
        var saved = CrashSource.Parse((new CrashSource("nfc", 384, 384) { MinutesSinceLast = minutes }).Detail);
        Assert.Equal(minutes, saved!.MinutesSinceLast);
        Assert.Equal(384, saved.Read);
        Assert.Equal(minutes is null, saved.LastSeen is null);
    }

    [Fact]
    public void OutraParteQueFalhaApareceSemPassoInventado()
    {
        var finding = Assert.Single(ResolutionPlanner.Build(ComFalhasDe("camera")).Software);

        Assert.Empty(finding.Actions);
        Assert.NotEqual(finding.SummaryKey, L10n.T(finding.SummaryKey));
    }

    [Fact]
    public void SemProblemasMostraOQueVerificouEAManutencaoPossivel()
    {
        var report = new DeviceReport { Platform = "android" };
        report.Set("storage", "info", "38% usado");
        report.Set("battery.health", "unavailable", null);

        var plan = ResolutionPlanner.Build(report);

        Assert.False(plan.HasSteps);
        Assert.Equal("pass", plan.Checks.Single(c => c.TitleKey == "resolver.check.storage").Status);
        Assert.Equal("skipped", plan.Checks.Single(c => c.TitleKey == "resolver.check.battery").Status);
        Assert.Equal("skipped", plan.Checks.Single(c => c.TitleKey == "resolver.check.crashes").Status);
        Assert.Equal([ResolverAction.TrimCaches, ResolverAction.CloseBackgroundApps],
            plan.Maintenance.Select(a => a.Action));
        foreach (var check in plan.Checks)
        {
            Assert.NotEqual(check.TitleKey, L10n.T(check.TitleKey));
            Assert.NotEqual("resolver.check.status." + check.Status, L10n.T("resolver.check.status." + check.Status));
        }
        Assert.Empty(ResolutionPlanner.Build(new DeviceReport { Platform = "ios" }).Maintenance);
    }

    [Fact]
    public void SemEvidenciaNaoInventaPassos()
    {
        var plan = ResolutionPlanner.Build(new DeviceReport());

        Assert.Empty(plan.Software);
        Assert.Empty(plan.Hardware);
    }

    [Fact]
    public void CalorMedidoPropoePassosReversiveis()
    {
        var report = new DeviceReport { Device = { OsVersion = "14" } };
        report.Set("perf.thermal", "warn", "aqueceu");

        var plan = ResolutionPlanner.Build(report);

        var finding = Assert.Single(plan.Software);
        Assert.Equal("thermal", finding.Key);
        Assert.Contains(finding.Actions, a => a.Action == ResolverAction.CloseBackgroundApps);
        Assert.Contains(finding.Actions, a => a.Action == ResolverAction.BatterySaver);
        Assert.Contains(finding.Actions, a => a.Action == ResolverAction.ClearSelectedCaches && a.TechnicianOnly);
    }

    // Antes do Android 13 o `pm clear --cache-only` apaga todos os dados da app.
    [Theory]
    [InlineData("9", false)]
    [InlineData("12", false)]
    [InlineData("8.1.0", false)]
    [InlineData(null, false)]
    [InlineData("13", true)]
    [InlineData("16", true)]
    public void LimparCacheDeAppsSoEPropostoDesdeOAndroid13(string? versao, bool esperado)
    {
        var report = new DeviceReport { Device = { OsVersion = versao } };
        report.Set("storage", "warn", "97% usado");

        var plan = ResolutionPlanner.Build(report);

        Assert.Equal(esperado, Assert.Single(plan.Software).Actions
            .Any(a => a.Action == ResolverAction.ClearSelectedCaches));
        Assert.Equal(esperado, plan.HasTechnicianOnlySuggestion);
    }

    [Fact]
    public void PassosEscolhidosViramInputsDaReceitaAuditada()
    {
        var inputs = ResolutionPlanner.RecipeInputs([
            ResolverAction.CloseBackgroundApps,
            ResolverAction.BatterySaver,
        ]);

        Assert.Equal(true, inputs["killall"]);
        Assert.Equal("on", inputs["saver"]);
        Assert.Equal(false, inputs["trim"]);
        Assert.Equal(false, inputs["animoff"]);
    }

    [Fact]
    public void AcoesPartilhadasTemUmaSelecaoParaDoisProblemas()
    {
        var report = new DeviceReport();
        report.Set("perf.thermal", "warn", "aquecimento");
        report.Set("storage", "warn", "97% usado");
        var groups = ResolutionPlanner.ActionGroups(ResolutionPlanner.Build(report), false);
        var close = Assert.Single(groups, g => g.Action.Action == ResolverAction.CloseBackgroundApps);
        Assert.Equal(2, close.Findings.Count);
        Assert.Equal(4, groups.Count);
        Assert.Equal(4, groups.Select(g => g.Action.Action).Distinct().Count());
    }

    [Fact]
    public void ArmazenamentoMantemAsSuasAcoesMesmoComCalor()
    {
        var report = new DeviceReport { Platform = "android", Device = { OsVersion = "14" } };
        report.Set("perf.thermal", "warn", "aquecimento");
        report.Set("storage", "warn", "97% usado");

        var plan = ResolutionPlanner.Build(report);
        var storage = Assert.Single(plan.Software, f => f.Key == "storage");
        Assert.Contains(storage.Actions, a => a.Action == ResolverAction.DisableAnimations);
        var cache = Assert.Single(ResolutionPlanner.ActionGroups(plan, true),
            g => g.Action.Action == ResolverAction.ClearSelectedCaches);
        Assert.True(cache.Action.TechnicianOnly);
        Assert.False(cache.Action.Reversible);
        Assert.DoesNotContain(ResolutionPlanner.ActionGroups(plan, false),
            g => g.Action.Action == ResolverAction.ClearSelectedCaches);
    }

    [Fact]
    public void ArmazenamentoQuaseCheioPropoeLimpeza()
    {
        var report = new DeviceReport();
        report.Set("storage", "info", "97% usado");

        var plan = ResolutionPlanner.Build(report);

        var finding = Assert.Single(plan.Software);
        Assert.Equal("storage", finding.Key);
        Assert.Contains(finding.Actions, a => a.Action == ResolverAction.TrimCaches);
    }

    [Fact]
    public void ToqueFalhadoEntraComoOrcamentoFisico()
    {
        var report = new DeviceReport();
        report.Set("test.touch", "fail", "zona morta");

        var plan = ResolutionPlanner.Build(report);

        var hardware = Assert.Single(plan.Hardware);
        Assert.Equal("screen", hardware.Key);
    }

    [Fact]
    public void ItemFisicoTemChaveManualPreservadaNoRelatorio()
    {
        Assert.Equal("service.quote.screen", ResolutionPlanner.QuoteKey("screen"));
        Assert.True(DeviceReport.IsManualKey(ResolutionPlanner.QuoteKey("screen")));
    }

    [Fact]
    public void IosNaoPropoeAcoesAdbMasMantemOrcamentoDeHardware()
    {
        var report = new DeviceReport { Platform = "ios" };
        report.Set("logs.thermal", "warn", "thermalmonitord");
        report.Set("storage", "warn", "95% usado");
        report.Set("battery.capacity", "fail", "62%");

        var plan = ResolutionPlanner.Build(report);

        Assert.Empty(plan.Software);
        Assert.False(plan.HasTechnicianOnlySuggestion);
        var hardware = Assert.Single(plan.Hardware);
        Assert.Equal("battery", hardware.Key);
    }

    [Fact]
    public void ConsumoDeBateriaNaoESuprimidoQuandoHaOutroProblemaDeSoftware()
    {
        var report = new DeviceReport { Platform = "android" };
        report.Set("storage", "warn", "95% usado");
        report.Set("perf.battery", "warn", "queda rápida");

        var plan = ResolutionPlanner.Build(report);

        Assert.Contains(plan.Software, f => f.Key == "storage");
        Assert.Contains(plan.Software, f => f.Key == "battery-drain");
    }

    [Theory]
    [InlineData("91% used", true)]
    [InlineData("88%", true)]
    [InlineData("90% livre", false)]
    [InlineData("90% free", false)]
    public void PercentagemDeArmazenamentoRespeitaUsadoVsLivre(string valor, bool esperado)
    {
        var report = new DeviceReport { Platform = "android" };
        report.Set("storage", "info", valor);

        var plan = ResolutionPlanner.Build(report);

        Assert.Equal(esperado, plan.Software.Any(f => f.Key == "storage"));
    }
}
