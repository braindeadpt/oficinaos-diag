using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Decisão pura de recuperação + guarda de servidor alheio.</summary>
public sealed class AdbServerRecoveryDecisionTests
{
    [Fact]
    public void Decisao_TimeoutSemStderr_TambemESinalDeServidorDoente() =>
        Assert.True(DeviceDetector.ShouldAttemptServerRecovery(0, "", timedOut: true));

    [Fact]
    public void Decisao_TimeoutComAparelhosListados_NaoRecupera() =>
        Assert.False(DeviceDetector.ShouldAttemptServerRecovery(1, "", timedOut: true));

    [Fact]
    public void Decisao_ListaVaziaSemErroSemTimeout_ECaboDesligadoNaoServidor() =>
        Assert.False(DeviceDetector.ShouldAttemptServerRecovery(0, "", timedOut: false));

    [Fact]
    public void Decisao_ErroDeProtocoloSemAparelhos_Recupera() =>
        Assert.True(DeviceDetector.ShouldAttemptServerRecovery(
            0, "error: protocol fault (couldn't read status): connection reset", timedOut: false));

    [Fact]
    public void Recuperacao_AdbAlheioEmExecucao_NaoTocaEmNada()
    {
        var comandos = new List<string>();
        var dir = Directory.CreateTempSubdirectory("oficinadiag-recovery-").FullName;
        var adb = Path.Combine(dir, "adb.exe");
        File.WriteAllText(adb, "fake");
        var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
        {
            comandos.Add(string.Join(' ', arguments));
            return new ToolProcessResult("", "", 0, false, false, true);
        });

        Assert.False(AdbServerRecovery.TryRecover(exec, adb, () => true));
        Assert.Empty(comandos); // nem kill-server — o servidor não é nosso
    }
}
