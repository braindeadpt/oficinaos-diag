using System.Text.Json;
using OficinaDiag.Security;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// Política de privacidade do DG-1: todos os identificadores saem com os
/// primeiros 2 e os últimos 4 caracteres; texto técnico comum não pode ser
/// destruído pela máscara, porque a IA ainda precisa dele para diagnosticar.
/// </summary>
public sealed class RedactorTests
{
    [Fact]
    public void MaskValue_MantemDoisPrimeirosEQuatroUltimos()
    {
        Assert.Equal("49•••••••••7518", Redactor.MaskValue("490154203237518"));
        Assert.Equal("•••", Redactor.MaskValue("R5X"));
    }

    [Fact]
    public void RedactText_MascaraCadaTipoDeIdentificador()
    {
        const string imei = "490154203237518";
        const string iccid = "8935300000000000001";
        const string appleSerial = "F2LX3ABCDE12";
        const string androidSerial = "ANDR0ID12345";
        const string udid = "00000000-0000000A0000001E";
        const string mac = "AA:BB:CC:DD:EE:FF";
        const string phone = "+351 900 000 001";
        const string email = "maria@example.com";
        const string deviceName = "iPhone de Maria";

        var input = $"IMEI {imei}; ICCID {iccid}; apple {appleSerial}; android {androidSerial}; " +
                    $"udid {udid}; mac {mac}; tel {phone}; email {email}; nome {deviceName}";
        var redacted = Redactor.RedactText(input, [deviceName])!;

        foreach (var raw in new[] { imei, iccid, appleSerial, androidSerial, udid, mac, phone, email, deviceName })
            Assert.DoesNotContain(raw, redacted);
        Assert.Contains("49•••••••••7518", redacted);
        Assert.Contains("89", redacted);
        Assert.Contains("0001", redacted);
        Assert.Contains("F2", redacted);
        Assert.Contains("DE12", redacted);
        Assert.Contains("AA••••••EEFF", redacted);
        Assert.Contains("ma", redacted);
        Assert.Contains(".com", redacted);
        Assert.DoesNotContain("F2LX3ABC", Redactor.RedactText("serial F2LX3ABC"));
    }

    [Fact]
    public void RedactText_NaoMascaraImeiComLuhnInvalidoNemTextoTecnico()
    {
        const string input = "Android 14; build 490154203237519; memória 3123456 kB; data 2026-12-16; carimbo 2026-12-16 20:12:33; modelo SM-G991B";
        Assert.Equal(input, Redactor.RedactText(input));
    }

    [Fact]
    public void RedactText_MascaraTelefonesSeparadosPorEspaco()
    {
        var redacted = Redactor.RedactText(
            "contactos 912345678 923456789; alternativos 912 345 678 923 456 789")!;

        foreach (var raw in new[] { "912345678", "923456789", "912 345 678", "923 456 789", "345 678 923", "456 789" })
            Assert.DoesNotContain(raw, redacted);
        Assert.Contains("91", redacted);
        Assert.Contains("6789", redacted);
    }

    [Fact]
    public void RedactText_MascaraTelefonesAntesDeDataSemATocar()
    {
        var redacted = Redactor.RedactText("contactos 912345678 923456789 2026-12-16")!;

        Assert.DoesNotContain("912345678", redacted);
        Assert.DoesNotContain("923456789", redacted);
        Assert.Contains("2026-12-16", redacted);
    }

    [Fact]
    public void RedactText_MascaraTelefoneSimplesNumaSoPalavra()
    {
        var redacted = Redactor.RedactText("contacto 912345678; alternativo +351923456789")!;

        Assert.DoesNotContain("912345678", redacted);
        Assert.DoesNotContain("923456789", redacted);
    }

    [Fact]
    public void RedactText_DigitosUnicodeNaDataNaoDerrubamORedactor()
    {
        var redacted = Redactor.RedactText("data ٢٠٢٦ ١٢ ١٦; contacto 912345678")!;

        Assert.DoesNotContain("912345678", redacted);
    }

