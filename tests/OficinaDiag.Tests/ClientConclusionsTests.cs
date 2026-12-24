using OficinaDiag.Devices;
using OficinaDiag.Grading;
using OficinaDiag.Health;
using OficinaDiag.Presentation;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// Conclusões erradas mostradas ao cliente — um teste por correcção.
/// Princípio comum: o que não se conseguiu ler nunca conta como bom nem
/// como medido. Valores fictícios realistas, sem identificadores reais.
/// </summary>
public sealed class ClientConclusionsTests
{
    private static DeviceReport RelatorioBase()
    {
        var r = new DeviceReport
        {
            Platform = "ios",
            Device =
            {
                Brand = "Apple", Model = "iPhone 12", MarketingName = "iPhone 12",
                Os = "iOS", OsVersion = "17.2", Serial = "F2LXAMPLE0000",
            },
        };
        r.Set("storage", "info", "74 GB livres de 128 GB", "espaço livre");
        r.Set("device.wifi", "pass", "sim", "Wi-Fi responde");
        return r;
    }

    // ── ponto 1: o painel de bateria do cliente só usa capacidade medida ──

    [Fact]
    public void PainelBateriaDoClienteNaoUsaCargaDoMomentoNemNota()
    {
        // iOS sem leitura IORegistry: não há battery.capacity — só a carga
        // do momento (80%) e a nota da Apple nos ciclos (também com «80%»).
        // Nenhum dos dois é saúde medida: o painel não pode aparecer.
        var r = RelatorioBase();
        r.Set("battery.level", "info", "80%", "a carregar");
        r.Set("battery.cycles", "info", "620",
            "a Apple garante ≥80% de capacidade até ~500–1000 ciclos conforme o modelo");

        var customer = DeviceStatePresenter.BuildCustomer(DeviceStatePresenter.Build(r), "Loja Teste");
        Assert.Null(customer.BatteryPercent);
        Assert.Null(customer.BatterySummary);

        // Com a capacidade medida, o painel mostra essa — e só essa.
        r.Set("battery.capacity", "warn", "72%", "capacidade reduzida");
        var customer2 = DeviceStatePresenter.BuildCustomer(DeviceStatePresenter.Build(r), "Loja Teste");
        Assert.Equal(72, customer2.BatteryPercent);

        // O valor é só a percentagem — um texto composto não é parseado:
        // o painel esconde-se em vez de arriscar o número errado.
        r.Set("battery.capacity", "warn", "80% de carga, capacidade 72%", "capacidade reduzida");
        var customer3 = DeviceStatePresenter.BuildCustomer(DeviceStatePresenter.Build(r), "Loja Teste");
        Assert.Null(customer3.BatteryPercent);
    }

    // ── ponto 2: a faixa do health score não pode ser melhor que a nota ──

    [Fact]
    public void FaixaDeSaudeNaoEMelhorDoQueANotaPermite()
    {
        // Tudo medido e bom, menos o bloqueio de ativação (warn → nota D).
        // O peso de segurança diluído dava «Saudável» com nota D.
        var r = RelatorioBase();
        r.Set("battery.capacity", "pass", "92%", "capacidade estimada");
        r.Set("test.touch", "pass", "sim", "toque respondeu em todo o ecrã");
        r.Set("device.activation", "warn", "por verificar",
            "não foi possível confirmar o bloqueio de ativação");

        var res = HealthScore.Compute(r);
        Assert.Equal("D", Grader.Compute(r).Grade);
        Assert.NotEqual(HealthBand.Healthy, res.Band);
        Assert.True(res.Score < 50,
            $"nota D não pode sair com score de saudável: {res.Score}");

        // Nota C (altifalante falhou, resto bom): a faixa não pode passar de Razoável.
        var r2 = RelatorioBase();
        r2.Set("battery.capacity", "pass", "92%", "capacidade estimada");
        r2.Set("test.touch", "pass", "sim", "toque respondeu em todo o ecrã");
        r2.Set("device.activation", "pass", "limpo", "sem bloqueio de ativação");
        r2.Set("security.mdm", "pass", "não", "sem gestão remota");
        r2.Set("sensor.speaker", "fail", "não", "altifalante sem som no teste do tom");

        var res2 = HealthScore.Compute(r2);
        Assert.Equal("C", Grader.Compute(r2).Grade);
        Assert.True(res2.Band is HealthBand.Fair or HealthBand.Concerning,
            $"nota C não pode sair Saudável: {res2.Band} ({res2.Score})");
    }

    // ── ponto 3: o título do resumo segue a nota ──

    [Fact]
    public void TituloDoResumoSegueANotaQuandoED()
    {
        // Bloqueio de ativação gravado como warn: um único ponto de atenção
        // dava «Funciona, mas há 1 ponto a ver» — com nota D isso esconde
        // a gravidade. O título tem de seguir a nota.
        var r = RelatorioBase();
        r.Set("device.activation", "warn", "por verificar",
            "não foi possível confirmar o bloqueio de ativação");

        var state = DeviceStatePresenter.Build(r);
        Assert.Equal("D", Grader.Compute(r).Grade);
        Assert.Equal(L10n.T("state.headline.critical"), state.Headline);
    }

    // ── ponto 4: antes/depois — mesma gravidade neutra, não-medição nunca melhoria ──

