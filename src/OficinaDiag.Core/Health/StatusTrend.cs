using OficinaDiag.Devices;

namespace OficinaDiag.Health;

/// <summary>
/// Direção de uma linha qualquer do antes/depois, decidida só por veredictos
/// medidos. Regras honestas:
/// - A mesma gravidade é sempre neutra, mesmo com o valor mudado (95% → 85%
///   pass não é melhoria nem queda — é a mesma conclusão).
/// - skipped, unavailable e info não são medição: uma falha que passa a
///   «não testado» não é melhoria — deixou de se saber. Qualquer lado sem
///   veredicto medido torna a comparação impossível e fica neutra.
/// </summary>
public static class StatusTrend
{
    private static int Rank(string status) => status switch
    {
        "pass" => 1,
        "warn" => 2,
        "fail" => 3,
        _ => 0, // skipped / unavailable / info — não medem
    };

    public static HealthRowTrend Compare(CheckResult? before, CheckResult? now)
    {
        if (before is null || now is null) return HealthRowTrend.Neutral;
        var b = Rank(before.Status);
        var n = Rank(now.Status);
        if (b == 0 || n == 0) return HealthRowTrend.Neutral;
        if (n > b) return HealthRowTrend.Declined;
        if (n < b) return HealthRowTrend.Improved;
        return HealthRowTrend.Neutral;
    }
}
