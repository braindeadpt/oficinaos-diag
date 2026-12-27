using System.IO.Compression;
using System.Text;
using OficinaDiag.Devices;
using OficinaDiag.Health;
using OficinaDiag.Presentation;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// Pipeline fase 2: o parsing das leituras profundas com saídas reais de
/// três marcas (Samsung/Pixel/Xiaomi) — cada leitura declara valor,
/// «não disponível neste aparelho» ou «requer root», nunca silêncio.
/// </summary>
public sealed class DeepReadingsTests
{
    // ── fixtures sysfs de marcas reais ─────────────────────────────────
    // Samsung Galaxy S21: expõe charge_full + design no battery, sem cycles
    private const string SamsungS21Sysfs = """
        battery/cycle_count:missing
        battery/charge_full:value:4756000
        battery/charge_full_design:value:4800000
        bms/charge_full:missing
        bms/charge_full_design:missing
        max170xx_battery/charge_full:missing
        max170xx_battery/charge_full_design:missing
        """;

    // Pixel 7: cycle_count presente; alguns nós existem mas o shell não lê
    private const string Pixel7Sysfs = """
        battery/cycle_count:value:412
        battery/charge_full:denied
        battery/charge_full_design:denied
        bms/charge_full:missing
        bms/charge_full_design:missing
        max170xx_battery/charge_full:missing
        max170xx_battery/charge_full_design:missing
        """;

    // Xiaomi Redmi Note: expõe capacidade no bms, sem cycle_count
    private const string XiaomiRedmiSysfs = """
        battery/cycle_count:missing
        battery/charge_full:missing
        battery/charge_full_design:missing
        bms/charge_full:value:4900000
        bms/charge_full_design:value:5000000
        max170xx_battery/charge_full:missing
        max170xx_battery/charge_full_design:missing
        """;

    [Fact]
    public void ProbeSamsung_CargaRealComValorECiclosEmFalta()
    {
        var r = DeepReadingParsing.FromMarkedProbe("battery/charge_full", SamsungS21Sysfs, "battery/charge_full");
        Assert.Equal(ReadingState.Value, r.State);
        Assert.Equal("4756000", r.Value);

        var cycles = DeepReadingParsing.FromMarkedProbe("battery/cycle_count", SamsungS21Sysfs, "battery/cycle_count");
        Assert.Equal(ReadingState.Unavailable, cycles.State);
    }

    [Fact]
    public void ProbePixel_NegadoERaiz()
    {
        // O nó existe mas o shell não lê — é «requer root», nunca «em falta».
        var r = DeepReadingParsing.FromMarkedProbe("battery/charge_full", Pixel7Sysfs, "battery/charge_full");
        Assert.Equal(ReadingState.RequiresRoot, r.State);

        var cycles = DeepReadingParsing.FromMarkedProbe("battery/cycle_count", Pixel7Sysfs, "battery/cycle_count");
        Assert.Equal(ReadingState.Value, cycles.State);
        Assert.Equal("412", cycles.Value);
    }

    [Fact]
    public void ProbeXiaomi_CapacidadeNoBms()
    {
        var r = DeepReadingParsing.FromMarkedProbe("bms/charge_full", XiaomiRedmiSysfs, "bms/charge_full");
        Assert.Equal(ReadingState.Value, r.State);
        Assert.Equal("4900000", r.Value);
    }

    private static (Dictionary<string, string> valores, Dictionary<string, string> estados) ParseComoColetor(string dump)
    {
        // O caminho exato do coletor — os fixtures de marcas cobrem o que a
        // oficina recebe, não só o helper isolado.
        var v = new Dictionary<string, string>(StringComparer.Ordinal);
        var st = new Dictionary<string, string>(StringComparer.Ordinal);
        DeepReadingParsing.ParseMarkedSysfs(dump, v, st);
        return (v, st);
    }

    [Fact]
    public void CapacidadeReal_LidaEmBatteryComBmsNegado_NaoPuxaRoot()
    {
        // A combinação do review: valor lido no nó principal, nó alternativo
        // da MESMA família bloqueado. O «denied» efetivo é falso porque a
        // família produziu valor — simula o que o coletor passa à regra pura.
        var (valores, estados) = ParseComoColetor(SamsungS21Sysfs);
        bool AnyDenied(string[] nodes) =>
            nodes.Any(n => estados.TryGetValue(n, out var st) && st == "denied");
        string[] realNodes = ["battery/charge_full", "bms/charge_full", "max170xx_battery/charge_full"];
        string[] designNodes = ["battery/charge_full_design", "bms/charge_full_design", "max170xx_battery/charge_full_design"];
        var realOk = realNodes.Any(n => valores.ContainsKey(n));
        var designOk = designNodes.Any(n => valores.ContainsKey(n));
        var fb = DeepReadingParsing.CapacityFallbackState(realOk, designOk,
            AnyDenied(realNodes), AnyDenied(designNodes));
        // Samsung S21: real+design legíveis → sem fallback nenhum.
        Assert.Null(fb);
    }

