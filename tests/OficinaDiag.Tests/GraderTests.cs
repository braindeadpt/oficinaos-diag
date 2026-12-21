using OficinaDiag.Devices;
using OficinaDiag.Grading;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Grading determinístico A–D — os tetos que o checklist e os checks impõem.</summary>
public sealed class GraderTests
{
    private static DeviceReport Report()
    {
        var r = new DeviceReport { Platform = "android" };
        r.Set("scan", "pass", "completo");
        r.Set("battery.capacity", "pass", "91%");
        r.Set("test.touch", "pass", "ok", "ecrã responde em toda a área");
        return r;
    }

    [Fact]
    public void SemDados_GrauIndeterminado()
    {
        var g = Grader.Compute(new DeviceReport());
        Assert.Equal("—", g.Grade);
        Assert.Contains(g.Reasons, x => x.Contains("sem dados"));
    }

    [Fact]
    public void ScanLimpo_GrauA()
    {
        var g = Grader.Compute(Report());
        Assert.Equal("A", g.Grade);
        Assert.Empty(g.Parts);
    }

    [Fact]
    public void ContasEmSamsungSemProva_SemCapEMotivoNaLeitura()
    {
        // Cadeia completa com a saída real do Galaxy A10 (2026-12-19): nos
        // Samsung o dumpsys account só mostra histórico e serviços — o parser
        // não prova nada, a decisão é skipped e o Grader NÃO capa em C. Antes a
        // incógnita era warn: todo o Samsung saía capado em C com «conta(s)
        // ativas» inventadas — a mentira que esta ronda veio matar.
        var dumpSamsungReal =
            "User UserInfo{0:Proprietário:c13}:\n" +
            "  \n" +
            "  AccountId, Action_Type, timestamp, UID, TableName, Key\n" +
            "  Accounts History\n" +
            "  \n" +
            "  Active Sessions: 0\n" +
            "  \n" +
            "  RegisteredServicesCache: 8 services\n" +
            "    ServiceInfo: AuthenticatorDescription {type=com.google}, ComponentInfo{com.google.android.gms/com.google.android.gms.auth.account.authenticator.GoogleAccountAuthenticatorService}, uid 10095\n";
        var leitura = AndroidDecisions.SecurityAccounts(
            AdbParsing.ParseAccountCount(dumpSamsungReal));

        Assert.Equal("skipped", leitura.Status);
        Assert.Contains("confirme em Definições › Contas", leitura.Note);

        var r = Report();
        r.Set("security.accounts", leitura.Status, leitura.Value, leitura.Note);
        var g = Grader.Compute(r);
        Assert.Equal("B", g.Grade);
        Assert.True(g.Provisional);
        Assert.DoesNotContain(g.Reasons, x => x.Contains("conta(s) ativas"));

        // E a nota fica provisória — nunca definitiva enquanto as contas
        // não forem verificadas (Definições › Contas). O teste do ecrã já
        // entra feito no relatório base, logo a única falta é a das contas.
        var state = Presentation.DeviceStatePresenter.Build(r);
        Assert.True(state.FunctionalGrade.Provisional);
    }

    [Fact]
    public void MdmWarn_EHardLock_D()
    {
        var r = Report();
        r.Set("security.mdm", "warn", "supervisionado");
        Assert.Equal("D", Grader.Compute(r).Grade);
    }

    [Fact]
    public void ActivationWarn_EHardLock_D()
    {
        var r = Report();
        r.Set("device.activation", "warn", "Unactivated");
        Assert.Equal("D", Grader.Compute(r).Grade);
    }

    [Fact]
    public void SkippedNaoDisparaHardLock()
    {
        var r = Report();
        // iOS sem MDM consultável fica "skipped" — nunca deve chumbar a retoma.
        r.Set("security.mdm", "skipped", "indeterminado");
        r.Set("device.activation", "skipped", null);
        var g = Grader.Compute(r);
        Assert.Equal("B", g.Grade);
        Assert.True(g.Provisional);
    }

    [Fact]
    public void BateriaAbaixoDe60_EFail_D()
    {
        var r = Report();
        r.Set("battery.capacity", "fail", "55%");
        var g = Grader.Compute(r);
        Assert.Equal("D", g.Grade);
        Assert.Contains("bateria", g.Parts);
    }

    [Fact]
    public void BateriaEntre60e80_EC()
    {
        var r = Report();
        r.Set("battery.capacity", "warn", "72%");
        Assert.Equal("C", Grader.Compute(r).Grade);
    }

    [Fact]
    public void BatteryHealthWarnReal_EC()
    {
        // Com valor real lido do device — documenta o comportamento pretendido
        // (o bug do parser fingia health="" → warn → C em aparelhos saudáveis).
        var r = Report();
        r.Set("battery.health", "warn", "overheat");
        var g = Grader.Compute(r);
        Assert.Equal("C", g.Grade);
        Assert.Contains(g.Reasons, x => x.Contains("Sobreaquecida") && !x.Contains("overheat"));
    }

    [Fact]
    public void ToqueFalhou_EDeSugereEcra()
    {
        var r = Report();
        r.Set("test.touch", "fail", "34/60 zonas");
        var g = Grader.Compute(r);
        Assert.Equal("D", g.Grade);
        Assert.Contains("ecrã", g.Parts);
    }

    [Fact]
    public void ChecklistPeso2_ED()
    {
        var r = Report();
        r.Set("checklist.liquid", "fail", null);
        Assert.Equal("D", Grader.Compute(r).Grade);
    }

    [Fact]
    public void ChecklistPeso1_EC()
    {
        var r = Report();
        r.Set("checklist.buttons", "warn", null);
        Assert.Equal("C", Grader.Compute(r).Grade);
    }

