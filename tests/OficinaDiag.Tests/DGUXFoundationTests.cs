using System.Text.Json;
using System.Text.RegularExpressions;
using OficinaDiag.Cloud;
using OficinaDiag.Grading;
using OficinaDiag.Profiles;
using OficinaDiag.Zones;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Regras puras da fundação DG-UX1: graus, zonas, perfil e migrações.</summary>
public sealed class DGUXFoundationTests
{
    [Fact]
    public void GrauFuncionalCompletoSemAnomaliasEA()
    {
        var grade = GradeCalculator.Function(new FunctionGradeInput(15, 15, 0, 0));
        Assert.Equal("A", grade.Letter);
        Assert.False(grade.Provisional);
    }

    [Fact]
    public void RegraTipoBlancco_NuncaDAComTestesPorFazer()
    {
        var grade = GradeCalculator.Function(new FunctionGradeInput(15, 14, 0, 0));
        Assert.Equal("B", grade.Letter);
        Assert.True(grade.Provisional);
    }

    [Theory]
    [InlineData(1, 0, 0, "B")] // avisos impedem A mesmo com cobertura completa
    [InlineData(0, 1, 0, "C")] // uma falha funcional
    [InlineData(0, 2, 0, "D")] // várias falhas
    [InlineData(0, 1, 1, "D")] // uma falha crítica basta
    public void GrauFuncionalRefleteSeveridade(int warn, int fail, int critical, string esperado)
    {
        var grade = GradeCalculator.Function(new FunctionGradeInput(15, 15, warn, fail, critical));
        Assert.Equal(esperado, grade.Letter);
    }

    [Fact]
    public void GrauFuncionalSemTestesNaoInventaLetra()
    {
        Assert.Equal("—", GradeCalculator.Function(new FunctionGradeInput(15, 0, 0, 0)).Letter);
        Assert.Equal("—", GradeCalculator.Function(new FunctionGradeInput(0, 0, 0, 0)).Letter);
    }

    [Fact]
    public void GrauFuncionalRejeitaContagensIncoerentes()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            GradeCalculator.Function(new FunctionGradeInput(10, 11, 0, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            GradeCalculator.Function(new FunctionGradeInput(10, 10, 8, 4, 0)));
    }

    private static IEnumerable<AspectMark> TodasAsZonas(bool defect = false, AspectDefectSeverity severity = AspectDefectSeverity.Cosmetic) =>
        ZoneMap.AllZones.Select(z => new AspectMark(z, defect && z == DeviceZone.Screen, severity));

    [Fact]
    public void AspetoCompletoSemDefeitosEA()
    {
        var grade = GradeCalculator.Aspect(TodasAsZonas());
        Assert.Equal("A", grade.Letter);
        Assert.False(grade.Provisional);
    }

    [Fact]
    public void AspetoComZonasPorVerNuncaEA()
    {
        var grade = GradeCalculator.Aspect([new AspectMark(DeviceZone.Screen, false)]);
        Assert.Equal("B", grade.Letter);
        Assert.True(grade.Provisional);
    }

    [Theory]
    [InlineData(AspectDefectSeverity.Cosmetic, "B")]
    [InlineData(AspectDefectSeverity.Functional, "C")]
    [InlineData(AspectDefectSeverity.Critical, "D")]
    public void AspetoUsaAPiorSeveridade(AspectDefectSeverity severity, string esperado)
    {
        var grade = GradeCalculator.Aspect(TodasAsZonas(defect: true, severity));
        Assert.Equal(esperado, grade.Letter);
    }

    [Fact]
    public void AspetoSemInspecaoNaoInventaLetra() =>
        Assert.Equal("—", GradeCalculator.Aspect([]).Letter);

    [Fact]
    public void AspetoNaoSeAplicaContaComoZonaAvaliada()
    {
        var marcas = ZoneMap.AspectZones
            .Select(z => new AspectMark(z,
                z == DeviceZone.Sim ? AspectInspectionState.NotApplicable : AspectInspectionState.Good))
            .ToList();

        var grade = GradeCalculator.Aspect(marcas);

        Assert.Equal("A", grade.Letter);
        Assert.False(grade.Provisional);
    }

    [Fact]
    public void AspetoExteriorCompletoNaoExigeZonaInterior()
    {
        var marcas = ZoneMap.AspectZones.Select(z => new AspectMark(z, false));

        var grade = GradeCalculator.Aspect(marcas);

        Assert.DoesNotContain(DeviceZone.Interior, ZoneMap.AspectZones);
        Assert.Equal("A", grade.Letter);
        Assert.False(grade.Provisional);
    }

