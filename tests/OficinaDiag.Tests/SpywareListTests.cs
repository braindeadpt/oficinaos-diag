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

    [Fact]
    public async Task AAuditoriaContaAAppMasNaoDizONome()
    {
        var report = await ScanAsync(true, Pm(SpyPackage, "com.outra.app"),
            userPackages: $"package:{SpyPackage}  installer=null\npackage:com.outra.app  installer=null\n",
            accessibility: $"{SpyPackage}/{SpyPackage}.Servico:com.outra.app/.Leitor");

        var sideload = report.Results["security.audit.sideload"];
        Assert.StartsWith("2 app(s)", sideload.Value);
        Assert.Contains("com.outra.app", sideload.Detail);
        Assert.Contains("app por identificar", report.Results["security.audit.accessibility"].Detail);
        Assert.DoesNotContain(SpyPackage, ReportBuilder.ToJson(report), StringComparison.OrdinalIgnoreCase);
        // A app espiã já está no alerta: aqui só interessa a outra.
        Assert.Equal(["com.outra.app"], report.ScreenReaders!);
        Assert.DoesNotContain(nameof(DeviceReport.ScreenReaders), ReportBuilder.ToJson(report));
    }

    [Fact]
    public async Task ONomeNaoFicaQuandoAAuditoriaFalhaAMeioNemQuandoAVerificacaoNaoLeu()
    {
        var report = await ScanAsync(true, "", userPackages: $"package:{SpyPackage}  installer=null\n",
            failAt: "dumpsys package");

        Assert.Null(report.WatchApps);
        Assert.StartsWith("1 app(s)", report.Results["security.audit.sideload"].Value);
        Assert.False(report.Results.ContainsKey("security.audit.verifier"));
        Assert.DoesNotContain(SpyPackage, ReportBuilder.ToJson(report), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData($"FATAL EXCEPTION: main\nProcess: {SpyPackage}, PID: 1234", true, false)]
    [InlineData($"FATAL EXCEPTION: main\nProcess: {SpyPackage}:remoto, PID: 1234", false, false)]
    [InlineData($"at {SpyPackage}.Servico.onCreate(Servico.java:10)", true, false)]
    [InlineData($"at {SpyPackage}.Servico.onCreate(Servico.java:10)", false, false)]
    [InlineData("FATAL EXCEPTION: main\nProcess: com.outra.app, PID: 1234", true, true)]
    [InlineData("Process: com.android.phone\nat com.android.services.telephony.TelephonyConnectionService.onCreate(T.java:1)", true, true)]
    public async Task ORegistoDeFalhasNaoLevaAAppParaForaDoComputador(string crashes, bool listRead, bool kept)
    {
        var report = await ScanAsync(false, listRead ? Pm(SpyPackage) : "", crashes: crashes);

        Assert.Equal(kept, report.LogsText is not null);
        Assert.True(report.Results.ContainsKey("logs.crashes"));
        Assert.DoesNotContain(SpyPackage, ReportBuilder.ToCloudJson(report), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OsSinaisDaAuditoriaChegamAoEcra()
    {
        var report = await ScanAsync(true, Pm("com.outra.app"),
            userPackages: "package:com.outra.app  installer=null\n",
            grants: "Packages:\n  Package [com.outra.app] (abc):\n    runtime permissions:\n      android.permission.READ_SMS: granted=true\n");

        Assert.Equal("warn", report.Results["security.audit.permissions"].Status);
        Assert.Contains(L10n.T("watch.signal.permissions"), Presentation.WatchPresenter.Build(report).Signals);
    }

    private static async Task<DeviceReport> ScanAsync(bool securityAudit, string packages,
        string userPackages = "", string accessibility = "", string crashes = "", string grants = "", string? failAt = null)
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-espia-");
        try
        {
            var adb = Path.Combine(dir.FullName, "adb.exe");
            File.WriteAllText(adb, "fake");
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
            {
                var line = string.Join(' ', arguments);
                if (failAt is not null && line.Contains(failAt, StringComparison.Ordinal)) throw new InvalidOperationException();
                var output = line.EndsWith("pm list packages", StringComparison.Ordinal) ? packages
                    : line.Contains("pm list packages -3", StringComparison.Ordinal) && !line.Contains(" -d") ? userPackages
                    : line.Contains("enabled_accessibility_services", StringComparison.Ordinal) ? accessibility
                    : line.Contains("logcat", StringComparison.Ordinal) ? crashes
                    : line.Contains("dumpsys package", StringComparison.Ordinal) ? grants : "";
                return new ToolProcessResult(output, "", 0, false, false, true);
            });
            return await new AndroidCollector(exec, securityAudit, bugreportConsent: false)
                .CollectAsync("SERIALTESTE1", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally { dir.Delete(true); }
    }
}
