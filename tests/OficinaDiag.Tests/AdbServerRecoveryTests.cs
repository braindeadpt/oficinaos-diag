using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// Recuperação do servidor adb enfiado — a assinatura é lida do stderr como
/// o cliente real a escreve, e a orquestração prova-se com o runner falso:
/// kill-server educado primeiro, processo morto depois, sonda a decidir.
/// </summary>
public sealed class AdbServerRecoveryTests
{
    [Theory]
    [InlineData("adb.exe: failed to check server version: protocol fault (couldn't read status): connection reset")]
    [InlineData("error: protocol fault (couldn't read status): connection reset")]
    [InlineData("error: cannot connect to daemon at tcp:5037")]
    [InlineData("adb server version (41) doesn't match this client (39); killing...")]
    public void Assinatura_ServidorEnfiado_EDetetada(string stderr) =>
        Assert.True(AdbServerRecovery.LooksLikeServerFailure(stderr));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("error: device offline")]          // falha de aparelho, não de servidor
    [InlineData("error: device 'X' not found")]
    [InlineData("List of devices attached")]        // stdout normal por engano no stderr
    public void Assinatura_FalhaDeAparelhoOuSilencio_NaoEServidor(string? stderr) =>
        Assert.False(AdbServerRecovery.LooksLikeServerFailure(stderr));


    private static (DeviceExec exec, string adb, string dir) ExecCom(Func<IReadOnlyList<string>, ToolProcessResult> responder)
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-recovery-").FullName;
        var adb = Path.Combine(dir, "adb.exe");
        File.WriteAllText(adb, "fake");
        var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) => responder(arguments));
        return (exec, adb, dir);
    }

    private static ToolProcessResult Ok(string stdout = "List of devices attached\nSERIAL1\tdevice\n") =>
        new(stdout, "", 0, false, false, true);

    private static ToolProcessResult Wedged() =>
        new("", "error: protocol fault (couldn't read status): connection reset", 1, false, false, true);

    [Fact]
    public void Recuperacao_KillServerChega_SondaSadiaNoFim()
    {
        var comandos = new List<string>();
        var (exec, adb, _) = ExecCom(arguments =>
        {
            comandos.Add(string.Join(' ', arguments));
            if (arguments.Contains("kill-server")) return new ToolProcessResult("", "", 0, false, false, true);
            return Ok(); // a primeira sonda já responde — kill-server chegou
        });

        Assert.True(AdbServerRecovery.TryRecover(exec, adb, () => false));
        Assert.Equal(["kill-server", "devices"], comandos);
    }

    [Fact]
    public void Recuperacao_ServidorCatatonico_EscalaParaProcessoESondaOutraVez()
    {
        var comandos = new List<string>();
        var sondas = 0;
        var (exec, adb, _) = ExecCom(arguments =>
        {
            comandos.Add(string.Join(' ', arguments));
            if (arguments.Contains("kill-server")) return Wedged(); // nem o kill passa
            sondas++;
            // Primeira sonda ainda enfiada; depois do abate de processos a
            // segunda já arranca daemon novo. (O abate é no-op em teste —
            // não há adb.exe a correr com este caminho no harness.)
            return sondas == 1 ? Wedged() : Ok();
        });

        Assert.True(AdbServerRecovery.TryRecover(exec, adb, () => false));
        Assert.Equal(["kill-server", "devices", "devices"], comandos);
    }

    [Fact]
    public void Recuperacao_TudoEnfiado_DevolveFalseSemRebentar()
    {
        var (exec, adb, _) = ExecCom(_ => Wedged());
        Assert.False(AdbServerRecovery.TryRecover(exec, adb, () => false));
    }

    [Fact]
    public void Recuperacao_RunnerARebentar_DevolveFalseSemPropagacao()
    {
        var (exec, adb, _) = ExecCom(_ =>
            throw new InvalidOperationException("simulação de falha de processo"));
        Assert.False(AdbServerRecovery.TryRecover(exec, adb, () => false));
    }

    [Fact]
    public void Recuperacao_SondaComExitCodeErroENovidadeNoStderr_NaoContaComoSucesso()
    {
        // stdout presente, stderr com um erro FORA das assinaturas e exit != 0:
        // um servidor ainda enfiado com sintoma novo. Se a sonda o aceitasse,
        // a recuperação terminava logo após o kill-server sem ter recuperado
        // nada — «desconhecido» tratado como «são».
        var (exec, adb, _) = ExecCom(arguments =>
        {
            if (arguments.Contains("kill-server")) return new ToolProcessResult("", "", 0, false, false, true);
            return new ToolProcessResult("List of devices attached\n", "error: sintoma desconhecido", 1, false, false, true);
        });

        Assert.False(AdbServerRecovery.TryRecover(exec, adb));
    }

    [Fact]
    public void Recuperacao_SondaEmTimeoutComStdoutParcial_NaoContaComoSucesso()
    {
        var (exec, adb, _) = ExecCom(arguments =>
        {
            if (arguments.Contains("kill-server")) return new ToolProcessResult("", "", 0, false, false, true);
            return new ToolProcessResult("List of devices attached\n", "", null, true, false, true);
        });

        Assert.False(AdbServerRecovery.TryRecover(exec, adb));
    }

    [Fact]
    public void Recuperacao_BemSucedida_AparelhoApareceNaMesmaRonda()
    {
        // Sem a releitura, a ronda que recupera o servidor devolvia a lista
        // vazia da leitura falhada — o aparelho ligado era anunciado como
        // desligado por uma ronda inteira (2 s de «desligado do USB» falso).
        var dir = Directory.CreateTempSubdirectory("oficinadiag-recovery-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var leituras = 0;
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
            {
                if (arguments.Contains("kill-server")) return new ToolProcessResult("", "", 0, false, false, true);
                if (arguments.Contains("fastboot")) return new ToolProcessResult("", "", 1, false, false, true);
                leituras++;
                // 1.ª leitura da ronda: enfiado. 2.ª (sonda do kill-server):
                // já responde mas ainda sem aparelho. 3.ª (releitura da
                // ronda): o aparelho já lá está.
                if (leituras == 1)
                    return new ToolProcessResult("",
                        "error: protocol fault (couldn't read status): connection reset", 1, false, false, true);
                if (leituras == 2)
                    return new ToolProcessResult("List of devices attached\n", "", 0, false, false, true);
                return new ToolProcessResult("List of devices attached\nR58MTEST\tdevice\n", "", 0, false, false, true);
            });
            // Sem adb alheio a correr: sem a injeção o teste dependia de
            // nenhum adb.exe real existir na máquina — com um vivo (um scan
            // real da loja, outro teste) a recuperação recusava-se a tocar
            // no servidor e o aparelho nunca aparecia.
            var det = new DeviceDetector(adb, exec, foreignAdbRunning: () => false);
            var anexados = new List<string>();
            det.Attached += d => anexados.Add(d.Id);

            det.Poll();

            Assert.Contains("R58MTEST", anexados);
        }
        finally { dir.Delete(true); }
    }

    private static readonly ToolProcessResult Ligado =
        new("List of devices attached\nR58MTEST\tdevice\n", "", 0, false, false, true);
    private static readonly ToolProcessResult ListaVazia =
        new("List of devices attached\n", "", 0, false, false, true);

    /// <summary>Uma ronda por resposta do adb; devolve os ids anunciados como desligados em cada uma.</summary>
    private static List<string[]> Rondas(params ToolProcessResult[] respostas)
    {
        var atual = respostas[0];
        var porRonda = new List<string[]>();
        ComDetetor(_ => atual, adbAlheio: true, (det, _, desligados) =>
        {
            foreach (var resposta in respostas)
            {
                atual = resposta;
                desligados.Clear();
                det.Poll();
                porRonda.Add(desligados.ToArray());
            }
        });
        return porRonda;
    }

    public static TheoryData<string> Falhas => new() { "tempo", "nao-arrancou", "saida-com-erro" };

    private static ToolProcessResult Falha(string tipo) => tipo switch
    {
        "tempo" => new(null, "", null, true, false, true),
        "nao-arrancou" => new(null, "", null, false, false, false),
        _ => new("", "error: sintoma desconhecido", 1, false, false, true),
    };

    [Theory]
    [MemberData(nameof(Falhas))]
    public void RondaFalhada_NaoAnunciaOTelemovelComoDesligado(string tipo)
    {
        // No A10 real, uma ronda falhada ao fim de dois minutos cancelava a leitura inteira.
        Assert.All(Rondas(Ligado, Falha(tipo), Ligado), Assert.Empty);
    }

    [Fact]
    public void ListaVaziaLidaBem_AnunciaLogoODesligar()
    {
        Assert.Equal(["R58MTEST"], Rondas(Ligado, ListaVazia)[1]);
    }

    [Fact]
    public void AdbQueNaoVolta_AcabaPorAnunciarODesligar()
    {
        var falha = Falha("tempo");
        var rondas = Rondas(Ligado, falha, falha, falha, falha);

        Assert.All(rondas.Take(1 + DeviceDetector.MaxAdbFailedRounds), Assert.Empty);
        Assert.Equal(["R58MTEST"], rondas[^1]);
    }

    [Fact]
    public void AtrasoSolto_NaoReiniciaOServidor_ESegundoSeguidoReinicia()
    {
        // Sem outro adb a correr o programa pode reiniciar o servidor, e isso
        // corta a leitura em curso: um atraso só não chega para o fazer.
        var atual = Ligado;
        var reinicios = 0;
        ComDetetor(args =>
        {
            if (!args.Contains("kill-server")) return atual;
            reinicios++;
            atual = ListaVazia;   // o servidor renasce antes de ver o telemóvel
            return new ToolProcessResult("", "", 0, false, false, true);
        }, adbAlheio: false, (det, _, desligados) =>
        {
            det.Poll();
            atual = Falha("tempo");
            det.Poll();
            Assert.Equal(0, reinicios);
            det.Poll();
            Assert.Equal(1, reinicios);
            Assert.Empty(desligados);
            atual = Ligado;
            det.Poll();
            Assert.Empty(desligados);
        });
    }

    [Fact]
    public void AdbQueDesapareceDepoisDeFalhar_NaoDeixaTelemovelFantasma()
    {
        var atual = Ligado;
        ComDetetor(_ => atual, adbAlheio: true, (det, adb, desligados) =>
        {
            det.Poll();
            atual = Falha("nao-arrancou");
            det.Poll();
            File.Delete(adb);
            for (var i = 0; i < DeviceDetector.MaxAdbFailedRounds; i++) det.Poll();
            Assert.Equal(["R58MTEST"], desligados);
        });
    }

    [Theory]
    [InlineData("OUTRO123", false)]
    [InlineData("R58MTEST", true)]
    public void FastbootNumaRondaFalhada_SoLibertaOMesmoTelemovel(string emFastboot, bool liberta)
    {
        var falhou = false;
        ComDetetor((exe, _) => exe.Contains("fastboot")
            ? new ToolProcessResult($"{emFastboot}\tfastboot\n", "", 0, false, false, true)
            : falhou ? Falha("tempo") : Ligado, adbAlheio: true, (det, adb, desligados) =>
        {
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(adb)!, "fastboot.exe"), "fake");
            det.Poll();
            falhou = true;
            det.Poll();
            Assert.Equal(liberta, desligados.Contains("R58MTEST"));
        });
    }

    private static void ComDetetor(Func<IReadOnlyList<string>, ToolProcessResult> adbResponde, bool adbAlheio,
        Action<DeviceDetector, string, List<string>> corpo) =>
        ComDetetor((_, args) => adbResponde(args), adbAlheio, corpo);

    private static void ComDetetor(Func<string, IReadOnlyList<string>, ToolProcessResult> responde, bool adbAlheio,
        Action<DeviceDetector, string, List<string>> corpo)
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-rondas-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var exec = new DeviceExec(adb, null, (exe, args, _, _, _) => responde(Path.GetFileName(exe), args));
            using var det = new DeviceDetector(adb, exec, foreignAdbRunning: () => adbAlheio);
            var desligados = new List<string>();
            det.Detached += d => desligados.Add(d.Id);
            corpo(det, adb, desligados);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void RondaBoaNoMeio_RecomecaAContagemDasFalhas()
    {
        var f = Falha("tempo");
        Assert.All(Rondas(Ligado, f, f, f, Ligado, f, f, f, Ligado), Assert.Empty);
    }
}
