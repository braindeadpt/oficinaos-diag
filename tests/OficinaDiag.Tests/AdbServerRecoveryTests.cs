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
}