    [Fact]
    public void CaminhoColetor_RealLegivelBmsBloqueadoDesignAusente_NaoERoot()
    {
        // A combinação exata do review: valor lido no nó principal, nó
        // alternativo da MESMA família bloqueado, design em falta. Sem o
        // filtro «denied só conta se a família não produziu valor», isto
        // sairia «requer root» — errado, porque nenhuma leitura necessária
        // está bloqueada: a percentagem falta por falta do design.
        const string probe = """
            battery/charge_full:value:4385000
            bms/charge_full:denied
            max170xx_battery/charge_full:missing
            battery/charge_full_design:missing
            bms/charge_full_design:missing
            max170xx_battery/charge_full_design:missing
            battery/cycle_count:missing
            battery/charge_counter:missing
            """;
        var (valores, estados) = ParseComoColetor(probe);
        bool AnyDenied(string[] nodes) =>
            nodes.Any(n => estados.TryGetValue(n, out var st) && st == "denied");
        string[] realNodes = ["battery/charge_full", "bms/charge_full", "max170xx_battery/charge_full"];
        string[] designNodes = ["battery/charge_full_design", "bms/charge_full_design", "max170xx_battery/charge_full_design"];
        var realOk = realNodes.Any(n => valores.ContainsKey(n));
        var designOk = designNodes.Any(n => valores.ContainsKey(n));
        var fb = DeepReadingParsing.CapacityFallbackState(realOk, designOk,
            AnyDenied(realNodes), AnyDenied(designNodes));
        Assert.NotNull(fb);
        Assert.Equal("não disponível neste aparelho", fb!.Value.state);
        // E a nota de produção para este cenário não pode mencionar root:
        // o que falta é o valor de fábrica, não uma permissão.
        Assert.True(realOk && !designOk);
    }

    [Fact]
    public void CaminhoColetor_PixelDesignNegado()
    {
        var (valores, estados) = ParseComoColetor(Pixel7Sysfs);
        Assert.Equal("412", valores["battery/cycle_count"]);
        Assert.False(valores.ContainsKey("battery/charge_full"));
        Assert.Equal("denied", estados["battery/charge_full"]);
    }

    [Fact]
    public void CaminhoColetor_SamsungEmFalta()
    {
        var (valores, estados) = ParseComoColetor(SamsungS21Sysfs);
        Assert.Equal("4756000", valores["battery/charge_full"]);
        Assert.Equal("missing", estados["battery/cycle_count"]);
    }

    [Fact]
    public void CaminhoColetor_XiaomiBms()
    {
        var (valores, _) = ParseComoColetor(XiaomiRedmiSysfs);
        Assert.Equal("4900000", valores["bms/charge_full"]);
        Assert.False(valores.ContainsKey("battery/cycle_count"));
    }

    [Fact]
    public void ProbeNulo_EmFalta()
    {
        Assert.Equal(ReadingState.Unavailable,
            DeepReadingParsing.FromMarkedProbe("k", null, "battery/cycle_count").State);
    }

    [Theory]
    [InlineData("412\n", 412)]
    [InlineData("0\n", null)]   // contador por preencher
    [InlineData("lixo\n99999999\n", null)]   // fora da gama plausível
    [InlineData(null, null)]
    public void CycleCount_Parse(string? output, int? esperado)
    {
        Assert.Equal(esperado, DeepReadingParsing.ParseCycleCount(output));
    }