    [Fact]
    public void RedactText_SeparadoresSemDigitosNaoExplodirABuscaDeTelefones()
    {
        var noise = string.Join(" ", Enumerable.Repeat(".", 986));
        var redacted = Redactor.RedactText($"token 12345678901234567 {noise} 912345678")!;

        Assert.DoesNotContain("912345678", redacted);
    }

    [Fact]
    public void RedactText_MascaraSerialMistoDensoMasPreservaModelos()
    {
        var redacted = Redactor.RedactText("serial aG12345678; modelo iPhone14,2; codigo abcdef123456")!;

        Assert.DoesNotContain("aG12345678", redacted);
        Assert.DoesNotContain("abcdef123456", redacted);
        Assert.Contains("iPhone14,2", redacted);
    }

    [Fact]
    public void RedactText_NaoComeDataEspacadaAoMascararTelefones()
    {
        var redacted = Redactor.RedactText("contactos 912345678 923 456 789 2026 12 16")!;

        Assert.DoesNotContain("912345678", redacted);
        Assert.DoesNotContain("923 456 789", redacted);
        Assert.Contains("2026 12 16", redacted);
    }

    [Fact]
    public void RedactText_MascaraSerialMistoRotuladoMesmoComPoucosDigitos()
    {
        var redacted = Redactor.RedactText("serial Abcdefgh12; S/N aG12345678; modelo iPhone14,2")!;

        Assert.DoesNotContain("Abcdefgh12", redacted);
        Assert.DoesNotContain("aG12345678", redacted);
        Assert.Contains("serial ", redacted);
        Assert.Contains("S/N ", redacted);
        Assert.Contains("iPhone14,2", redacted);
    }

    [Fact]
    public void RedactText_PreservaModelosTecnicosEVersoesDeBuild()
    {
        const string input = "modelo iPhone14,2; build UP1A.231005.007; android Pixel8Pro";
        Assert.Equal(input, Redactor.RedactText(input));
    }

    [Fact]
    public void RedactText_MascaraMacCompacto()
    {
        var redacted = Redactor.RedactText("mac AABBCCDDEEFF; outro 123456789012")!;
        Assert.DoesNotContain("AABBCCDDEEFF", redacted);
        Assert.DoesNotContain("123456789012", redacted);
        Assert.Contains("AA", redacted);
        Assert.Contains("EEFF", redacted);
        Assert.Contains("12", redacted);
        Assert.Contains("9012", redacted);
    }

    [Fact]
    public void RedactText_SerialConhecidoEMascaradoMesmoSendoCurto()
    {
        var redacted = Redactor.RedactText("serial R5X no relatório", ["R5X"]);
        Assert.Equal("serial ••• no relatório", redacted);
    }

    [Fact]
    public void RedactText_ValorConhecidoExigeTokenENaoAceitaPlaceholders()
    {
        var redacted = Redactor.RedactText(
            "serial R5X; zero 0; estado unknown; codigo R5XABC",
            ["R5X", "0", "unknown"]);
        Assert.Equal("serial •••; zero 0; estado unknown; codigo R5XABC", redacted);
    }

    [Fact]
    public void RedactJson_MascaraSoValoresEMantemEstruturaENumeros()
    {
        const string json = """
            {
              "device": { "serial": "ANDR0ID12345" },
              "results": {
                "battery.cycles": { "value": "812", "detail": "tel +351 900 000 001" }
              },
              "count": 812,
              "ok": true
            }
            """;

        var redacted = Redactor.RedactJson(json, ["ANDR0ID12345"]);

        Assert.DoesNotContain("ANDR0ID12345", redacted);
        Assert.DoesNotContain("+351 900 000 001", redacted);
        using var doc = JsonDocument.Parse(redacted);
        var root = doc.RootElement;
        Assert.True(root.TryGetProperty("results", out var results));
        Assert.True(results.TryGetProperty("battery.cycles", out _));
        Assert.Equal(812, root.GetProperty("count").GetInt32());
        Assert.True(root.GetProperty("ok").GetBoolean());
    }
}
