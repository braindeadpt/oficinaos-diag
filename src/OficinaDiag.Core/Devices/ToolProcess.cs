using System.Diagnostics;
using System.Text;

namespace OficinaDiag.Devices;

/// <summary>Resultado completo de uma ferramenta externa — stdout nulo em timeout/cancelamento/falha de arranque.</summary>
internal sealed record ToolProcessResult(
    string? Stdout,
    string Stderr,
    int? ExitCode,
    bool TimedOut,
    bool Cancelled,
    bool Started)
{
    internal bool Completed => Started && !TimedOut && !Cancelled && ExitCode is not null;
}

/// <summary>
/// Executa ferramentas externas com timeout e cancelamento, matando a árvore
/// de processos: um <c>idevicediagnostics</c> órfão segura o relay e o scan
/// seguinte falha. Separado do coletor para poder ser provado com um
/// executável falso, sem iPhone nem Windows.
/// </summary>
internal static class ToolProcess
{
    /// <summary>
    /// Stdout do processo, ou <c>null</c> se não arrancou, estourou o timeout
    /// ou foi cancelado. Em qualquer um dos três a árvore é morta.
    /// <paramref name="outputEncoding"/> descodifica o stdout — ferramentas
    /// que emitem UTF-8 (plist do ideviceinstaller) precisam dele, porque o
    /// defeito é a página de códigos do Windows, não ASCII.
    /// </summary>
    internal static string? Run(string exe, IReadOnlyList<string> arguments, int timeoutMs,
        CancellationToken ct = default, Encoding? outputEncoding = null) =>
        RunDetailed(exe, arguments, timeoutMs, ct, outputEncoding).Stdout;

    /// <summary>Versão detalhada usada pelo DeviceExec para auditoria e erros úteis.</summary>
    internal static ToolProcessResult RunDetailed(string exe, IReadOnlyList<string> arguments, int timeoutMs,
        CancellationToken ct = default, Encoding? outputEncoding = null)
    {
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = outputEncoding,
            };
            foreach (var arg in arguments)
                psi.ArgumentList.Add(arg);

            using var p = Process.Start(psi);
            if (p is null)
                return new ToolProcessResult(null, "", null, false, false, false);

            // Sem `ct` nas leituras de propósito: com ele, cancelar fazia a
            // leitura lançar e o `catch` devolvia null por uma via lateral —
            // a guarda do cancelamento ficava sem dono e o comportamento
            // dependia de quem chegasse primeiro. A leitura termina quando o
            // pipe fecha (processo morto pelo kill) e a decisão «cancelado →
            // null» fica num sítio só, depois do `WaitForExit`.
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            var clock = Stopwatch.StartNew();

            // Cancelamento mata o filho logo, em vez de deixar órfãos.
            using var kill = ct.Register(() =>
            {
                try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            });

            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                try { p.WaitForExit(1000); } catch { }
                return new ToolProcessResult(null, SafeResult(stderr), null, true, false, true);
            }

            // Cancelado a meio: o kill do registo faz o processo sair antes do
            // timeout, e um `WaitForExit` bem-sucedido não distingue «acabou»
            // de «mataram-no». Sem esta guarda devolvia-se o stdout parcial
            // (muitas vezes "") como se a ferramenta tivesse corrido bem —
            // era isto que fazia o teste de cancelamento oscilar e que,
            // em produção, entregava uma lista vazia em vez de «cancelado».
            if (ct.IsCancellationRequested)
                return new ToolProcessResult(null, SafeResult(stderr), null, false, true, true);

            var remaining = timeoutMs - (int)Math.Min(timeoutMs, clock.ElapsedMilliseconds);
            try
            {
                if (!Task.WaitAll(new Task[] { stdout, stderr }, Math.Max(1, remaining), ct))
                    return new ToolProcessResult(null, SafeResult(stderr), null, true, false, true);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new ToolProcessResult(null, SafeResult(stderr), null, false, true, true);
            }

            return new ToolProcessResult(stdout.Result, stderr.Result, p.ExitCode, false, false, true);
        }
        catch
        {
            return new ToolProcessResult(null, "", null, false, false, false);
        }
    }

    private static string SafeResult(Task<string> read)
    {
        try { return read.IsCompleted ? read.Result : ""; }
        catch { return ""; }
    }
}
