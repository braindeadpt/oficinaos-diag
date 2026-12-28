using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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

    // Um certificado público da TheTruthSpy, da lista de origem.
    private const string SpySigner = "31A6ECECD97CF39BC4126B8745CD94A7C30BF81C";
    private const string Disguised = "com.exemplo.notas";

    [Fact]
    public void TodasAsAssinaturasTemSha1TipoEFamilia()
    {
        using var stream = typeof(SpywareList).Assembly.GetManifestResourceStream("spyware-certs.tsv")!;
        using var reader = new StreamReader(stream);
        var lines = reader.ReadToEnd().ReplaceLineEndings("\n").Split('\n').Where(l => l.Length > 0 && l[0] != '#').ToList();
        Assert.NotEmpty(lines);
        Assert.All(lines, l => Assert.Matches(@"^[0-9A-F]{40}\t(spyware|control)\t\S[^\t]*$", l));
        // A chave de teste pública do Android assina muitas apps inocentes: nunca pode acusar.
        Assert.DoesNotContain(lines, l => l.StartsWith("61ED377E85D386A8DFEE6B864BD85B0BFAA5AF81", StringComparison.Ordinal));
    }

    [Fact]
    public void AppComOutroNomeEApanhadaPelaAssinatura()
    {
        var byName = SpywareList.Find(Pm(SpyPackage, Disguised, "com.exemplo.jogo"))!;
        var all = SpywareList.AddBySigner(byName,
        [
            new(SpyPackage, [SpySigner]), // já apanhada pelo nome: não se repete
            new(Disguised, ["0000000000000000000000000000000000000000", SpySigner]),
            new("com.exemplo.jogo", ["1111111111111111111111111111111111111111"]),
            new("com.exemplo.sem", []),
        ]);
        Assert.Equal([new(Disguised, SpyFamily, WatchAppKind.Spyware, BySigner: true), new(SpyPackage, SpyFamily, WatchAppKind.Spyware)], all);
    }

    [Fact]
    public void AssinaturaNovaEAntigaDaoOMesmoCertificado()
    {
        using var key = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=Teste", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var sha1 = Convert.ToHexString(SHA1.HashData(certificate.RawData));
        var old = new X509Certificate2Collection(certificate).Export(X509ContentType.Pkcs7)!;
        var (apps, complete) = InstalledSigners.Parse(
            $"#com.exemplo.nova\r\nv2\r\n{Lines(SigningBlock(certificate.RawData))}\r\n#com.exemplo.antiga\nv1\n{Lines(old)}\n"
            + "#com.exemplo.vazia\nv1\n#com.exemplo.lixo\nv2\nAAAA\n#com.exemplo.erro\nv1\n???\n#fim\n");
        Assert.True(complete);
        Assert.Equal(["com.exemplo.nova", "com.exemplo.antiga", "com.exemplo.vazia", "com.exemplo.lixo", "com.exemplo.erro"], apps.Select(a => a.Package));
        Assert.Equal([sha1], apps[0].Certificates);
        Assert.Equal([sha1], apps[1].Certificates);
        Assert.All(apps.Skip(2), a => Assert.Empty(a.Certificates));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("#com.exemplo.nova\nv2\nAAAA", false)] // cortada a meio de uma app
    [InlineData("#", false)] // cortada logo a seguir à marca de uma app
    [InlineData("#fi", false)]
    [InlineData("#fim\n", true)] // nenhuma app de fora da Play Store
    public void SoAMarcaFinalProvaQueSeViramTodas(string? output, bool complete)
    {
        var read = InstalledSigners.Parse(output);
        Assert.Equal(complete, read.Complete);
        Assert.Empty(read.Apps);
    }

    [Fact]
    public async Task ALeituraDizQueAppsFicaramPorVerificar()
    {
        var read = await ScanAsync(false, Pm("com.exemplo.nova", SpyPackage), signers: $"#com.exemplo.nova\nv1\n#{SpyPackage}\nv1\n#fim\n");
        Assert.Equal(["com.exemplo.nova"], read.UnverifiedApps!); // a espiã já está no alerta
        Assert.DoesNotContain("com.exemplo.nova", ReportBuilder.ToJson(read));
        Assert.Empty((await ScanAsync(false, Pm("com.whatsapp"), signers: "#fim\n")).UnverifiedApps!);
        Assert.Null((await ScanAsync(false, Pm("com.whatsapp"), signers: "")).UnverifiedApps);
    }

    [Fact]
    public void ONomeDeUmaAppApanhadaPelaAssinaturaTambemNaoSai()
    {
        var report = new DeviceReport { WatchApps = [new(Disguised, SpyFamily, WatchAppKind.Spyware, BySigner: true)] };
        report.Set("security.audit.sideload", "warn", "2 app(s)", $"{Disguised}, com.exemplo.jogo");
        SpywareList.HideNames(report);
        Assert.Equal("app por identificar, com.exemplo.jogo", report.Results["security.audit.sideload"].Detail);
        Assert.True(SpywareList.Mentions($"at {Disguised}.Servico.onCreate(S.java:1)", report.WatchApps));
        Assert.False(SpywareList.Mentions("com.exemplo.jogo", report.WatchApps));
    }

    private static string Lines(byte[] data) => Convert.ToBase64String(data, Base64FormattingOptions.InsertLineBreaks);

    /// <summary>APK Signing Block v2 mínimo: um signatário, sem resumos, com um certificado.</summary>
    private static byte[] SigningBlock(byte[] certificate)
    {
        static byte[] Prefixed(byte[] data) => [.. BitConverter.GetBytes(data.Length), .. data];
        byte[] signedData = [.. Prefixed([]), .. Prefixed(Prefixed(certificate))];
        var value = Prefixed(Prefixed(Prefixed(signedData)));
        byte[] entry = [.. BitConverter.GetBytes((long)value.Length + 4), .. BitConverter.GetBytes(0x7109871a), .. value];
        var size = BitConverter.GetBytes((long)entry.Length + 24);
        return [.. size, .. entry, .. size, .. "APK Sig Block 42"u8];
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
            UnverifiedApps = [Disguised],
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
            Assert.DoesNotContain(Disguised, text, StringComparison.OrdinalIgnoreCase);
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
        string userPackages = "", string accessibility = "", string crashes = "", string grants = "", string? failAt = null, string signers = "#fim\n")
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
                    : line.Contains("APK Sig Block", StringComparison.Ordinal) ? signers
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
