using OficinaDiag.Devices;
using OficinaDiag.History;
using OficinaDiag.Maintenance;
using Xunit;

namespace OficinaDiag.Tests;

public sealed class ScanHistoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"hist-{Guid.NewGuid():N}");
    private readonly string _file;
    private readonly ScanHistory _h;

    public ScanHistoryTests()
    {
        _file = Path.Combine(_dir, "history.jsonl");
        _h = new ScanHistory(_file);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static DeviceReport Rep(string serial, string? capacity = null)
    {
        var r = new DeviceReport { Platform = "android" };
        r.Device.Serial = serial;
        if (capacity is not null) r.Set("battery.capacity", "info", capacity);
        return r;
    }

    [Fact]
    public void ManutencaoAntesDeEntregarFicaNoHistoricoSemOutraLeitura()
    {
        var scan = Rep("AAA");
        _h.Add(scan);
        var other = Assert.Single(_h.All());
        Assert.Equal(HistorySaveResult.Saved, _h.SaveQuoteItem(other, "screen", "vidro"));
        scan.Maintenance = MaintenanceReport.Build(
            new MaintenanceSnapshot { StorageFreeBytes = 100 },
            new MaintenanceSnapshot { StorageFreeBytes = 800 },
            [new MaintenanceActionResult { Key = "trim-caches", LabelPt = "Limpeza", Status = "ok" }]);
        Assert.Equal(HistorySaveResult.Saved, _h.SaveMaintenance(scan));
        Assert.NotNull(Assert.Single(_h.All()).Maintenance);
        Assert.Equal(HistorySaveResult.Saved, _h.MarkDelivered(scan, "01-01-2026 10:00"));
        Assert.Equal(HistorySaveResult.Saved, _h.SaveQuoteItem(other, "port", "porta"));
        other.Set("checklist.screen_visual", "pass", "ok");
        Assert.Equal(HistorySaveResult.Saved, _h.SaveManualReport(other));
        var saved = Assert.Single(new ScanHistory(_file).All());
        Assert.Equal("ok", saved.Results["checklist.screen_visual"].Value);
        Assert.Equal(100L, saved.Maintenance!.Before!.StorageFreeBytes);
        Assert.Equal(800L, saved.Maintenance.After!.StorageFreeBytes);
        Assert.Equal("trim-caches", Assert.Single(saved.Maintenance.Actions).Key);
        Assert.Equal("vidro", saved.Results["service.quote.screen"].Value);
        Assert.Equal("porta", saved.Results["service.quote.port"].Value);
        Assert.Equal("01-01-2026 10:00", saved.Results["service.delivery"].Value);
    }

    [Fact]
    public void InspecaoAntigaNaoApagaNotasNemMedicoesMaisRecentes()
    {
        var report = DeviceReport.CreateManual("android", null);
        Assert.Equal(HistorySaveResult.Saved, _h.SaveManualReport(report));
        var stale = Assert.Single(_h.All());
        report.ChecklistNotes["screen"] = "risco";
        report.Set("test.touch", "fail", "zona morta");
        report.Notes = "orçamento pedido";
        report.PhotoPaths.Add("screen.jpg");
        Assert.Equal(HistorySaveResult.Saved, _h.SaveManualReport(report));
        stale.Notes = "outra nota";
        Assert.Equal(HistorySaveResult.Conflict, _h.SaveManualReport(stale));
        Assert.Equal("outra nota", stale.Notes);
        var saved = Assert.Single(_h.All());
        Assert.Equal("risco", saved.ChecklistNotes["screen"]);
        Assert.Equal("zona morta", saved.Results["test.touch"].Value);
        Assert.Equal("orçamento pedido", saved.Notes);
        Assert.Equal("screen.jpg", Assert.Single(saved.PhotoPaths));
        saved.ChecklistNotes.Clear();
        Assert.Equal(HistorySaveResult.Saved, _h.SaveManualReport(saved));
        Assert.Empty(Assert.Single(_h.All()).ChecklistNotes);
    }

    [Fact]
    public void InspecaoSemUsbGravaUmaVezEAceitaOrcamentoEEntrega()
    {
        var report = DeviceReport.CreateManual("android", null);
        Assert.Empty(_h.All());
        report.Set("checklist.screen_visual", "fail", "rachado");
        Assert.Equal(HistorySaveResult.Saved, _h.SaveManualReport(report));
        Assert.Equal(HistorySaveResult.Saved, _h.SaveManualReport(report));
        Assert.Equal(HistorySaveResult.Saved, _h.SaveQuoteItem(report, "screen", "vidro"));
        Assert.Equal(HistorySaveResult.Saved, _h.MarkDelivered(report, "01-01-2026 10:00"));
        var saved = Assert.Single(_h.All());
        Assert.Null(saved.Device.Serial);
        Assert.Equal("rachado", saved.Results["checklist.screen_visual"].Value);
        Assert.Equal("vidro", saved.Results["service.quote.screen"].Value);
        Assert.True(saved.Results.ContainsKey("service.delivery"));
        File.Delete(_file);
        Assert.Equal(HistorySaveResult.MissingScan, _h.SaveManualReport(report));
        Assert.Equal(HistorySaveResult.MissingScan, _h.SaveManualReport(saved));
        Assert.Equal(HistorySaveResult.MissingScan, _h.SaveQuoteItem(report, "screen", null));
        Assert.False(File.Exists(_file));
    }

    [Fact]
    public void LimpezaSemScanSoCriaEntradaQuandoHaMedicoesESemRecriarAposApagar()
    {
        var report = DeviceReport.CreateManual("android", "AAA");
        Assert.Equal(HistorySaveResult.Failed, _h.SaveMaintenance(report));
        Assert.Empty(_h.All());
        report.Maintenance = new MaintenanceReport { Before = new MaintenanceSnapshot { BatteryLevelPct = 72 } };
        Assert.Equal(HistorySaveResult.Saved, _h.SaveMaintenance(report));
        Assert.Equal(72, Assert.Single(_h.All()).Maintenance!.Before!.BatteryLevelPct);
        File.Delete(_file);
        Assert.Equal(HistorySaveResult.MissingScan, _h.SaveMaintenance(report));
        Assert.False(File.Exists(_file));
    }

    [Fact]
    public void EntregaSemEntradaNoHistoricoNaoAvancaNemAlteraOutroAparelho()
    {
        var saved = Rep("AAA");
        _h.Add(saved);
        var other = Rep("BBB");
        other.CollectedAt = saved.CollectedAt;
        Assert.Equal(HistorySaveResult.MissingScan, _h.MarkDelivered(other, "01-01-2026 10:00"));
        Assert.Equal(HistorySaveResult.MissingScan, _h.SaveQuoteItem(other, "screen", "vidro"));
        Assert.False(other.Results.ContainsKey("service.quote.screen"));
        Assert.False(other.Results.ContainsKey("service.delivery"));
        Assert.False(Assert.Single(_h.All()).Results.ContainsKey("service.delivery"));
    }

    [Fact]
    public void HistoricoAusenteNaoERecriadoParaGuardarUmaNotaOuEntrega()
    {
        var scan = Rep("AAA");
        Assert.Equal(HistorySaveResult.MissingScan, _h.SaveQuoteItem(scan, "screen", "vidro"));
        Assert.Equal(HistorySaveResult.MissingScan, _h.MarkDelivered(scan, "01-01-2026 10:00"));
        Assert.False(File.Exists(_file));
        Assert.Empty(scan.Results);
    }

    [Fact]
    public void EntregaPreservaADataOriginalEAsNotasMaisRecentes()
    {
        var scan = Rep("AAA");
        _h.Add(scan);
        var otherWindow = Assert.Single(_h.All());
        scan.Set("service.quote.screen", "info", "vidro");
        Assert.True(_h.Update(scan));
        Assert.Equal(HistorySaveResult.Saved, _h.MarkDelivered(otherWindow, "01-01-2026 10:00"));
        Assert.Equal(HistorySaveResult.Saved, _h.MarkDelivered(scan, "01-01-2026 11:00"));
        var saved = Assert.Single(_h.All());
        Assert.Equal("vidro", saved.Results["service.quote.screen"].Value);
        Assert.Equal("01-01-2026 10:00", saved.Results["service.delivery"].Value);
        Assert.Equal(saved.Results["service.delivery"].Value, scan.Results["service.delivery"].Value);
    }

    [Fact]
    public void AlterarOrcamentoNaoApagaEntregaGravadaNoutraJanela()
    {
        var scan = Rep("AAA");
        _h.Add(scan);
        var old = Assert.Single(_h.All());
        Assert.Equal(HistorySaveResult.Saved, _h.MarkDelivered(scan, "01-01-2026 10:00"));
        Assert.Equal(HistorySaveResult.Saved, _h.SaveQuoteItem(old, "screen", "vidro"));
        Assert.Equal("vidro", Assert.Single(_h.All()).Results["service.quote.screen"].Value);
        Assert.Equal(HistorySaveResult.Saved, _h.SaveQuoteItem(old, "screen", null));
        var saved = Assert.Single(_h.All());
        Assert.False(saved.Results.ContainsKey("service.quote.screen"));
        Assert.Equal("01-01-2026 10:00", saved.Results["service.delivery"].Value);
    }

    [Fact]
    public void FalhaAoGravarOrcamentoMantemAOperacaoParaNovaTentativa()
    {
        var scan = Rep("AAA");
        _h.Add(scan);
        var block = _file + ".tmp";
        Directory.CreateDirectory(block);
        Assert.Equal(HistorySaveResult.Failed, _h.SaveQuoteItem(scan, "screen", "vidro"));
        Assert.False(scan.Results.ContainsKey("service.quote.screen"));
        Directory.Delete(block);
        Assert.Equal(HistorySaveResult.Saved, _h.SaveQuoteItem(scan, "screen", "vidro", "rachado"));
        Directory.CreateDirectory(block);
        Assert.Equal(HistorySaveResult.Failed, _h.SaveQuoteItem(scan, "screen", null));
        Assert.Equal("rachado", scan.Results["service.quote.screen"].Detail);
        Assert.Equal("vidro", Assert.Single(_h.All()).Results["service.quote.screen"].Value);
        Directory.Delete(block);
        Assert.Equal(HistorySaveResult.Saved, _h.SaveQuoteItem(scan, "screen", null));
        Assert.False(scan.Results.ContainsKey("service.quote.screen"));
        Assert.False(Assert.Single(_h.All()).Results.ContainsKey("service.quote.screen"));
    }

    [Fact]
    public void EscritaBloqueadaNaoDeixaEntregaNaMemoria()
    {
        var scan = Rep("AAA");
        _h.Add(scan);
        Directory.CreateDirectory(_file + ".tmp");
        Assert.Equal(HistorySaveResult.Failed, _h.MarkDelivered(scan, "01-01-2026 10:00"));
        Assert.False(scan.Results.ContainsKey("service.delivery"));
        Assert.False(Assert.Single(_h.All()).Results.ContainsKey("service.delivery"));
    }

    [Fact]
    public void AddEAll_RoundTrip()
    {
        _h.Add(Rep("AAA"));
        _h.Add(Rep("BBB"));
        var all = _h.All();
        Assert.Equal(2, all.Count);
        Assert.Equal("AAA", all[0].Device.Serial);
    }

    [Fact]
    public void LinhaCorrompida_EIgnorada()
    {
        _h.Add(Rep("AAA"));
        File.AppendAllText(_file, "{isto não é json}\n");
        var all = _h.All();
        Assert.Single(all);
    }

    [Fact]
    public void ForSerial_CaseInsensitive()
    {
        _h.Add(Rep("abc123"));
        Assert.Single(_h.ForSerial("ABC123"));
    }

    [Fact]
    public void BatteryTrend_CaseInsensitiveEOrdenado()
    {
        var r1 = Rep("SERIAL-X", "70%");
        var r2 = Rep("serial-x", "65%");
        _h.Add(r1);
        _h.Add(r2);
        var trend = _h.BatteryTrend("Serial-X");
        Assert.Equal(2, trend.Count);
        Assert.True(trend[0].at <= trend[1].at);
    }

    [Fact]
    public void ReportSemBateria_NaoEntraNaTrend()
    {
        _h.Add(Rep("AAA")); // sem battery.capacity
        Assert.Empty(_h.BatteryTrend("AAA"));
    }

    [Fact]
    public void RoundTrip_ResultsMantemCaseInsensitive()
    {
        // Regressão: JsonInclude+private set criava um Dictionary novo com o
        // comparer por defeito — a chave guardada como "battery.capacity"
        // deixava de responder a "BATTERY.CAPACITY" depois do reload.
        _h.Add(Rep("AAA", "91%"));
        var r = _h.All()[0];
        Assert.True(r.Results.TryGetValue("BATTERY.CAPACITY", out var c));
        Assert.Equal("91%", c!.Value);
    }

    [Fact]
    public void Add_EntreInstancias_NaoPerdeLinhas()
    {
        // Duas instâncias no mesmo ficheiro (app + segundo processo) — o
        // named mutex serializa append+poda.
        var h2 = new ScanHistory(_file);
        Parallel.For(0, 20, i => (i % 2 == 0 ? _h : h2).Add(Rep($"S{i:D2}")));
        Assert.Equal(20, _h.All().Count);
    }

    [Fact]
    public void Prune_MantemFicheiroBaixoDoTeto()
    {
        // >8 MB de linhas → a poda corre no próximo Add.
        var big = new string('x', 500_000);
        for (var i = 0; i < 20; i++)
        {
            var r = Rep($"S{i}");
            r.LogsText = big; // ~0.5 MB por linha
            _h.Add(r);
        }
        var info = new FileInfo(_file);
        Assert.True(info.Length <= 8 * 1024 * 1024 + 1024,
            $"ficheiro com {info.Length} bytes depois da poda");
        // as mais recentes sobrevivem
        var all = _h.All();
        Assert.Equal("S19", all[^1].Device.Serial);
    }

    [Fact]
    public void BatteryTrend_FuncionaParaIos()
    {
        // Antes do T-02 o iOS gravava a saúde em battery.health e a tendência
        // ficava sempre vazia.
        var r1 = new DeviceReport { Platform = "ios" };
        r1.Device.Serial = "UDID-IOS";
        r1.Set("battery.capacity", "pass", "88%");
        var r2 = new DeviceReport { Platform = "ios" };
        r2.Device.Serial = "UDID-IOS";
        r2.Set("battery.capacity", "warn", "79%");
        _h.Add(r1);
        _h.Add(r2);
        var trend = _h.BatteryTrend("UDID-IOS");
        Assert.Equal(2, trend.Count);
        Assert.Equal("79%", trend[1].capacity);
    }

    [Fact]
    public void Retention_ExpiraAntigasNaLeituraENaEscrita()
    {
        var old = Rep("S-OLD");
        old.CollectedAt = DateTimeOffset.UtcNow.AddDays(-40);
        var fresh = Rep("S-NEW");
        fresh.CollectedAt = DateTimeOffset.UtcNow.AddDays(-2);
        _h.Add(old);
        _h.Add(fresh);
        Assert.Equal(2, _h.All().Count);

        _h.RetentionDays = 30;
        Assert.Single(_h.All());
        Assert.Equal("S-NEW", _h.All()[0].Device.Serial);

        // A escrita seguinte também limpa o ficheiro (o antigo não volta).
        var third = Rep("S-THIRD");
        _h.Add(third);
        Assert.Equal(2, _h.All().Count);
        Assert.DoesNotContain(_h.All(), r => r.Device.Serial == "S-OLD");
    }

    [Fact]
    public void RetentionSemLimite_NaoApagaNada()
    {
        var old = Rep("S-KEEP");
        old.CollectedAt = DateTimeOffset.UtcNow.AddDays(-400);
        _h.Add(old);
        _h.RetentionDays = 0;
        Assert.Single(_h.All());
    }

    [Fact]
    public void ClearAll_ApagaOHistoricoInteiro()
    {
        _h.Add(Rep("S1"));
        _h.Add(Rep("S2"));
        Assert.Equal(2, _h.All().Count);
        _h.ClearAll();
        Assert.Empty(_h.All());
    }

    [Fact]
    public void BatterySwappedSince_DetetaCelulaNovaESoDoMesmoAparelho()
    {
        // Em iOS o serial da célula não se repete: série diferente entre dois
        // scans do mesmo UDID = bateria trocada.
        var first = new DeviceReport { Platform = "ios" };
        first.Device.Serial = "UDID-SWAP";
        first.CollectedAt = new DateTimeOffset(2026, 1, 5, 10, 0, 0, TimeSpan.Zero);
        first.Set("battery.serial", "info", "OLD-1");
        _h.Add(first);

        Assert.Equal("bateria substituída desde o scan de 05-01-2026",
            _h.BatterySwappedSince("UDID-SWAP", "NEW-2"));
        // Mesma célula, outro aparelho ou sem série: nada a dizer.
        Assert.Null(_h.BatterySwappedSince("UDID-SWAP", "OLD-1"));
        Assert.Null(_h.BatterySwappedSince("OUTRO", "NEW-2"));
        Assert.Null(_h.BatterySwappedSince("UDID-SWAP", null));
    }

    [Fact]
    public void MutexAbandonado_NaoImpedeAEscritaSeguinte()
    {
        // Dono anterior morto com o mutex tomado: o WaitOne seguinte lança
        // AbandonedMutexException e a posse passa para nós. Sem o catch, a
        // escrita seguinte perdia-se (ou rebentava) sem ninguém dar por isso.
        var nome = ScanHistory.LockNameFor(_file);
        var dono = new Thread(() =>
        {
            using var m = new Mutex(false, nome);
            m.WaitOne(TimeSpan.FromSeconds(5));
            // sai da thread sem ReleaseMutex — o mutex fica abandonado
        });
        dono.Start();
        dono.Join();

        _h.Add(Rep("S-ABANDONADO"));
        Assert.Contains(_h.All(), r => r.Device.Serial == "S-ABANDONADO");
        // E a instância volta a escrever normalmente.
        _h.Add(Rep("S-SEGUINTE"));
        Assert.Equal(2, _h.All().Count);
    }

    // ── Update: resultados manuais gravados depois do scan ────────────

    [Fact]
    public void Update_RegravaOperfilNaEntradaDoScan()
    {
        // Regressão do antes/depois: o perfil corria depois do SCAN e a
        // entrada em disco ficava sem perf.* — o "antes" da manutenção
        // não aparecia na comparação.
        var scan = Rep("PERFIL-1");
        _h.Add(scan);

        scan.Set("perf.thermal", "info", "SoC pico 52°C");
        scan.Set("checklist.frame", "pass", "ok");
        Assert.True(_h.Update(scan));

        var guardado = _h.All().Single();
        Assert.True(guardado.Results.ContainsKey("perf.thermal"));
        Assert.True(guardado.Results.ContainsKey("checklist.frame"));
    }

    [Fact]
    public void Update_SemCorrespondencia_DevolveFalseSemTocar()
    {
        _h.Add(Rep("AAA"));
        var outro = Rep("BBB"); // nunca foi adicionado
        outro.Set("perf.usb", "pass", "estável");

        Assert.False(_h.Update(outro));
        var guardado = _h.All().Single();
        Assert.False(guardado.Results.ContainsKey("perf.usb"));
    }

    [Fact]
    public void Update_SerialDiferente_MesmoTimestamp_NaoToca()
    {
        // CollectedAt igual mas serial diferente = outro aparelho — a
        // entrada certa não pode receber medições de um telemóvel vizinho.
        var scan = Rep("AAA");
        _h.Add(scan);
        var intruso = new DeviceReport { Platform = "android" };
        intruso.Device.Serial = "BBB";
        intruso.CollectedAt = scan.CollectedAt;
        intruso.Set("perf.usb", "warn", "3 quedas");

        Assert.False(_h.Update(intruso));
        Assert.False(_h.All().Single().Results.ContainsKey("perf.usb"));
    }

    [Fact]
    public void Update_PreservaLinhasCorrompidasEOutrosAparelhos()
    {
        _h.Add(Rep("AAA"));
        _h.Add(Rep("BBB"));
        File.AppendAllText(_file, "{linha partida\n");
        var scan = _h.All().First(r => r.Device.Serial == "AAA");
        scan.Set("perf.session", "info", "168 amostras");

        Assert.True(_h.Update(scan));
        var all = _h.All();
        Assert.Equal(2, all.Count); // a linha corrompida continua ignorada
        Assert.True(all.Single(r => r.Device.Serial == "AAA")
            .Results.ContainsKey("perf.session"));
        Assert.False(all.Single(r => r.Device.Serial == "BBB")
            .Results.ContainsKey("perf.session"));
    }

    [Fact]
    public void MutexEDoFicheiro_NaoBloqueiaOutroHistorico()
    {
        var outro = Path.Combine(_dir, "outro.jsonl");
        Assert.NotEqual(ScanHistory.LockNameFor(_file), ScanHistory.LockNameFor(outro));
        new ScanHistory(outro).Add(Rep("S-OUTRO"));
        Assert.Empty(_h.All());
    }

    [Fact]
    public void BatterySwappedSince_ComparaComOScanMaisRecente()
    {
        var older = new DeviceReport { Platform = "ios" };
        older.Device.Serial = "UDID-2";
        older.CollectedAt = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        older.Set("battery.serial", "info", "A");
        var newer = new DeviceReport { Platform = "ios" };
        newer.Device.Serial = "UDID-2";
        newer.CollectedAt = new DateTimeOffset(2026, 2, 1, 9, 0, 0, TimeSpan.Zero);
        newer.Set("battery.serial", "info", "B");
        _h.Add(older);
        _h.Add(newer);

        Assert.Equal("bateria substituída desde o scan de 01-02-2026",
            _h.BatterySwappedSince("UDID-2", "C"));
    }
}