    [Theory]
    [InlineData("life:0x01 0x01\neol:0x01\n", "info", "classe 1/11 (~10% de vida gasta)")]
    [InlineData("life:0x0a 0x0b\n", "warn", "classe 11/11 (~100% de vida gasta)")]
    [InlineData("life:0x02\nlife:0x9\neol:0x01\n", "warn", "classe 9/11 (~90% de vida gasta)")] // UFS, um ficheiro por tipo
    [InlineData("life:0x03 0x02\neol:0x02\n", "warn", "perto do fim, classe 3/11 (~30% de vida gasta)")]
    [InlineData("eol:0x03\n", "warn", "perto do fim")]
    [InlineData("eol:0x01\ndenied\n", "info", "reserva normal")]
    [InlineData("life:0x00 0x00\neol:0x00\n", "unavailable", "não disponível neste aparelho")] // zero é «não definido»
    [InlineData("life:0xff\neol:0x7f\n", "unavailable", "não disponível neste aparelho")]
    [InlineData("denied\n", "unavailable", "requer root")]
    [InlineData("sem nada\n", "unavailable", "não disponível neste aparelho")]
    [InlineData(null, "unavailable", "não disponível neste aparelho")]
    public void DesgasteDaMemoria(string? probe, string status, string value)
    {
        var wear = AndroidDecisions.StorageWear(probe);
        Assert.Equal((status, value), (wear.Status, wear.Value));
    }

    [Theory]
    [InlineData("IsStatusOverride: false\nThermalEventListeners:\nThermal Status: 0\nCached temperatures:\nHAL Ready: true\n", "info", "sem aviso")]
    [InlineData("Thermal Status: 2\r\nHAL Ready: true\r\n", "info", "calor moderado")]
    [InlineData("Thermal Status: 3\nHAL Ready: true\n", "warn", "calor excessivo")]
    [InlineData("Thermal Status: 0\nHAL Ready: false\n", "unavailable", "não disponível neste aparelho")] // sem sensor, zero não é «frio»
    [InlineData("IsStatusOverride: true\nThermal Status: 3\nHAL Ready: false\n", "unavailable", "não disponível neste aparelho")] // nível imposto, não lido
    [InlineData("Thermal Status: 99\nHAL Ready: true\n", "unavailable", "não disponível neste aparelho")]
    [InlineData("Can't find service: thermalservice\n", "unavailable", "não disponível neste aparelho")]
    [InlineData(null, "unavailable", "não disponível neste aparelho")]
    public void AvisoDeCalor(string? dump, string status, string value)
    {
        var heat = AndroidDecisions.HeatAlert(dump);
        Assert.Equal((status, value), (heat.Status, heat.Value));
    }

    [Theory]
    [InlineData("thermal.status", "info", "sem aviso", "sem aviso")]
    [InlineData("thermal.status", "warn", "calor excessivo", "calor excessivo, o telemóvel está a travar")]
    [InlineData("storage.wear", "warn", "perto do fim, classe 3/11 (~30% de vida gasta)", "perto do fim")]
    public void AsLeiturasNovas_SaemLegiveisESoOAvisoMexeNaNota(string key, string status, string value, string seen)
    {
        var r = new DeviceReport { Platform = "android" };
        r.Set("storage", "info", "30% usado");
        r.Set("battery.temperature", "info", "25°C");
        int? Points() => HealthScore.Compute(r).Categories.Sum(c => c.Score);
        var before = Points();
        r.Set(key, status, value);
        Assert.Equal(seen, DeviceAreasPresenter.Build(r, DeviceStatePresenter.Build(r)).SelectMany(a => a.Readings).Single(x => x.Key == key).Value);
        Assert.Equal(status == "warn", Points() < before);
    }

    // ── regra da capacidade: root só quando chega ─────────────────────

    [Theory]
    // par completo → sem estado alternativo
    [InlineData(true, true, false, false, null)]
    // real bloqueada, design legível → root resolve
    [InlineData(false, true, true, false, "requer root")]
    // design bloqueado, real legível → root resolve
    [InlineData(true, false, false, true, "requer root")]
    // real bloqueada MAS design em falta → root não chega
    [InlineData(false, false, true, false, "não disponível neste aparelho")]
    // design bloqueado MAS real em falta → idem
    [InlineData(false, false, false, true, "não disponível neste aparelho")]
    // tudo em falta → indisponível
    [InlineData(false, false, false, false, "não disponível neste aparelho")]
    // flags BRUTOS: nó alternativo negado com a família já lida não conta —
    // real legível + bms negado + design em falta → indisponível, nunca root
    [InlineData(true, false, true, false, "não disponível neste aparelho")]
    // simétrico: design legível + alternativo negado + real em falta → idem
    [InlineData(false, true, false, true, "não disponível neste aparelho")]
    public void CapacityFallback_RootSoQuandoChega(
        bool realOk, bool designOk, bool realDenied, bool designDenied, string? esperado)
    {
        var r = DeepReadingParsing.CapacityFallbackState(realOk, designOk, realDenied, designDenied);
        Assert.Equal(esperado, r?.state);
    }

