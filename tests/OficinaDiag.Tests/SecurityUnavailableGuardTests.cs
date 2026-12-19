using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// Guarda da invariante de segurança: nenhuma chave security.* pode sair
/// «unavailable». O unavailable sai da cobertura e deixa a nota definitiva
/// sem a medição — aceitável para ciclos de bateria, nunca para segurança:
/// bootloader, verifier, contas, MDM ou activation lock por verificar têm
/// de contar como falta (skipped) e segurar a nota provisória para sempre.
/// </summary>
public sealed class SecurityUnavailableGuardTests
{
    [Fact]
    public async Task AndroidSemRespostaNenhuma_SegurancaNuncaSaiUnavailable()
    {
        // Pior caso possível: um aparelho que não expõe nada — todas as
        // respostas vazias. Corre o coletor inteiro (com a auditoria de
        // segurança ligada) e varre o relatório: comportamental, apanha
        // emissões presentes e futuras, inline ou nas decisões.
        var dir = Directory.CreateTempSubdirectory("oficinadiag-guard-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var exec = new DeviceExec(adb, null, (_, _, _, _, _) =>
                new ToolProcessResult("", "", 0, false, false, true));
            var collector = new AndroidCollector(exec, securityAudit: true, bugreportConsent: false);
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));

            var report = await collector.CollectAsync("SERIALGUARDA", cts.Token);

            var securityKeys = report.Results
                .Where(kv => kv.Key.StartsWith("security.", StringComparison.Ordinal))
                .ToList();
            Assert.NotEmpty(securityKeys); // o guarda tem de medir alguma coisa
            Assert.DoesNotContain(securityKeys,
                kv => kv.Value.Status == "unavailable");
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void IosCollector_SegurancaNuncaEmitidaComoUnavailable()
    {
        // As emissões de segurança do iOS (mdm/findmy) são inline no coletor
        // e não há fake barato do lockdownd — a guarda é textual sobre o
        // ficheiro onde vivem: nenhuma linha pode casar uma chave security.*
        // com «unavailable».
        var source = File.ReadAllText(
            Path.Combine(RepoRoot(), "src", "OficinaDiag.Core", "Devices", "IosCollector.cs"));
        var linhas = source.Split('\n');
        Assert.DoesNotContain(linhas, l =>
            l.Contains("security.", StringComparison.Ordinal)
            && l.Contains("unavailable", StringComparison.Ordinal));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OficinaDiag.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir.FullName;
    }
}
