using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using OficinaDiag.Log;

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

/// <summary>Como vai uma ferramenta que ainda está a correr: o que já escreveu e quanto já leu.</summary>
/// <param name="BytesRead">Negativo quando o sistema não o diz.</param>
internal readonly record struct ToolPulse(string Output, long BytesRead);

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

    /// <summary>Versão detalhada usada pelo DeviceExec para auditoria e erros úteis.
    /// <paramref name="drainGraceMs"/> é o teto da drenagem dos pipes depois de o
    /// processo sair — os testes alargam-no para sincronizar o cancelamento com
    /// a janela de drenagem sem depender do agendador de uma máquina carregada.
    /// <paramref name="closeInput"/> fecha a entrada: uma ferramenta que faça uma pergunta
    /// recebe o fim da entrada em vez de ficar à espera numa consola que ninguém vê.
    /// <paramref name="pulse"/> é chamado uma vez por segundo enquanto a ferramenta corre;
    /// se devolver falso, ela é parada e o resultado traz o que já tinha escrito.</summary>
    internal static ToolProcessResult RunDetailed(string exe, IReadOnlyList<string> arguments, int timeoutMs,
        CancellationToken ct = default, Encoding? outputEncoding = null, int drainGraceMs = 2000,
        bool closeInput = false, Func<ToolPulse, bool>? pulse = null)
    {
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = closeInput,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = outputEncoding,
            };
            foreach (var arg in arguments)
                psi.ArgumentList.Add(arg);

            using var p = Process.Start(psi);
            if (p is null)
                return new ToolProcessResult(null, "", null, false, false, false);
            if (closeInput) p.StandardInput.Close();

            // Em Windows o Kill(entireProcessTree) enumera a árvore DEPOIS de
            // matar o pai — um neto criado/órfão nessa janela podia escapar.
            // Um Job agrupa o processo e os descendentes criados
            // depois da associação; TerminateJobObject mata-os como um conjunto.
            // Não usa KILL_ON_JOB_CLOSE: no sucesso o Job fecha sem matar nada.
            using var job = WindowsJob.TryAssign(p);

            // Sem `ct` nas leituras de propósito: com ele, cancelar fazia a
            // leitura lançar e o `catch` devolvia null por uma via lateral —
            // a guarda do cancelamento ficava sem dono e o comportamento
            // dependia de quem chegasse primeiro. A leitura termina quando o
            // pipe fecha (processo morto pelo kill) e a decisão «cancelado →
            // null» fica num sítio só, depois do `WaitForExit`.
            // Threads próprias, não o threadpool: ler um pipe bloqueia a thread, e
            // num PC de 4 núcleos uma recolha longa esgotava-as. A leitura ficava
            // em fila mais do que a folga e uma resposta pronta passava por timeout.
            var written = new StringBuilder();
            var stdout = pulse is null ? ReadOnOwnThread(p.StandardOutput) : ReadOnOwnThread(p.StandardOutput, written);
            var stderr = ReadOnOwnThread(p.StandardError);

            var timeoutFired = 0;
            void KillTree()
            {
                // Primeiro a árvore vista pelo .NET (apanha quem nasceu antes da
                // associação ao Job); depois o Job, que apanha os descendentes
                // destacados do `cmd` que a árvore não vê.
                try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
                job?.Terminate();
            }

            // O timeout não pode depender do WaitForExit que está a medir:
            // o temporizador mata a árvore mesmo que a espera do processo
            // esteja enganada, e a espera com folga continua limitada se o
            // próprio kill falhar. Antes disto o timeout era uma espera
            // passiva — uma falha no WaitForExit deixava o scan sem saída.
            using var timeoutCts = new CancellationTokenSource();
            timeoutCts.CancelAfter(Math.Max(1, timeoutMs));
            using var timeoutKill = timeoutCts.Token.Register(() =>
            {
                // O callback pode ser despachado mesmo quando o processo já
                // saiu dentro do prazo. Marcar timeout aí falseava uma corrida
                // limpa — e o KillTree só interessa se ainda houver raiz viva.
                // Um processo a meio de sair reporta HasExited=false durante o
                // teardown inteiro: amostras pontuais podiam cair todas dentro
                // dessa janela. Espera contínua no handle em vez de amostras —
                // apanha a saída em qualquer instante da folga, não só nos
                // pontos medidos. Se nem assim sair, estava genuinamente vivo
                // no prazo e o timeout é a classificação honesta.
                var exited = false;
                try { exited = p.WaitForExit(150); } catch { }
                if (exited) return;
                Interlocked.Exchange(ref timeoutFired, 1);
                KillTree();
            });

            // Cancelamento mata o filho logo, em vez de deixar órfãos. As
            // registrations são dispostas antes do Job (ordem inversa dos
            // usings) e o Dispose espera por callbacks em curso — nenhum
            // callback usa o handle do Job depois de ele fechar.
            using var kill = ct.Register(KillTree);

            const int killGraceMs = 1500;
            var hardWaitMs = timeoutMs > int.MaxValue - killGraceMs
                ? int.MaxValue
                : Math.Max(1, timeoutMs) + killGraceMs;
            var startedAt = Environment.TickCount64;
            bool Exited()
            {
                if (pulse is null) return p.WaitForExit(hardWaitMs);
                while (true)
                {
                    var left = hardWaitMs - (Environment.TickCount64 - startedAt);
                    if (left <= 0) return false;
                    if (p.WaitForExit((int)Math.Min(1000, left))) return true;
                    string output;
                    lock (written) output = written.ToString();
                    var goOn = true;
                    // Mostrar o progresso nunca pode largar a meio uma ferramenta que está a escrever.
                    try { goOn = pulse(new ToolPulse(output, BytesRead(p))); } catch { }
                    if (!goOn) KillTree();
                }
            }
            if (!Exited())
            {
                Interlocked.Exchange(ref timeoutFired, 1);
                KillTree();
                try { p.WaitForExit(1000); } catch { }
                // O cancelamento do operador vence sempre o prazo: um kill
                // lento que estoura a espera longa é cancelamento, não timeout.
                if (ct.IsCancellationRequested)
                    return new ToolProcessResult(null, SafeResult(stderr), null, false, true, true);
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
            if (Volatile.Read(ref timeoutFired) != 0)
                return new ToolProcessResult(null, SafeResult(stderr), null, true, false, true);
            // Cobertura da corrida tardia do temporizador: se o callback só
            // for despachado depois de o processo sair (threadpool cheia, GC),
            // a flag nunca é marcada — mas o relógio não mente. Um comando
            // que acabou claramente depois do prazo não pode passar por
            // pontual: uma receita que conta com o timeout para parar avançava
            // na mesma. Os ~250 ms de folga absorvem o ruído de agendamento —
            // abaixo disso ninguém distingue «acabou em cima» de «acabou».
            if (Environment.TickCount64 - startedAt - Math.Max(1, timeoutMs) > 250)
                return new ToolProcessResult(null, SafeResult(stderr), null, true, false, true);

            // O processo já saiu: drenar os pipes é memória/buffer local, não
            // trabalho do aparelho. Mesmo assim tem teto próprio — um descendente
            // que herde o pipe não pode segurar a recolha para sempre.
            // Loop manual em vez de WaitAll-com-token: a classificação do
            // cancelamento não pode depender das corridas internas da espera —
            // se o operador cancelou, a resposta é cancelamento em qualquer
            // interleamento, e a espera acorda em milissegundos.
            var drainDeadline = Environment.TickCount64 + drainGraceMs;
            bool drained;
            while (true)
            {
                if (stdout.IsCompleted && stderr.IsCompleted)
                {
                    drained = true;
                    break;
                }
                if (ct.IsCancellationRequested)
                {
                    return new ToolProcessResult(null, SafeResult(stderr), null, false, true, true);
                }
                if (Environment.TickCount64 >= drainDeadline)
                {
                    drained = false;
                    break;
                }
                Thread.Sleep(25);
            }
            if (!drained)
            {
                // Um descendente que herdou o pipe ainda está vivo — fechar o
                // Job sem o terminar devolvia o controlo mas deixava a ferramenta
                // a correr em segundo plano (e a segurar relay/porta/ficheiros).
                KillTree();
                if (ct.IsCancellationRequested)
                    return new ToolProcessResult(null, SafeResult(stderr), null, false, true, true);
                return new ToolProcessResult(null, SafeResult(stderr), null, true, false, true);
            }

            if (ct.IsCancellationRequested)
                return new ToolProcessResult(null, SafeResult(stderr), null, false, true, true);

            return new ToolProcessResult(stdout.Result, stderr.Result, p.ExitCode, false, false, true);
        }
        catch
        {
            return new ToolProcessResult(null, "", null, false, false, false);
        }
    }

    private sealed class WindowsJob : IDisposable
    {
        private readonly object _gate = new();
        private IntPtr _handle;

        private WindowsJob(IntPtr handle) => _handle = handle;

        public static WindowsJob? TryAssign(Process process)
        {
            if (!OperatingSystem.IsWindows()) return null;
            var job = CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero) return null;
            try
            {
                if (AssignProcessToJobObject(job, process.Handle))
                    return new WindowsJob(job);
                // Um processo já dentro de outro job (runners de CI, ambientes
                // corporativos) não pode ser aninhado — a proteção contra
                // netos destacados fica degradada ao Kill(entireProcessTree)
                // e isso não pode passar em silêncio.
                AppLog.Write("ToolProcess: processo já pertence a um job — proteção de netos degradada");
            }
            catch { /* processo já saiu — cai no Kill(entireProcessTree) de fallback */ }
            CloseHandle(job);
            return null;
        }

        public void Terminate()
        {
            // O portão fecha a corrida com o Dispose: sem ele, um handle já
            // lido podia ser fechado e reutilizado pelo sistema antes do
            // TerminateJobObject — e o terminate caía num objeto alheio.
            lock (_gate)
            {
                if (_handle != IntPtr.Zero) TerminateJobObject(_handle, 1);
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                var handle = _handle;
                _handle = IntPtr.Zero;
                if (handle != IntPtr.Zero) CloseHandle(handle);
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr jobAttributes, string? name);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TerminateJobObject(IntPtr job, uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);
    }

    private static Task<string> ReadOnOwnThread(StreamReader reader) =>
        Task.Factory.StartNew(reader.ReadToEnd, CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static Task<string> ReadOnOwnThread(StreamReader reader, StringBuilder written) =>
        Task.Factory.StartNew(() =>
        {
            var buffer = new char[1024];
            int count;
            while ((count = reader.Read(buffer, 0, buffer.Length)) > 0)
                lock (written) written.Append(buffer, 0, count);
            lock (written) return written.ToString();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static long BytesRead(Process process)
    {
        try
        {
            return OperatingSystem.IsWindows() && GetProcessIoCounters(process.Handle, out var counters)
                ? (long)counters.ReadTransferCount : -1;
        }
        catch (InvalidOperationException) { return -1; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessIoCounters(IntPtr process, out IoCounters counters);

    private static string SafeResult(Task<string> read)
    {
        try { return read.IsCompleted ? read.Result : ""; }
        catch { return ""; }
    }
}
