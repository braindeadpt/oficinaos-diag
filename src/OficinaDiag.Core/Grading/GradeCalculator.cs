using OficinaDiag.Zones;

namespace OficinaDiag.Grading;

/// <summary>Grau simples A–D com indicação de cobertura provisória.</summary>
public sealed record SimpleGrade(string Letter, bool Provisional)
{
    public static readonly SimpleGrade None = new("—", true);
}

/// <summary>Contagem agregada dos testes funcionais executados no aparelho.</summary>
public sealed record FunctionGradeInput(
    int TotalTests,
    int TestedCount,
    int WarnCount,
    int FailCount,
    int CriticalFailCount = 0);

/// <summary>Severidade de um defeito de aspeto — espelha o checklist físico.</summary>
public enum AspectDefectSeverity
{
    Cosmetic = 0,
    Functional = 1,
    Critical = 2,
}

/// <summary>Resultado da inspeção de uma zona física.</summary>
public enum AspectInspectionState
{
    Good,
    Defect,
    /// <summary>A zona não existe neste aparelho (ex.: gaveta SIM num iPhone só-eSIM) — conta como avaliada.</summary>
    NotApplicable,
}

/// <summary>Marca de inspeção física de uma zona; Severity só conta em defeito.</summary>
public sealed record AspectMark(
    DeviceZone Zone,
    AspectInspectionState State,
    AspectDefectSeverity Severity = AspectDefectSeverity.Cosmetic)
{
    /// <summary>Construtor da fundação DG-UX1 — true = defeito, false = bom.</summary>
    public AspectMark(DeviceZone zone, bool isDefect, AspectDefectSeverity severity = AspectDefectSeverity.Cosmetic)
        : this(zone, isDefect ? AspectInspectionState.Defect : AspectInspectionState.Good, severity)
    {
    }

    public bool IsDefect => State == AspectInspectionState.Defect;
}

/// <summary>
/// Calcula o piso funcional (testes) e o grau de aspeto (inspeção física).
/// A regra tipo Blancco é explícita: enquanto houver algo por avaliar, o grau
/// nunca é A e fica marcado como provisório. O Grader usa este piso e acrescenta
/// as regras específicas de retoma — uma única nota para ecrã, relatório e registo.
/// </summary>
public static class GradeCalculator
{
    /// <summary>
    /// Grau funcional. Sem dados = "—"; falha crítica ou várias falhas = D;
    /// uma falha = C; avisos ou cobertura incompleta = B; só tudo testado e
    /// sem anomalias = A.
    /// </summary>
    public static SimpleGrade Function(FunctionGradeInput input)
    {
        if (input.TotalTests < 0 || input.TestedCount < 0 || input.WarnCount < 0
            || input.FailCount < 0 || input.CriticalFailCount < 0)
            throw new ArgumentOutOfRangeException(nameof(input), "contagens negativas");
        if (input.TotalTests == 0 || input.TestedCount == 0) return SimpleGrade.None;
        if (input.TestedCount > input.TotalTests)
            throw new ArgumentOutOfRangeException(nameof(input), "testados acima do total");
        if (input.WarnCount + input.FailCount > input.TestedCount)
            throw new ArgumentOutOfRangeException(nameof(input), "anomalias acima dos testados");
        if (input.CriticalFailCount > input.FailCount)
            throw new ArgumentOutOfRangeException(nameof(input), "críticas acima das falhas");

        var provisional = input.TestedCount < input.TotalTests;
        if (input.CriticalFailCount > 0 || input.FailCount >= 2) return new SimpleGrade("D", provisional);
        if (input.FailCount == 1) return new SimpleGrade("C", provisional);
        if (input.WarnCount > 0 || provisional) return new SimpleGrade("B", provisional);
        return new SimpleGrade("A", false);
    }

    /// <summary>
    /// Grau de aspeto por zonas exteriores. Uma zona sem marca é "por
    /// inspecionar"; enquanto existir uma, o conjunto é provisório e nunca
    /// sai A. «Não se aplica» é uma avaliação consciente e conta como vista;
    /// o interior fica fora porque não é aspeto exterior observável sem
    /// abrir o aparelho. O pior defeito manda: crítico D, funcional C,
    /// cosmético B.
    /// </summary>
    public static SimpleGrade Aspect(IEnumerable<AspectMark> marks)
    {
        var worst = new Dictionary<DeviceZone, (bool Evaluated, AspectDefectSeverity? Severity)>();
        foreach (var zone in ZoneMap.AspectZones)
            worst[zone] = (false, null);

        var any = false;
        foreach (var mark in marks)
        {
            // Relatórios antigos podem trazer marcas de interior (líquido,
            // áudio). Não são aspeto exterior — ignoram-se sem rebentar.
            if (!worst.TryGetValue(mark.Zone, out var current)) continue;
            any = true;
            // Uma zona pode ter várias marcas. Uma observação boa não apaga um
            // defeito já registado na mesma zona — a ordem do checklist não pode
            // mudar o grau. Guarda-se o pior defeito visto.
            AspectDefectSeverity? severity = !mark.IsDefect ? current.Severity
                : current.Severity is { } old && old > mark.Severity ? old : mark.Severity;
            worst[mark.Zone] = (true, severity);
        }
        if (!any) return SimpleGrade.None;

        var provisional = worst.Values.Any(v => !v.Evaluated);
        var worstSeverity = worst.Values.Select(v => v.Severity).Where(s => s is not null)
            .OrderByDescending(s => s).FirstOrDefault();
        return worstSeverity switch
        {
            AspectDefectSeverity.Critical => new SimpleGrade("D", provisional),
            AspectDefectSeverity.Functional => new SimpleGrade("C", provisional),
            AspectDefectSeverity.Cosmetic => new SimpleGrade("B", provisional),
            _ when provisional => new SimpleGrade("B", true),
            _ => new SimpleGrade("A", false),
        };
    }
}
