using OficinaDiag.Grading;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// Regressão do checklist morto em relatórios novos: `SetState` lia
/// `_state[key]` com o indexer e lançava `KeyNotFoundException` no primeiro
/// item marcado, engolida pelo handler global da UI — o técnico marcava e
/// nada acontecia, e o APPLY gravava zero linhas.
/// </summary>
public sealed class ChecklistMarksTests
{
    [Fact]
    public void MarcarItemSemMarcaNaoRebenta()
    {
        var marcas = new Dictionary<string, int>();

        var marca = ChecklistMarks.Toggle(marcas, "checklist.frame", 1);

        Assert.Equal(1, marca);
        Assert.Equal(1, marcas["checklist.frame"]);
    }

    [Fact]
    public void PremirOMesmoBotaoOutraVezDesmarca()
    {
        var marcas = new Dictionary<string, int>();
        ChecklistMarks.Toggle(marcas, "checklist.frame", 2);

        var marca = ChecklistMarks.Toggle(marcas, "checklist.frame", 2);

        Assert.Equal(0, marca);
        Assert.Equal(0, marcas["checklist.frame"]);
    }

    [Fact]
    public void PremirOutroBotaoTrocaAMarca()
    {
        var marcas = new Dictionary<string, int>();
        ChecklistMarks.Toggle(marcas, "checklist.frame", 1);

        var marca = ChecklistMarks.Toggle(marcas, "checklist.frame", 3);

        Assert.Equal(3, marca);
        Assert.Equal(3, marcas["checklist.frame"]);
    }

    [Fact]
    public void ItensDiferentesNaoSeAtrapalham()
    {
        var marcas = new Dictionary<string, int>();

        ChecklistMarks.Toggle(marcas, "checklist.frame", 1);
        ChecklistMarks.Toggle(marcas, "checklist.sim_tray", 3);

        Assert.Equal(1, marcas["checklist.frame"]);
        Assert.Equal(3, marcas["checklist.sim_tray"]);
    }

    [Theory]
    [InlineData(1, "pass")]
    [InlineData(2, "fail")]
    [InlineData(3, "skipped")]
    [InlineData(4, "info")]
    public void CadaMarcaTemOEstadoDoRelatorio(int marca, string esperado)
    {
        Assert.Equal(esperado, ChecklistMarks.Status(marca));
    }

    [Fact]
    public void NaoSeAplicaContaComoZonaVista()
    {
        var marcas = ZoneChecklist.Items.ToDictionary(i => i.Key, _ => 1);
        marcas["checklist.sim_tray"] = 4;
        marcas["checklist.frame"] = 3;

        Assert.Equal(ZoneChecklist.Items.Length - 1, ZoneChecklist.EvaluatedCount(marcas));
        Assert.Equal(ZoneChecklist.ExteriorItems.Length - 1, ZoneChecklist.EvaluatedExteriorCount(marcas));
    }

    [Fact]
    public void AplicarZonasGravaNotaDoDefeitoENaoSeAplica()
    {
        var relatorio = new Devices.DeviceReport();
        var marcas = new Dictionary<string, int>
        {
            ["checklist.frame"] = 2,
            ["checklist.sim_tray"] = 4,
        };
        var notas = new Dictionary<string, string>
        {
            ["checklist.frame"] = "risco leve, canto superior esquerdo",
        };

        var aplicadas = ChecklistMarks.ApplyZones(relatorio, marcas, notas, item => item.Key);

        Assert.Equal(2, aplicadas);
        Assert.Equal("fail", relatorio.Results["checklist.frame"].Status);
        Assert.Contains("risco leve", relatorio.Results["checklist.frame"].Detail);
        Assert.Equal("info", relatorio.Results["checklist.sim_tray"].Status);
        Assert.Equal("não se aplica", relatorio.Results["checklist.sim_tray"].Value);
        Assert.Equal("risco leve, canto superior esquerdo", relatorio.ChecklistNotes["checklist.frame"]);
    }