    [Fact]
    public void ChecklistPeso0_EB()
    {
        var r = Report();
        r.Set("checklist.sim_tray", "fail", null);
        var g = Grader.Compute(r);
        Assert.Equal("B", g.Grade);
        Assert.NotEmpty(g.Reasons);
    }

    [Fact]
    public void ChecklistSkipped_NaoContaComoFeito()
    {
        var r = Report();
        r.Set("checklist.mic", "skipped", null);
        var g = Grader.Compute(r);
        Assert.Equal("B", g.Grade);
        Assert.True(g.Provisional);
        Assert.Contains(g.Reasons, x => x.Contains("checklist físico por preencher"));
        Assert.Contains(g.Reasons, x => x.Contains("testes por concluir"));
    }

    [Fact]
    public void Apply_GravaGradeESugestaoNoReport()
    {
        var r = Report();
        r.Set("test.touch", "fail", "10/60");
        var g = Grader.Apply(r);
        Assert.Equal("D", g.Grade);
        Assert.True(r.Results.TryGetValue("grade.overall", out var gr));
        Assert.Equal("fail", gr!.Status);
        Assert.True(r.Results.ContainsKey("suggest.parts"));
    }

    [Fact]
    public void BootloaderAusente_SkippedNaoCap()
    {
        // Regressão do fix 2026-10: prop ro.boot.verifiedbootstate ausente era
        // emitida como "warn" → cap C "software modificado" sem prova.
        var r = Report();
        r.Set("security.bootloader", "skipped", "prop ausente");
        var g = Grader.Compute(r);
        Assert.Equal("B", g.Grade);
        Assert.True(g.Provisional);
    }

    [Fact]
    public void ScanFalhado_NaoEGrauA()
    {
        // Um device que não respondeu ao adb sai só com scan:fail — é meta,
        // não dado do aparelho. Sem dados reais o grau é indeterminado.
        var r = new DeviceReport { Platform = "android" };
        r.Set("scan", "fail", "sem resposta");
        var g = Grader.Compute(r);
        Assert.Equal("—", g.Grade);
    }

    [Fact]
    public void ScanParcialFalhado_NotificaIncompleto()
    {
        var r = Report();
        r.Set("scan", "fail", "timeout");
        r.Set("battery.capacity", "pass", "95%");
        var g = Grader.Compute(r);
        // Recolha incompleta nunca sai A — teto B mesmo com tudo lido OK.
        Assert.Equal("B", g.Grade);
        Assert.Contains(g.Reasons, x => x.Contains("incompleta"));
    }

    [Fact]
    public void ScanParcialPorOrcamento_TambemNaoEGrauA()
    {
        // scan:warn é o formato novo de uma recolha cortada pelo orçamento —
        // diferente de um fail sem resposta, mas igualmente incapaz de sair A.
        var r = Report();
        r.Set("scan", "warn", "incompleto");
        r.Set("battery.capacity", "pass", "95%");
        var g = Grader.Compute(r);
        Assert.Equal("B", g.Grade);
        Assert.Contains(g.Reasons, x => x.Contains("incompleta"));
    }

    [Fact]
    public void SoSkippedSemDados_GrauIndeterminado()
    {
        // Bancada sem amostras ou checks não consultáveis: skipped é
        // tentativa sem medição — não conta para a coverage. Um relatório
        // só de skipped não tem base para grau, como um relatório vazio.
        var r = new DeviceReport { Platform = "android" };
        r.Set("power.charge", "skipped", "—");
        r.Set("usb.stability", "skipped", "sem observação");
        r.Set("power.session", "skipped", "0 amostras");
        var g = Grader.Compute(r);
        Assert.Equal("—", g.Grade);
        Assert.Contains(g.Reasons, x => x.Contains("sem dados"));
    }

    [Fact]
    public void ScanFalhadoSemCriticos_GrauIndeterminado()
    {
        // Scan morreu a meio: leu só o modelo — sem bateria/IMEI/bootloader
        // não há base para decidir retoma.
        var r = new DeviceReport { Platform = "android" };
        r.Set("scan", "fail", "timeout");
        r.Set("identity.model", "info", "SM-A525F");
        var g = Grader.Compute(r);
        Assert.Equal("—", g.Grade);
        Assert.Contains(g.Reasons, x => x.Contains("checks críticos"));
    }

    [Fact]
    public void ScanFalhadoComDanosLidos_MantemPiorTeto()
    {
        // scan:fail dá teto B, mas um defeito já lido (líquido) mantém D —
        // "incompleto" nunca esconde um problema confirmado.
        var r = new DeviceReport { Platform = "android" };
        r.Set("scan", "fail", "timeout");
        r.Set("battery.capacity", "pass", "95%");
        r.Set("checklist.liquid", "fail", null);
        var g = Grader.Compute(r);
        Assert.Equal("D", g.Grade);
    }

    [Fact]
    public void RelatorioLegadoIosComHealthFail_EDeSugereBateria()
    {
        // Relatórios anteriores ao T-02 gravavam a percentagem em battery.health.
        var r = Report();
        r.Set("battery.health", "fail", "55%");
        var g = Grader.Compute(r);
        Assert.Equal("D", g.Grade);
        Assert.Contains("bateria", g.Parts);
    }

    [Fact]
    public void ScanFalhadoComCapacidadeLida_GrauParcialNaoIndeterminado()
    {
        // iPad Wi-Fi não tem IMEI nem bootloader: a capacidade lida é a única
        // base de decisão e não pode cair em "—".
        var r = new DeviceReport { Platform = "ios" };
        r.Set("scan", "fail", "timeout");
        r.Set("battery.capacity", "pass", "92%");
        var g = Grader.Compute(r);
        Assert.Equal("B", g.Grade);
    }
}
