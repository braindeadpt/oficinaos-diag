using System.Text.Json;
using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using OficinaDiag.Reports;
using Xunit;

namespace OficinaDiag.Tests;

public class ReportBuilderTests
{
    private static DeviceReport Sample() => new()
    {
        Platform = "android",
        Device = new DeviceIdentity { Brand = "Samsung", Model = "SM-G991B", Os = "Android", OsVersion = "14", Serial = "R5X" },
    };

    // HtmlEncode codifica acentos como entidades numéricas — os asserts de
    // conteúdo comparam o texto descodificado; o selo verifica o HTML cru.
    private static string Dec(string html) => System.Net.WebUtility.HtmlDecode(html);

    [Fact]
    public void RelatorioClienteTraduzValoresENomeComercial()
    {
        var r = Sample();
        r.Device.Brand = "samsung";
        r.Device.Model = "SM-A105FN";
        r.Device.MarketingName = "Galaxy A10";
        r.Set("battery.health", "warn", "overheat");

        var html = ReportBuilder.ToClientHtml(r, new ReportBuilder.ClientDisclosure());

        Assert.Contains("Samsung Galaxy A10", html);
        Assert.DoesNotContain("SM-A105FN", html);
        Assert.Contains("Sobreaquecida", html);
        Assert.DoesNotContain("overheat", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Samsung Galaxy A10 (SM-A105FN)", ReportBuilder.ToHtml(r));
    }

    [Fact]
    public void FotosIlegiveis_NaoDesaparecemSemRasto()
    {
        var r = Sample();
        r.PhotoPaths.Add(Path.Combine(Path.GetTempPath(), "oficinaos-foto-em-falta.jpg"));
        var html = ReportBuilder.ToHtml(r);
        // `continue` e `catch { }` calavam a foto: num relatório de seguradora
        // a prova que falta tem de estar dita, não omitida.
        Assert.Contains("1 foto(s) do levantamento não puderam ser incluídas", html);
        Assert.DoesNotContain("<div class=\"photos\">", html);
        // As duas vistas do relatório dizem-no: tinham ciclos de fotos
        // duplicados e a contagem existia só numa.
        Assert.Contains("1 foto(s) do levantamento não puderam ser incluídas", Dec(ReportBuilder.ToClientHtml(r)));
    }

    [Fact]
    public void AiReportHtmlEscapesRawHtml()
    {
        var md = "# Resumo\n\n<script>alert(1)</script>\n\nTexto <img src=x onerror=alert(2)> fim\n\n**ok**";
        var html = ReportBuilder.AiReportToHtml(Sample(), md);
        Assert.DoesNotContain("<script>alert(1)</script>", html);
        Assert.DoesNotContain("<img src=x", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("<strong>ok</strong>", html); // markdown normal continua a funcionar
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData(" JaVaScRiPt:void(0)")]
    [InlineData("data:text/html;base64,PHNjcmlwdD4=")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("vbscript:msgbox(1)")]
    public void SafeUrl_SoDeixaPassarHttpMailto(string url)
    {
        Assert.Equal("#", ReportBuilder.SafeUrl(url));
    }

    [Theory]
    [InlineData("https://oficinaos.pt")]
    [InlineData("http://192.168.1.10:8080/x")]
    [InlineData("mailto:loja@oficinaos.pt")]
    public void SafeUrl_MantemEsquemasLegitimos(string url)
    {
        Assert.Equal(url, ReportBuilder.SafeUrl(url));
    }

    [Fact]
    public void AiReportHtmlReescreveLinksPerigosos()
    {
        var md = "[clica](javascript:alert(1)) e [ok](https://oficinaos.pt)";
        var html = ReportBuilder.AiReportToHtml(Sample(), md);
        Assert.DoesNotContain("javascript:", html.ToLowerInvariant().Replace("&quot;", ""));
        Assert.Contains("href=\"#\"", html);
        Assert.Contains("href=\"https://oficinaos.pt\"", html);
    }

    [Fact]
    public void SerialMaliciosoEEscapadoEmTodosOsFormatos()
    {
        var r = Sample();
        r.Device.Serial = "<img src=x onerror=alert(1)>";
        var htmls = new[]
        {
            ReportBuilder.ToHtml(r),
            ReportBuilder.ToClientHtml(r),
            ReportBuilder.ToInsuranceHtml(r, new InsuranceForm
            {
                InsuredName = "Cliente",
                DamageDescription = "Queda",
                ShopName = "Loja",
            }),
        };
        foreach (var html in htmls)
        {
            Assert.DoesNotContain("<img src=x", html);
            Assert.Contains("&lt;img src=x", html);
        }
    }

    [Theory]
    // O relatório sai no design único escolhido em Opções — tokens de CSS que
    // só existem numa variante provam que o stylesheet certo foi emitido.
    [InlineData("claro", "Segoe UI Variable Text", "#1F56D6")]
    [InlineData("escuro", "Segoe UI Variable Text", "#0C1528")]
    public void HtmlSegueOTemaEscolhido(string theme, string fonte, string cor)
    {
        var html = ReportBuilder.ToHtml(Sample(), theme);
        Assert.Contains(fonte, html);
        Assert.Contains(cor, html);
        var ai = ReportBuilder.AiReportToHtml(Sample(), "# ok", theme);
        Assert.Contains(fonte, ai);
        Assert.Contains(cor, ai);
    }

    [Theory]
    // Preferências antigas/desconhecidas caem no claro: é a variante segura
    // para impressão e para clientes que abrem o HTML fora da app.
    [InlineData(null)]
    [InlineData("terminal")]
    [InlineData("win95")]
    [InlineData("fluent")]
    [InlineData("tema-que-nao-existe")]
    public void HtmlSemTemaOuComTemaLegadoCaiNoClaro(string? theme)
    {
        Assert.Contains("#F3F3F3", ReportBuilder.ToHtml(Sample(), theme));
        Assert.Contains("#F3F3F3", ReportBuilder.AiReportToHtml(Sample(), "# ok", theme));
    }

    [Fact]
    public void SafeFileToken_SanitizaSerialComPorta()
    {
        Assert.Equal("192.168.1.50_5555", ReportBuilder.SafeFileToken("192.168.1.50:5555"));
        Assert.Equal("device", ReportBuilder.SafeFileToken(null));
        Assert.Equal("AB_C", ReportBuilder.SafeFileToken("AB?C"));
    }

    [Fact]
    public void SafeCssToken_NaoDeixaEntrarMarcacao()
    {
        Assert.Equal("pass", ReportBuilder.SafeCssToken("pass"));
        Assert.Equal("grade-b", ReportBuilder.SafeCssToken("grade-b"));
        Assert.Equal("info", ReportBuilder.SafeCssToken("\"><script>alert(1)</script>"));
        Assert.Equal("d", ReportBuilder.SafeCssToken(null, "d"));
    }

    [Theory]
    [InlineData("sale", "sale")]
    [InlineData("repair", "repair")]
    public void CloudJsonIncludesPurpose(string purpose, string expected)
    {
        var r = Sample();
        r.Purpose = purpose;
        using var doc = JsonDocument.Parse(ReportBuilder.ToCloudJson(r, "pt"));
        Assert.Equal(expected, doc.RootElement.GetProperty("purpose").GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("lixo")]
    [InlineData("maintenance")]
    public void CloudJsonOmitsUnknownPurpose(string? purpose)
    {
        var r = Sample();
        r.Purpose = purpose;
        using var doc = JsonDocument.Parse(ReportBuilder.ToCloudJson(r, "pt"));
        Assert.False(doc.RootElement.TryGetProperty("purpose", out _));
    }

    [Fact]
    public void CloudJson_MascaraIdentificadoresEmTodosOsCamposLivres()
    {
        var r = Sample();
        r.Device.Serial = "ANDR0ID12345";
        r.Set("identity.serial", "info", "ANDR0ID12345");
        r.Set("identity.imei", "info", "490154203237518");
        r.Set("identity.iccid", "info", "8935300000000000001");
        r.Set("device.wifi", "info", "AA:BB:CC:DD:EE:FF");
        r.Set("battery.serial", "info", "BAT12345XYZ");
        r.LogsText = "panic maria@example.com +351 900 000 001";
        r.Notes = "cliente ligou de +351 900 000 001";

        var json = ReportBuilder.ToCloudJson(r);

        foreach (var raw in new[]
        {
            "ANDR0ID12345", "490154203237518", "8935300000000000001",
            "AA:BB:CC:DD:EE:FF", "BAT12345XYZ", "maria@example.com", "+351 900 000 001",
        })
            Assert.DoesNotContain(raw, json);

        using var doc = JsonDocument.Parse(json);
        var results = doc.RootElement.GetProperty("results");
        Assert.Equal("49•••••••••7518",
            results.GetProperty("identity.imei").GetProperty("Value").GetString());
        Assert.Equal("AA••••••EEFF",
            results.GetProperty("device.wifi").GetProperty("Value").GetString());
        Assert.Equal("info", results.GetProperty("identity.imei").GetProperty("Status").GetString());
        Assert.Equal("Android", doc.RootElement.GetProperty("device").GetProperty("os").GetString());
        var logs = doc.RootElement.GetProperty("logs").GetString()!;
        var notes = doc.RootElement.GetProperty("notes").GetString()!;
        Assert.Contains("panic", logs);
        Assert.Contains("ma", logs);
        Assert.Contains(".com", logs);
        Assert.Contains("cliente ligou de", notes);
        Assert.Contains("+3", notes);
        Assert.Contains(" 001", notes);
    }

    [Fact]
    public void CloudJson_PreservaModelosTecnicosSemAbrirMaoDosSeriaisConhecidos()
    {
        var r = Sample();
        r.Device.Model = "iPhone14,2";
        r.Device.Serial = "ANDR0ID12345";
        r.Set("identity.model", "info", "M2012K11AG");
        r.Set("identity.fingerprint", "info",
            "samsung/o1sxxx/o1s:14/UP1A.231005.007/S991BXXU9EWL1:user/release-keys");
        r.Set("identity.serial", "info", "ANDR0ID12345");

        using var doc = JsonDocument.Parse(ReportBuilder.ToCloudJson(r));

        Assert.Equal("iPhone14,2", doc.RootElement.GetProperty("device").GetProperty("model").GetString());
        Assert.Equal("M2012K11AG",
            doc.RootElement.GetProperty("results").GetProperty("identity.model").GetProperty("Value").GetString());
        Assert.Equal("samsung/o1sxxx/o1s:14/UP1A.231005.007/S991BXXU9EWL1:user/release-keys",
            doc.RootElement.GetProperty("results").GetProperty("identity.fingerprint").GetProperty("Value").GetString());
        Assert.DoesNotContain("ANDR0ID12345", doc.RootElement.GetRawText());
    }

    [Fact]
    public void CloudJsonPurposeOverride_SemGravarNoRelatorio()
    {
        var r = Sample();
        r.Purpose = "sale";
        using var doc = JsonDocument.Parse(ReportBuilder.ToCloudJson(r, "pt", "maintenance"));
        Assert.Equal("maintenance", doc.RootElement.GetProperty("purpose").GetString());
        Assert.Equal("sale", r.Purpose); // o override é só deste pedido à Cloud
    }

    [Fact]
    public void ToClientHtml_LocalizaEmEnEsFrEMantemSeloDeIntegridade()
    {
        var r = Sample();
        r.Set("grade.overall", "info", "B", "Sem falhas críticas");
        r.Set("battery.health", "fail", "dead");
        r.Set("checklist.liquid", "pass", "ok");

        var disclosure = new ReportBuilder.ClientDisclosure(Serial: true, Notes: false, Photos: false, Restricted: true);

        var en = ReportBuilder.ToClientHtml(r, disclosure, comparison: null, lang: "en");
        Assert.Contains("<html lang=\"en\">", en);
        Assert.Contains("Device report", en);
        Assert.Contains("What we checked", en);
        Assert.Contains("Battery — health", en);
        Assert.Contains("Physical inspection — liquid / moisture signs", en);
        Assert.Contains("Issue", en);
        Assert.True(ReportIntegrity.Verificar(en).Ok);

        var es = ReportBuilder.ToClientHtml(r, disclosure, comparison: null, lang: "es");
        Assert.Contains("<html lang=\"es\">", es);
        // HtmlEncode codifica acentos como entidades (&#233;) — os asserts de
        // conteúdo comparam o texto descodificado, o selo verifica o HTML cru.
        var esTxt = Dec(es);
        Assert.Contains("Informe del equipo", esTxt);
        Assert.Contains("Qué revisamos", esTxt);
        Assert.Contains("Batería — salud", esTxt);
        Assert.True(ReportIntegrity.Verificar(es).Ok);

        var fr = ReportBuilder.ToClientHtml(r, disclosure, comparison: null, lang: "fr");
        Assert.Contains("<html lang=\"fr\">", fr);
        var frTxt = Dec(fr);
        Assert.Contains("Rapport de l'appareil", frTxt);
        Assert.Contains("Ce que nous avons vérifié", frTxt);
        Assert.Contains("Batterie — état de santé", frTxt);
        Assert.Contains("Problème", frTxt);
        Assert.True(ReportIntegrity.Verificar(fr).Ok);
    }

    [Fact]
    public void ToClientHtml_ComComparacaoAntesAgora_IncluiTabelaEVeredicto()
    {
        var before = Sample();
        before.CollectedAt = new DateTimeOffset(2026, 4, 1, 9, 30, 0, TimeSpan.Zero);
        before.Set("battery.capacity", "fail", "68%");

        var now = Sample();
        now.CollectedAt = new DateTimeOffset(2026, 4, 2, 16, 15, 0, TimeSpan.Zero);
        now.Set("battery.capacity", "pass", "100%");

        var plan = DeliveryPlanner.Build(now, before);
        var disclosure = new ReportBuilder.ClientDisclosure();

        var htmlPt = ReportBuilder.ToClientHtml(now, disclosure, plan, lang: "pt");
        Assert.Contains("Antes e agora", htmlPt);
        Assert.Contains("68%", htmlPt);
        Assert.Contains("100%", htmlPt);
        Assert.Contains("Resultado verificado", htmlPt);
        Assert.True(ReportIntegrity.Verificar(htmlPt).Ok);

        var htmlEn = ReportBuilder.ToClientHtml(now, disclosure, plan, lang: "en");
        Assert.Contains("Before and now", htmlEn);
        Assert.Contains("Verified", htmlEn);
        Assert.True(ReportIntegrity.Verificar(htmlEn).Ok);

        var preview = ReportBuilder.BuildClientPreview(now, disclosure, plan, lang: "en");
        Assert.Equal("Before and now", preview.ComparisonTitle);
        Assert.NotEmpty(preview.ComparisonRows);
        Assert.Contains(preview.ComparisonRows, row =>
            row.Before == "68%" && row.Now == "100%" && row.VerdictLabel == "Verified");
    }
}

public class ReportBuilderMaintenanceTests
{
    private static DeviceReport Sample() => new()
    {
        Platform = "android",
        Device = new DeviceIdentity { Brand = "Samsung", Model = "SM-G991B", Os = "Android", OsVersion = "14", Serial = "R5X" },
    };

    // HtmlEncode codifica acentos como entidades numéricas — os asserts de
    // conteúdo comparam o texto descodificado; o selo verifica o HTML cru.
    private static string Dec(string html) => System.Net.WebUtility.HtmlDecode(html);

    private static OficinaDiag.Maintenance.MaintenanceReport Cleanup() =>
        OficinaDiag.Maintenance.MaintenanceReport.Build(
            new OficinaDiag.Maintenance.MaintenanceSnapshot
            {
                StorageFreeBytes = 100L * 1024 * 1024,
                MemAvailableBytes = 2L * 1024 * 1024 * 1024,
                BatteryLevelPct = 80,
            },
            new OficinaDiag.Maintenance.MaintenanceSnapshot
            {
                StorageFreeBytes = 612L * 1024 * 1024,
                MemAvailableBytes = 2L * 1024 * 1024 * 1024,
                BatteryLevelPct = 78,
            },
            [
                new OficinaDiag.Maintenance.MaintenanceActionResult
                {
                    Key = "trim-caches", LabelPt = "Caches do sistema", Status = "ok",
                },
                new OficinaDiag.Maintenance.MaintenanceActionResult
                {
                    Key = "clear-cache", LabelPt = "Cache das apps", Status = "partial",
                    Detail = "3/4 apps",
                },
            ]);

    [Fact]
    public void ToHtml_SemManutencao_NaoTemSecao()
    {
        var html = ReportBuilder.ToHtml(Sample());
        Assert.DoesNotContain("LIMPEZA E OTIMIZAÇÃO", html);
    }

    [Fact]
    public void ToHtml_ComManutencao_MostraAcoesEAntesDepois()
    {
        var r = Sample();
        r.Maintenance = Cleanup();
        var html = ReportBuilder.ToHtml(r);
        Assert.Contains("LIMPEZA E OTIMIZAÇÃO", html);
        Assert.Contains("Caches do sistema", html);
        Assert.Contains("PARCIAL", html);
        Assert.Contains("100 MB", html);
        Assert.Contains("612 MB", html);
        Assert.Contains("+512 MB", html);
    }

    [Fact]
    public void ToClientHtml_ComManutencao_MostraEmLinguagemSimples()
    {
        var r = Sample();
        r.Maintenance = Cleanup();
        var html = Dec(ReportBuilder.ToClientHtml(r));
        Assert.Contains("Manutenção realizada", html);
        Assert.Contains("Feito", html);
        Assert.Contains("Parcial", html);
    }

    [Fact]
    public void ToClientHtml_SemManutencao_NaoTemSecao()
    {
        var html = ReportBuilder.ToClientHtml(Sample());
        Assert.DoesNotContain("Manutenção realizada", Dec(html));
    }

    [Fact]
    public void ToCloudJson_LevaManutencaoComoCampoAditivo()
    {
        var r = Sample();
        r.Maintenance = Cleanup();
        var json = ReportBuilder.ToCloudJson(r);
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.TryGetProperty("maintenance", out var m));
        Assert.Equal(2, m.GetProperty("Actions").GetArrayLength());
        // sem manutenção o campo não viaja — versões antigas da cloud não reparam
        var sem = ReportBuilder.ToCloudJson(Sample());
        using var doc2 = JsonDocument.Parse(sem);
        Assert.False(doc2.RootElement.TryGetProperty("maintenance", out _));
    }

    [Fact]
    public void Manutencao_NaoEntraEmResultsNemNoGrau()
    {
        var r = Sample();
        r.Maintenance = Cleanup();
        // a limpeza vive fora de Results: o Grader conta Results para a cobertura
        Assert.DoesNotContain(r.Results.Keys, k => k.Contains("maint"));
        var html = ReportBuilder.ToHtml(r);
        Assert.DoesNotContain("maint.", html);
    }
}