    [Fact]
    public void ComparacaoAntesDepoisNaoInventaMelhorias()
    {
        static CheckResult C(string status, string value) =>
            new() { Status = status, Value = value };

        // 95% → 85% com a mesma gravidade (pass): neutro, não verde.
        Assert.Equal(HealthRowTrend.Neutral, StatusTrend.Compare(C("pass", "95%"), C("pass", "85%")));
        // Falha que passa a «não testado»: não é melhoria — deixou de se saber.
        Assert.Equal(HealthRowTrend.Neutral, StatusTrend.Compare(C("fail", "não"), C("skipped", "não testado")));
        // skipped/unavailable/info nunca são melhoria nem queda — não medem.
        Assert.Equal(HealthRowTrend.Neutral, StatusTrend.Compare(C("skipped", "não testado"), C("pass", "sim")));
        Assert.Equal(HealthRowTrend.Neutral, StatusTrend.Compare(C("pass", "sim"), C("unavailable", "sem leitura")));
        Assert.Equal(HealthRowTrend.Neutral, StatusTrend.Compare(C("info", "74 GB livres"), C("pass", "sim")));
        // Controlo: melhoria e regressão reais continuam a ser detetadas.
        Assert.Equal(HealthRowTrend.Improved, StatusTrend.Compare(C("fail", "não"), C("pass", "sim")));
        Assert.Equal(HealthRowTrend.Improved, StatusTrend.Compare(C("warn", "70%"), C("pass", "91%")));
        Assert.Equal(HealthRowTrend.Declined, StatusTrend.Compare(C("pass", "sim"), C("fail", "não")));
    }

    // ── ponto 5: o texto do cliente sai da chave que falhou ──

    [Fact]
    public void TextoDoClienteSaiDaChaveQueFalhou()
    {
        // Biometria falhada não é «câmaras ou som».
        var rbio = RelatorioBase();
        rbio.Set("checklist.biometrics", "fail", "com defeito", "Face ID não responde");
        var itemBio = Assert.Single(DeviceStatePresenter.Build(rbio).Items,
            i => i.Key == "checklist.biometrics");
        Assert.Equal(L10n.T("client.issue.biometrics.title"), itemBio.CustomerTitle);

        // Falhas de sistema não são «aquece».
        var rsys = RelatorioBase();
        rsys.Set("logs.crashes", "warn", "5 falhas", "falhas de sistema repetidas no histórico");
        var itemSys = Assert.Single(DeviceStatePresenter.Build(rsys).Items,
            i => i.Key == "logs.crashes");
        Assert.Equal(L10n.T("client.issue.system.title"), itemSys.CustomerTitle);

        // Teste gráfico falhado não é «aquece» — e o título do resumo usa a mesma área.
        var rgpu = RelatorioBase();
        rgpu.Set("test.gpu", "fail", "não", "renderização falhou no teste");
        var stateGpu = DeviceStatePresenter.Build(rgpu);
        var itemGpu = Assert.Single(stateGpu.Items, i => i.Key == "test.gpu");
        Assert.Equal(L10n.T("client.issue.graphics.title"), itemGpu.CustomerTitle);
        Assert.Equal(
            L10n.F("state.summary.failOne", L10n.T("state.summary.area.graphics")),
            stateGpu.Headline);

        // Segurança coberta pela regra de prefixo: security.mdm não cai no genérico.
        var rsec = RelatorioBase();
        rsec.Set("security.mdm", "fail", "ativo", "perfil de gestão detetado");
        var stateSec = DeviceStatePresenter.Build(rsec);
        Assert.Equal(
            L10n.F("state.summary.failOne", L10n.T("state.summary.area.security")),
            stateSec.Headline);

        // Áreas finas nas chaves de calor e de consumo — o grupo visual é
        // grosso demais para dizer a causa certa ao cliente.
        AssertClienteTitle("battery.temp", "client.issue.thermal.title", "41.8 °C");
        AssertClienteTitle("battery.temperature", "client.issue.thermal.title", "40.5°C");
        AssertClienteTitle("power.temp", "client.issue.thermal.title", "43.1 °C");
        AssertClienteTitle("power.thermal", "client.issue.thermal.title", "célula +5.2 °C, SoC +1.1 °C");
        AssertClienteTitle("perf.battery", "client.issue.battery.title", "−4.5% em 2.0 min de stress");
        AssertClienteTitle("perf.current", "client.issue.battery.title", "≈912 mA médios");

        static void AssertClienteTitle(string key, string tituloEsperado, string valor)
        {
            var rel = RelatorioBase();
            rel.Set(key, "warn", valor, "leitura fictícia de bancada");
            var item = Assert.Single(DeviceStatePresenter.Build(rel).Items, i => i.Key == key);
            Assert.Equal(L10n.T(tituloEsperado), item.CustomerTitle);
        }
    }

    // ── ponto 6: nota «—» grava skipped, não pass ──

    [Fact]
    public void NotaSemGrauGravaSkippedENaoPass()
    {
        // Sem dados de scan não há nota («—»). Gravar isso como pass faz o
        // relatório da seguradora ler «Conforme» sem ter lido nada.
        var r = new DeviceReport
        {
            Platform = "android",
            Device = { Brand = "Xiaomi", Model = "Redmi Note 12", Os = "Android", OsVersion = "13" },
        };
        var g = Grader.Apply(r);
        Assert.Equal("—", g.Grade);
        Assert.Equal("skipped", r.Results["grade.overall"].Status);
    }
}