    [Fact]
    public void ChecklistPorZonasTemSeteZonasExterioresUnicas()
    {
        Assert.Equal(7, ZoneChecklist.ExteriorItems.Length);
        Assert.Equal(7, ZoneChecklist.ExteriorItems.Select(i => i.Zone).Distinct().Count());
        Assert.Equal(ZoneMap.AspectZones.OrderBy(z => z),
            ZoneChecklist.ExteriorItems.Select(i => i.Zone).OrderBy(z => z));
    }

    [Fact]
    public void ChecklistPorZonasCobreTodosOsDozeItensDoGraderComMesmoPeso()
    {
        Assert.Equal(Grader.ChecklistItems.Length, ZoneChecklist.Items.Length);
        Assert.Equal(ZoneChecklist.ExteriorItems.Length + ZoneChecklist.InteriorItems.Length,
            ZoneChecklist.Items.Length);
        Assert.All(ZoneChecklist.ExteriorItems, item => Assert.True(item.IsExterior));
        Assert.All(ZoneChecklist.InteriorItems, item =>
        {
            Assert.False(item.IsExterior);
            Assert.Equal(DeviceZone.Interior, item.Zone);
        });

        var graderWeights = Grader.ChecklistItems.ToDictionary(i => i.Key, i => i.Weight, StringComparer.Ordinal);
        var zoneWeights = ZoneChecklist.Items.ToDictionary(i => i.Key, i => i.Weight, StringComparer.Ordinal);
        Assert.Equal(graderWeights.Count, zoneWeights.Count);
        foreach (var (key, weight) in graderWeights)
        {
            Assert.True(zoneWeights.TryGetValue(key, out var zoneWeight), $"falta item no redesenho: {key}");
            Assert.Equal(weight, zoneWeight);
            Assert.Equal(ZoneMap.ForTest(key), ZoneChecklist.Items.Single(i => i.Key == key).Zone);
        }
    }

    [Fact]
    public void AspetoNaoDependeDaOrdemDasMarcasDaMesmaZona()
    {
        var defeitoDepoisDoBom = GradeCalculator.Aspect([
            new AspectMark(DeviceZone.Screen, false),
            new AspectMark(DeviceZone.Screen, true, AspectDefectSeverity.Critical),
        ]);
        var defeitoAntesDoBom = GradeCalculator.Aspect([
            new AspectMark(DeviceZone.Screen, true, AspectDefectSeverity.Critical),
            new AspectMark(DeviceZone.Screen, false),
        ]);

        Assert.Equal(defeitoDepoisDoBom, defeitoAntesDoBom);
        Assert.Equal("D", defeitoAntesDoBom.Letter);
    }

    [Theory]
    [InlineData("test.touch", DeviceZone.Screen)]
    [InlineData("test.brightness", DeviceZone.Screen)]
    [InlineData("sensor.multitouch", DeviceZone.Screen)]
    [InlineData("checklist.backglass", DeviceZone.Back)]
    [InlineData("test.camera_back", DeviceZone.Cameras)]
    [InlineData("checklist.buttons", DeviceZone.Buttons)]
    [InlineData("usb.stability", DeviceZone.Port)]
    [InlineData("device.sim", DeviceZone.Sim)]
    [InlineData("device.telephony", DeviceZone.Sim)]
    [InlineData("battery.capacity", DeviceZone.Interior)]
    [InlineData("battery.swap", DeviceZone.Interior)]
    [InlineData("device.wifi", DeviceZone.Interior)]
    [InlineData("device.bluetooth", DeviceZone.Interior)]
    [InlineData("storage.wear", DeviceZone.Interior)]
    [InlineData("display", DeviceZone.Screen)]
    [InlineData("test.gps", DeviceZone.Interior)]
    [InlineData("sensor.accel", DeviceZone.Interior)]
    public void ZoneMapMapeiaTestesNasZonasDoRedesenho(string key, DeviceZone zone) =>
        Assert.Equal(zone, ZoneMap.ForTest(key));

    [Fact]
    public void ZoneMapDesconhecidoNaoInventaZona() =>
        Assert.Null(ZoneMap.ForTest("security.mdm"));

    [Fact]
    public void ZoneMapTodasAsZonasTemChaveDeTraducao()
    {
        foreach (var zone in ZoneMap.AllZones)
            Assert.StartsWith("zone.", ZoneMap.L10nKey(zone));
    }