    [Fact]
    public void AplicarZonasGravaOsCincoItensFuncionaisELiquidoImpoeTetoD()
    {
        var relatorio = new Devices.DeviceReport { Platform = "android" };
        relatorio.Set("scan", "pass", "completo");
        relatorio.Set("battery.capacity", "pass", "92%");
        relatorio.Set("test.touch", "pass", "ok");

        var marcas = new Dictionary<string, int>
        {
            ["checklist.liquid"] = ChecklistMarks.Defect,
            ["checklist.biometrics"] = ChecklistMarks.Good,
            ["checklist.speaker"] = ChecklistMarks.Good,
            ["checklist.earpiece"] = ChecklistMarks.NotApplicable,
            ["checklist.mic"] = ChecklistMarks.Good,
        };
        var notas = new Dictionary<string, string>
        {
            ["checklist.liquid"] = "oxidação visível na gaveta SIM",
        };

        var aplicadas = ChecklistMarks.ApplyZones(relatorio, marcas, notas, item => item.Key);

        Assert.Equal(5, aplicadas);
        Assert.Equal("fail", relatorio.Results["checklist.liquid"].Status);
        Assert.Equal("oxidação visível na gaveta SIM", relatorio.ChecklistNotes["checklist.liquid"]);
        Assert.Equal("pass", relatorio.Results["checklist.biometrics"].Status);
        Assert.Equal("pass", relatorio.Results["checklist.speaker"].Status);
        Assert.Equal("info", relatorio.Results["checklist.earpiece"].Status);
        Assert.Equal("pass", relatorio.Results["checklist.mic"].Status);
        Assert.Equal("D", Grader.Compute(relatorio).Grade);
    }

    [Fact]
    public void DefeitoInteriorNaoAlteraGrauDeAspetoExterior()
    {
        var marcas = ZoneChecklist.ExteriorItems.ToDictionary(i => i.Key, _ => ChecklistMarks.Good);
        marcas["checklist.liquid"] = ChecklistMarks.Defect;

        Assert.Equal(7, ZoneChecklist.EvaluatedExteriorCount(marcas));
        Assert.Equal(8, ZoneChecklist.EvaluatedCount(marcas));

        var aspectMarks = ZoneChecklist.Items
            .Where(item => marcas.TryGetValue(item.Key, out var state) && state is 1 or 2 or 4)
            .Select(item => new AspectMark(
                item.Zone,
                marcas[item.Key] == ChecklistMarks.Defect ? AspectInspectionState.Defect : AspectInspectionState.Good,
                (AspectDefectSeverity)item.Weight));

        var aspect = GradeCalculator.Aspect(aspectMarks);
        Assert.Equal("A", aspect.Letter);
        Assert.False(aspect.Provisional);
    }

    [Fact]
    public void AplicarZonasDesmarcadoRemoveMarcaAnterior()
    {
        var relatorio = new Devices.DeviceReport();
        relatorio.Set("checklist.frame", "fail", "defeito", "mossa");
        relatorio.ChecklistNotes["checklist.frame"] = "mossa";

        var aplicadas = ChecklistMarks.ApplyZones(relatorio,
            new Dictionary<string, int>(), new Dictionary<string, string>(), item => item.Key);

        Assert.Equal(0, aplicadas);
        Assert.False(relatorio.Results.ContainsKey("checklist.frame"));
        Assert.False(relatorio.ChecklistNotes.ContainsKey("checklist.frame"));
    }

    [Fact]
    public void AplicarEscreveAsLinhasMarcadasNoRelatorio()
    {
        var relatorio = new Devices.DeviceReport();
        var marcas = new Dictionary<string, int>
        {
            ["checklist.frame"] = 1,
            ["checklist.backglass"] = 3,
        };

        var aplicadas = ChecklistMarks.Apply(relatorio, marcas, item => item.LabelPt);

        Assert.Equal(2, aplicadas);
        Assert.Equal("pass", relatorio.Results["checklist.frame"].Status);
        Assert.Equal("skipped", relatorio.Results["checklist.backglass"].Status);
        // Só as marcadas entram: um item por olhar não vira «não testado».
        Assert.False(relatorio.Results.ContainsKey("checklist.buttons"));
    }

    [Fact]
    public void SemMarcasNaoEscreveNada()
    {
        var relatorio = new Devices.DeviceReport();

        var aplicadas = ChecklistMarks.Apply(relatorio, new Dictionary<string, int>(), item => item.LabelPt);

        Assert.Equal(0, aplicadas);
        Assert.Empty(relatorio.Results);
    }
}
