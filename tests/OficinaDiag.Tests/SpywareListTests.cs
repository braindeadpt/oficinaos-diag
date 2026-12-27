using System.Text.Json;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Reports;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Comparação com a lista de apps espiãs e a garantia de que o resultado não sai do ecrã do técnico.</summary>
public class SpywareListTests
{
    private const string SpyPackage = "com.ispyoo";
    private const string SpyFamily = "TheTruthSpy";

    private static string Pm(params string[] packages) =>
        string.Concat(packages.Prepend("android").Select(p => $"package:{p}\n"));

    [Fact]
    public void TodasAsLinhasDaListaTemPacoteTipoEFamilia()
    {
        using var stream = typeof(SpywareList).Assembly.GetManifestResourceStream("spyware-android.tsv")!;
        using var reader = new StreamReader(stream);
        var lines = reader.ReadToEnd().ReplaceLineEndings("\n").Split('\n').Where(l => l.Length > 0 && l[0] != '#').ToList();
        Assert.NotEmpty(lines);
        Assert.All(lines, l => Assert.Matches(@"^[A-Za-z]\w*(\.\w+)+\t(spyware|control)\t\S[^\t]*$", l));
    }

    [Fact]
    public void AppDaListaDaOAlertaComAFamilia()
    {
        var app = Assert.Single(SpywareList.Find(Pm("com.whatsapp", SpyPackage))!);
        Assert.Equal(new WatchApp(SpyPackage, SpyFamily, WatchAppKind.Spyware), app);
    }

    [Theory]
    [InlineData("com.ispyoo.outra")] // parecido, mas não é o nome exato
    [InlineData("com.whatsapp")]
    [InlineData("com.android.settings")] // a lista tem «com.android.settings.app»
    [InlineData("com.google.android.gms")]
    public void AppForaDaListaNaoDaAlerta(string package) =>
        Assert.Empty(SpywareList.Find(Pm(package))!);

    [Fact]
    public void AppQueImitaOSistemaEApanhada() =>
        Assert.Equal(WatchAppKind.Spyware, Assert.Single(SpywareList.Find(Pm("com.android.system.app"))!).Kind);

    [Theory]
    [InlineData("com.life360.android.safetymapd")]
    [InlineData("org.findmykids.app")] // está nas duas listas da origem
    [InlineData("org.traccar.client")]
    public void AppVendidaAsClarasNuncaEChamadaEspia(string package) =>
        Assert.Equal(WatchAppKind.Control, Assert.Single(SpywareList.Find(Pm(package))!).Kind);

    [Fact]
    public void VersaoEscondidaDeUmaAppLegitimaEEspia() =>
        Assert.Equal(WatchAppKind.Spyware, Assert.Single(SpywareList.Find(Pm("org.traccar.client.hidden"))!).Kind);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Error: java.lang.SecurityException")]
    [InlineData("package:com.whatsapp\n")] // sem o pacote «android» a lista está cortada
    public void SemListaCompletaFicaPorVerificar(string? output) =>
        Assert.Null(SpywareList.Find(output));

    [Fact]
    public void AsEspiasVemPrimeiro()
    {
        var apps = SpywareList.Find(Pm("app.trackview", SpyPackage))!;
        Assert.Equal([WatchAppKind.Spyware, WatchAppKind.Control], apps.Select(a => a.Kind));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // sem conta ligada a auditoria não corre, o alerta sim
    public async Task ALeituraVerificaSempreEOAlertaNaoEntraNosResultados(bool securityAudit)
    {
        var report = await ScanAsync(securityAudit, Pm(SpyPackage));

        Assert.Equal(SpyPackage, Assert.Single(report.WatchApps!).Package);
        Assert.DoesNotContain(report.Results, kv =>
            $"{kv.Key} {kv.Value.Value} {kv.Value.Detail}".Contains(SpyFamily, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task TelemovelSemRespostaFicaPorVerificar() =>
        Assert.Null((await ScanAsync(false, "")).WatchApps);

    [Fact]
    public void OAlertaNaoSaiEmNenhumDocumentoNemEnvio()
    {
        var report = new DeviceReport
        {
            Platform = "android",
            WatchApps = [new WatchApp(SpyPackage, SpyFamily, WatchAppKind.Spyware)],
        };
        report.Set("battery.capacity", "pass", "90%");
        var tudo = new ReportBuilder.ClientDisclosure(true, true, true, true);

        string[] outputs =
        [
            ReportBuilder.ToJson(report),
            JsonSerializer.Serialize(report), // o histórico local
            ReportBuilder.ToCloudJson(report),
            ReportBuilder.ToIntakeJson(report, "Cliente", "912345678", null, null, null),
            ReportBuilder.ToHtml(report),
            ReportBuilder.ToClientHtml(report, tudo),
            JsonSerializer.Serialize(ReportBuilder.BuildClientPreview(report, tudo)),
            ReportBuilder.ToInsuranceHtml(report,
                new InsuranceForm { InsuredName = "Cliente", DamageDescription = "Ecrã partido", ShopName = "Loja" }),
        ];

        Assert.All(outputs, text =>
        {
            Assert.DoesNotContain(SpyFamily, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(SpyPackage, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(nameof(DeviceReport.WatchApps), text, StringComparison.OrdinalIgnoreCase);
        });
    }

    private static async Task<DeviceReport> ScanAsync(bool securityAudit, string packages)
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-espia-");
        try
        {
            var adb = Path.Combine(dir.FullName, "adb.exe");
            File.WriteAllText(adb, "fake");
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) => new ToolProcessResult(
                string.Join(' ', arguments).EndsWith("pm list packages", StringComparison.Ordinal) ? packages : "",
                "", 0, false, false, true));
            return await new AndroidCollector(exec, securityAudit, bugreportConsent: false)
                .CollectAsync("SERIALTESTE1", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally { dir.Delete(true); }
    }
}