    [Fact]
    public void ChavesFisicasProduzidasTemZonaOuExcecaoExplicita()
    {
        var semZonaSemExcecao = ProducedResultKeys()
            .Where(key => ZoneMap.ForTest(key) is null)
            .Where(key => !ExcecaoSemZona(key))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

        Assert.True(semZonaSemExcecao.Count == 0,
            "chaves produzidas sem zona nem exceção explícita: " + string.Join(", ", semZonaSemExcecao));
    }

    [Fact]
    public void ChavesInventadasNaFundacaoNaoSaoProduzidasPeloMotor()
    {
        var produced = ProducedResultKeys().ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain("screen.deadpixels", produced);
        Assert.DoesNotContain("thermal.soc", produced);
        Assert.Null(ZoneMap.ForTest("screen.deadpixels"));
        Assert.Null(ZoneMap.ForTest("thermal.soc"));
    }

    private static bool ExcecaoSemZona(string key) =>
        key.StartsWith("identity.", StringComparison.Ordinal)
        || key.StartsWith("security.", StringComparison.Ordinal)
        || key is "scan" or "os.version" or "health.score" or "grade.overall" or "suggest.parts"
            or "device.activation" or "power.session" or "perf.session" or "perf.workload"
            or "logs.crashes" or "logs.bugreport" or "service.delivery";

    private static readonly Regex ResultSetKey = new(
        "\\.Set\\(\\s*\\$?\"([a-z0-9_.-]+)\"", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex PerfCheckKey = new(
        "PerfCheck\\(\\s*\"([a-z0-9_.-]+)\"", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static IEnumerable<string> ProducedResultKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dir in new[] { "OficinaDiag.Core", "OficinaDiag" })
        {
            var root = Path.Combine(RepoRoot(), "src", dir);
            foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                var normalized = file.Replace(Path.DirectorySeparatorChar, '/');
                if (normalized.Contains("/bin/") || normalized.Contains("/obj/")) continue;
                var text = File.ReadAllText(file);
                foreach (Match match in ResultSetKey.Matches(text)) keys.Add(match.Groups[1].Value);
                foreach (Match match in PerfCheckKey.Matches(text)) keys.Add(match.Groups[1].Value);
            }
        }

        // TestResultMapper expande sensor.{key} a partir dos nomes do payload;
        // estas são as chaves concretas do contrato atual.
        foreach (var key in new[]
        {
            "sensor.accel", "sensor.gyro", "sensor.orient", "sensor.light",
            "sensor.earpiece", "sensor.mic",
        })
            keys.Add(key);
        return keys;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OficinaDiag.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("raiz do repositório");
    }
}

/// <summary>Persistência isolada do perfil e migração do tema no config local.</summary>
[Collection(SerialCollection.Name)]
public sealed class DGUXPersistenceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"dgux-config-{Guid.NewGuid():N}");
    private readonly string _anterior;

    public DGUXPersistenceTests()
    {
        Directory.CreateDirectory(_dir);
        _anterior = DiagConfig.RedirectTo(_dir);
    }

    public void Dispose()
    {
        DiagConfig.RedirectTo(_anterior);
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Theory]
    [InlineData("terminal")]
    [InlineData("win95")]
    public void TemaLegadoMigraParaFluentSemErro(string theme)
    {
        File.WriteAllText(Path.Combine(_dir, "oficinaos-diag.config.json"),
            JsonSerializer.Serialize(new { Theme = theme }));
        var cfg = DiagConfig.Load();
        Assert.Equal("fluent", cfg.Theme);
    }

    [Fact]
    public void PerfilPersisteNoConfigLocal()
    {
        var cfg = new DiagConfig();
        Assert.Null(ProfileStore.Load(cfg));

        ProfileStore.Save(cfg, UserProfile.Tecnico);
        var loaded = DiagConfig.Load();
        Assert.Equal(UserProfile.Tecnico, ProfileStore.Load(loaded));
    }

    [Theory]
    [InlineData("particular", UserProfile.Particular)]
    [InlineData("balcao", UserProfile.Balcao)]
    [InlineData("balcão", UserProfile.Balcao)]
    [InlineData("tecnico", UserProfile.Tecnico)]
    [InlineData("técnico", UserProfile.Tecnico)]
    public void PerfilAceitaGrafiaComESemAcento(string value, UserProfile expected)
    {
        Assert.True(ProfileStore.TryParse(value, out var profile));
        Assert.Equal(expected, profile);
    }

    [Fact]
    public void PerfilCorrompidoCaiNaPrimeiraUtilizacao()
    {
        Assert.False(ProfileStore.TryParse("root", out _));
        Assert.Null(ProfileStore.Load(new DiagConfig { Profile = "root" }));
    }
}