    // ── bugreport: contagens e tipos, nunca conteúdo ────────────────────

    [Theory]
    [InlineData("FS/data/tombstones/tombstone_00", "tombstone")]
    [InlineData("FS/data/system/dropbox/system_app_crash@1.txt", "appcrash")]
    [InlineData("FS/data/system/dropbox/data_app_anr@2.txt", "anr")]
    [InlineData("bugreport-ramdump_kernel_panic.txt", "kernelpanic")]
    [InlineData("FS/cache/recovery/last_kmsg.10", "bootlog")]
    [InlineData("FS/data/system/dropbox/system_server_crash@3.txt", "systemcrash")]
    [InlineData("bugreport-SQQ3A.txt", null)]
    [InlineData("dumpstate_board.txt", null)]
    public void BugreportClassify_Tipos(string entrada, string? tipo)
    {
        Assert.Equal(tipo, BugreportCrashes.Classify(entrada));
    }

    [Fact]
    public void BugreportCounts_DeUmZipReal()
    {
        // Zip sintético com nomes de entradas de um bugreport real — só os
        // nomes contam, o conteúdo nunca é lido.
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var n in new[]
            {
                "bugreport-SQ3A.txt",
                "FS/data/tombstones/tombstone_00",
                "FS/data/tombstones/tombstone_01",
                "FS/data/tombstones/tombstone_02",
                "FS/data/system/dropbox/system_app_crash@1.txt",
                "FS/data/system/dropbox/data_app_anr@2.txt",
                "FS/data/system/dropbox/data_app_anr@3.txt",
                "dumpstate_board.txt",
            })
            {
                var e = zip.CreateEntry(n);
                using var w = new StreamWriter(e.Open());
                w.Write("conteúdo pessoal que nunca deve sair daqui");
            }
        }
        ms.Position = 0;
        using var read = new ZipArchive(ms);
        var counts = BugreportCrashes.CountEntries(read);

        Assert.Equal(3, counts.Tombstones);
        Assert.Equal(1, counts.AppCrashes);
        Assert.Equal(2, counts.Anrs);
        Assert.Equal(0, counts.KernelPanics);
        Assert.Equal(6, counts.Total);
    }

    [Fact]
    public void RegistosDeArranque_SoContamComPanicEscrito()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (nome, texto) in new[]
            {
                ("FS/cache/recovery/last_kmsg", "arranque normal"),
                ("FS/cache/recovery/last_kmsg.1", "arranque normal"),
                ("FS/cache/recovery/last_kmsg.2", "antes\n[ 1.0] Kernel panic - not syncing: Fatal exception\ndepois"),
            })
            {
                using var w = new StreamWriter(zip.CreateEntry(nome).Open());
                w.Write(texto);
            }
        ms.Position = 0;
        using var read = new ZipArchive(ms);
        Assert.Equal(1, BugreportCrashes.CountEntries(read).KernelPanics);
    }

    [Theory]
    [InlineData("../dumpstate-1.zip")]
    [InlineData("dumpstate-1.zip; rm -rf /sdcard")]
    [InlineData("dumpstate-*.zip")]
    [InlineData("fotos.zip")]
    [InlineData("")]
    public void ApagarRelatorio_SoComNomeExato(string nome) =>
        Assert.Throws<ArgumentException>(() => OficinaDiag.Devices.Exec.AdbCommands.RemovePhoneBugreport(nome));

    [Fact]
    public void BugreportSummarize_SoContagensETipos()
    {
        var s = BugreportCrashes.Summarize(new BugreportCrashes.Counts(2, 1, 0, 1, 0));
        Assert.Contains("2 tombstones", s);
        Assert.Contains("1 panics de kernel", s);
        Assert.DoesNotContain("conteúdo", s);

        Assert.Equal("sem crashes registados no bugreport",
            BugreportCrashes.Summarize(new BugreportCrashes.Counts(0, 0, 0, 0, 0)));
    }

    [Fact]
    public void BugreportStatus_PanicsRepetidosAvisam()
    {
        Assert.Equal("warn", BugreportCrashes.Status(new BugreportCrashes.Counts(0, 0, 0, 1, 0)));
        Assert.Equal("warn", BugreportCrashes.Status(new BugreportCrashes.Counts(6, 0, 0, 0, 0)));
        Assert.Equal("info", BugreportCrashes.Status(new BugreportCrashes.Counts(0, 5, 3, 0, 0)));
    }
}
