using System.Globalization;
using OficinaDiag.Devices;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Parses do adb sob a cultura que mais dói: Windows pt-PT.</summary>
public sealed class AdbParsingTests
{
    /// <summary>Corre o teste com CurrentCulture=pt-PT (onde "." é milhar).</summary>
    private static T InPtPt<T>(Func<T> f)
    {
        var prev = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("pt-PT");
            return f();
        }
        finally { CultureInfo.CurrentCulture = prev; }
    }

    // ── B-05: ponto decimal não pode virar separador de milhares ─────────

    [Fact]
    public void SocTemp_PtPt_LePontoComoDecimal()
    {
        var c = InPtPt(() => AdbParsing.ParseSocTemp("cpu-0-0:38.5\nbattery:28.0\n"));
        Assert.Equal(38.5, c);
    }

    [Fact]
    public void SocTemp_Miligraus_ConverteParaCelsius()
    {
        var c = InPtPt(() => AdbParsing.ParseSocTemp("cpu-0-0:38500\nsoc:40250\n"));
        Assert.Equal(40.25, c);
    }

    [Fact]
    public void SocTemp_IgnoraZonasDummy()
    {
        // Kernels Qualcomm expõem 125000 e -273000 em zonas que não são reais.
        var c = InPtPt(() => AdbParsing.ParseSocTemp("cpu-0-0:-273000\ncpu-1-0:125000\nbattery:30\n"));
        Assert.Null(c);
    }

    // ── B-06: polaridade da corrente por OEM ────────────────────────────

    [Fact]
    public void CorrenteNegativaComStatusCharging_ECarga()
    {
        // Samsung/Exynos e MediaTek: -1.2 A (µA) a carregar.
        var (mA, charging) = AdbParsing.ParseProbeCurrent("-1200000", "Charging");
        Assert.Equal(1200, mA);
        Assert.True(charging);
    }

    [Fact]
    public void CorrentePositivaComStatusDischarging_EDescarga()
    {
        var (mA, charging) = AdbParsing.ParseProbeCurrent("850000", "Discharging");
        Assert.Equal(850, mA);
        Assert.False(charging);
    }

    [Fact]
    public void SemStatus_UsaOSinalComoUltimoRecurso()
    {
        var (_, charging) = AdbParsing.ParseProbeCurrent("-500000", "_");
        Assert.False(charging);
    }

    [Fact]
    public void StatusFull_ContaComoCarregando()
    {
        var (_, charging) = AdbParsing.ParseProbeCurrent("0", "Full");
        Assert.True(charging);
    }

    [Fact]
    public void BatteryProbe_LeCincoLinhasComPlaceholders()
    {
        var (mA, charging, volts, tempC, pct) =
            AdbParsing.ParseBatteryProbe("-1200000\n4200000\n350\nCharging\n72\n");
        Assert.Equal(1200, mA);
        Assert.True(charging);
        Assert.Equal(4.2, volts);
        Assert.Equal(35, tempC);
        Assert.Equal(72, pct);
    }

    [Fact]
    public void BatteryProbe_TemperaturaZero_NaoEVirouMedicao()
    {
        var (_, _, _, tempC, _) = AdbParsing.ParseBatteryProbe("_\n_\n0\n_\n_\n");
        Assert.Null(tempC);
    }

    // ── B-11: contas sem duplicar e capacidade em mAh ───────────────────

    [Fact]
    public void ContasRepetidasNoDump_ContamUma()
    {
        var line = "  Account {name=maria@gmail.com, type=com.google}\n";
        var dump = "Accounts: 1\n" + string.Concat(Enumerable.Repeat(line, 12))
            + "  mSyncables: type=com.google\n";
        Assert.Equal(1, AdbParsing.ParseAccountCount(dump));
    }

    [Fact]
    public void ContasDistintas_ContamTodas()
    {
        var dump =
            "  Account {name=a@gmail.com, type=com.google}\n" +
            "  Account {name=b@samsung.com, type=com.samsung.android.account}\n";
        Assert.Equal(2, AdbParsing.ParseAccountCount(dump));
    }

    [Fact]
    public void ContasComDumpIlegivel_NaoViramSemContas()
    {
        // Um formato que não bate (Android novo, OEM estranho) é «não sei» e
        // não «não tem»: um zero aqui virava «sem contas — FRP não dispara»
        // no relatório, que é o veredicto que tranca a revenda.
        Assert.Null(AdbParsing.ParseAccountCount("Accounts: 1\n  Account {formato=novo}\n"));
        Assert.Equal(0, AdbParsing.ParseAccountCount("Accounts: 0\n"));
        Assert.Null(AdbParsing.ParseAccountCount(null));
    }

    [Fact]
    public void ContasEmSamsung_NuncaViramZeroSemProva()
    {
        // Saída real de um Samsung Galaxy A10 (SM-A105FN, Android 11,
        // capturada por adb a 2026-12-19): nos Samsung o dumpsys account NÃO
        // mostra as contas vivas — só histórico e serviços registados. Sem
        // secções «Account {» e sem linha «Accounts: N», o comando nada prova
        // e o resultado tem de ser «não sei» — nunca «sem contas».
        var dumpSamsungReal =
            "User UserInfo{0:Proprietário:c13}:\n" +
            "  \n" +
            "  AccountId, Action_Type, timestamp, UID, TableName, Key\n" +
            "  Accounts History\n" +
            "  \n" +
            "  Active Sessions: 0\n" +
            "  \n" +
            "  RegisteredServicesCache: 8 services\n" +
            "    ServiceInfo: AuthenticatorDescription {type=com.google.android.gm.pop3}, ComponentInfo{com.google.android.gm/com.android.email.service.Pop3AuthenticatorService}, uid 10158\n" +
            "    ServiceInfo: AuthenticatorDescription {type=com.google}, ComponentInfo{com.google.android.gms/com.google.android.gms.auth.account.authenticator.GoogleAccountAuthenticatorService}, uid 10095\n" +
            "    ServiceInfo: AuthenticatorDescription {type=com.osp.app.signin}, ComponentInfo{com.osp.app.signin/com.samsung.android.samsungaccount.authentication.service.OspAuthenticationService}, uid 10107\n";
        Assert.Null(AdbParsing.ParseAccountCount(dumpSamsungReal));

        // Linha sumário com N > 0 mas sem secções legíveis: há contas mas não
        // se lhes vê o tipo — também é um «não sei», não um número.
        Assert.Null(AdbParsing.ParseAccountCount("Accounts: 2\n"));
    }

    [Fact]
    public void Capacidade_EmMicroAh_ViraMah()
    {
        Assert.Equal(4850, AdbParsing.NormalizeMah(4_850_000));
        Assert.Equal(5000, AdbParsing.NormalizeMah(5000));
    }

    // ── B-19: MDM só com owner real ─────────────────────────────────────

    [Fact]
    public void DeviceOwnerTypeMenos1_NaoEMdm()
    {
        Assert.False(AdbParsing.HasDeviceOwner("    Device Owner Type: -1\n"));
    }

    [Fact]
    public void DeviceOwnerComComponente_EMdm()
    {
        Assert.True(AdbParsing.HasDeviceOwner("  Device Owner: com.empresa.mdm/.AdminReceiver\n"));
        Assert.True(AdbParsing.HasDeviceOwner("    Device Owner Type: 1\n"));
    }

    // ── B-20: bateria ausente ───────────────────────────────────────────

    [Fact]
    public void PresentFalse_EBancada()
    {
        Assert.False(AdbParsing.ParsePresent("present: false\nlevel: 0\n"));
        Assert.True(AdbParsing.ParsePresent("present: true\nlevel: 80\n"));
        Assert.Null(AdbParsing.ParsePresent("level: 80\n"));
    }

    // ── PERFIL: frequência de CPU (scaling_cur_freq em kHz por núcleo) ──

    [Fact]
    public void CpuFreq_MediaDosNucleosEmMhz()
    {
        // scaling_cur_freq vem em kHz — 8 núcleos a valores plausíveis.
        var f = AdbParsing.ParseCpuFreqMhz(
            "1800000\n1800000\n2400000\n2400000\n2800000\n2800000\n3200000\n3200000\n");
        Assert.Equal(2550.0, f);
    }

    [Fact]
    public void CpuFreq_IgnoraValoresImpossiveis()
    {
        // Kernels/OEMs que devolvem 0, lixo ou pseudo-frequências fora da
        // faixa 100 MHz–4 GHz não podem virar uma «medição» de throttling.
        var f = AdbParsing.ParseCpuFreqMhz("0\n99999999\nabc\n1400000\n");
        Assert.Equal(1400.0, f);
    }

    [Fact]
    public void CpuFreq_SemNosOuRoot_NullNuncaZero()
    {
        // Sem nó exposto ou sem permissão a saída é vazia/erro — null é
        // «não medido»; 0 MHz ler-se-ia como «CPU parada» (defeito falso).
        Assert.Null(AdbParsing.ParseCpuFreqMhz(""));
        Assert.Null(AdbParsing.ParseCpuFreqMhz(null));
        Assert.Null(AdbParsing.ParseCpuFreqMhz("cat: /sys/.../scaling_cur_freq: Permission denied\n"));
    }
}
