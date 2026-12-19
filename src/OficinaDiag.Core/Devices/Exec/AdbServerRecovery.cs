using System.Diagnostics;
using OficinaDiag.Log;

namespace OficinaDiag.Devices.Exec;

/// <summary>
/// Recuperação do servidor adb enfiado. O sintoma real (reproduzido com um
/// Samsung A10 depois de `adb reconnect` sob polling concorrente): o aparelho
/// continua ligado e o Windows vê as interfaces USB todas OK, mas cada cliente
/// adb recebe «protocol fault / connection reset» e o `adb devices` sai vazio
/// — para o operador o telemóvel «desapareceu» com o cabo ligado. O remédio
/// clássico é matar o servidor: ele renasce no próximo comando. Como o
/// `kill-server` precisa que o servidor responda — e um servidor catatónico
/// não responde — o fallback é matar o processo do nosso próprio adb.
/// </summary>
internal static class AdbServerRecovery
{
    /// <summary>Intervalo mínimo entre tentativas — o detector faz poll a cada 2 s.</summary>
    internal const long MinIntervalMs = 30_000;

    /// <summary>
    /// Assinaturas de servidor enfiado no stderr do cliente adb. Não cobre
    /// dispositivo em falta (stderr vazio, exit 0) — só falha de protocolo
    /// ou de ligação ao daemon, que nenhum replick de cabo resolve.
    /// </summary>
    internal static bool LooksLikeServerFailure(string? stderr)
    {
        if (string.IsNullOrEmpty(stderr)) return false;
        return stderr.Contains("protocol fault", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("cannot connect to daemon", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("connection reset", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("server version", StringComparison.OrdinalIgnoreCase)
               && stderr.Contains("doesn't match", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Tenta recuperar o servidor uma vez. Ordem: kill-server educado,
    /// sonda; se continuar enfiado, mata os processos adb do NOSSO caminho
    /// de tools (o servidor é sem estado e renasce no próximo comando) e
    /// sonda outra vez. Devolve true quando a sonda final já responde.
    ///
    /// O servidor adb é um singleton na porta 5037 — pode ter sido arrancado
    /// por outro software (Android Studio, scrcpy side-by-side). Nesse caso
    /// não é nosso para matar: com um adb.exe alheio em execução a
    /// recuperação falha honestamente no log em vez de deitar abaixo as
    /// sessões de depuração de outra aplicação. A posse é fiável porque o
    /// próprio servidor é um processo adb.exe persistente — se é alheio,
    /// um adb.exe alheio está garantidamente a correr.
    /// </summary>
    internal static bool TryRecover(DeviceExec exec, string adbPath, Func<bool>? foreignAdbRunning = null)
    {
        try
        {
            foreignAdbRunning ??= () => ForeignAdbRunning(adbPath);
            if (foreignAdbRunning())
            {
                AppLog.Write("AdbServerRecovery: servidor adb pertence a outra aplicação — não se interrompe");
                return false;
            }
            exec.ExecuteAsync(AdbCommands.KillServer(), 4000).GetAwaiter().GetResult();
            if (Probe(exec)) return true;

            KillOurAdbProcesses(adbPath);
            // O cliente arranca o daemon sozinho — a sonda é o arranque.
            return Probe(exec);
        }
        catch (Exception ex)
        {
            AppLog.Exception("AdbServerRecovery", ex);
            return false;
        }
    }

    /// <summary>True se algum adb.exe a correr NÃO é o nosso — ver comentário de posse acima.</summary>
    private static bool ForeignAdbRunning(string adbPath)
    {
        string? ourFull = null;
        try { ourFull = Path.GetFullPath(adbPath); } catch { }
        foreach (var p in Process.GetProcessesByName("adb"))
        {
            try
            {
                var path = p.MainModule?.FileName;
                if (path is null || ourFull is null
                    || !string.Equals(Path.GetFullPath(path), ourFull, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch { /* processo saiu entre a enumeração e a leitura — ignora */ }
            finally { p.Dispose(); }
        }
        return false;
    }

    private static bool Probe(DeviceExec exec)
    {
        try
        {
            var probe = exec.ExecuteAsync(AdbCommands.ListDevices(), 5000).GetAwaiter().GetResult();
            // ExitOk cobre as três mentiras de uma vez: exit code != 0 com
            // stdout parcial, timeout a meio da listagem e cancelamento —
            // qualquer uma delas com stdout presente passava por «servidor
            // são» e a recuperação terminava sem ter recuperado nada.
            return probe.ExitOk
                && probe.StandardOutput is not null
                && !LooksLikeServerFailure(probe.StandardError);
        }
        catch { return false; }
    }

    /// <summary>
    /// Mata só os adb.exe do nosso tools/ — um servidor de outro software
    /// (Android Studio, scrcpy side-by-side) não é nosso para matar, e se for
    /// ele o enfiado a recuperação falha honestamente no log em vez de
    /// deitar abaixo processos alheios.
    /// </summary>
    private static void KillOurAdbProcesses(string adbPath)
    {
        string? ourFull = null;
        try { ourFull = Path.GetFullPath(adbPath); } catch { }
        foreach (var p in Process.GetProcessesByName("adb"))
        {
            try
            {
                var path = p.MainModule?.FileName;
                // Na dúvida não se mata nada: só o adb cujo caminho é o nosso.
                if (ourFull is null || path is null
                    || !string.Equals(Path.GetFullPath(path), ourFull, StringComparison.OrdinalIgnoreCase))
                    continue;
                p.Kill(entireProcessTree: true);
            }
            catch (Exception ex)
            {
                // Um adb nosso que não se consegue matar (protegido, acesso
                // negado) condena a recuperação inteira — e o log tem de o
                // dizer com nome próprio, senão o operador lê só «continua
                // sem resposta» sem saber que o abate falhou e é preciso
                // intervenção manual.
                AppLog.Exception("AdbServerRecovery: não foi possível matar o adb do tools/", ex);
            }
            finally { p.Dispose(); }
        }
    }
}
