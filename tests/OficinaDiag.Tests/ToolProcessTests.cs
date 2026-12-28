using System.Diagnostics;
using OficinaDiag.Devices;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// `ToolProcess` substituiu o bloco repetido do `IosCollector`: o timeout tem
/// de matar a árvore toda, não só o processo lançado — um `idevicediagnostics`
/// órfão segura o relay e o scan seguinte falha.
/// O cenário é montado com um lançador nativo (`sh` no Unix, `cmd` no Windows)
/// que cria um filho de longa duração; o filho **bate** um ficheiro enquanto
/// vive, e é a paragem das batidas que prova a morte dele. Sem PowerShell e sem
/// PID: o arranque do `powershell.exe` foi o único componente cujo tempo não
/// controlávamos, e foi ele que deixou dois testes pendurados aos 30 s no
/// Windows sem diagnóstico.
/// </summary>
[Collection(SerialCollection.Name)]
public class ToolProcessTests
{
    [Fact]
    public void SemExecutavelDevolveNulo() =>
        Assert.Null(ToolProcess.Run("/caminho/que/nao/existe", ["--version"], 1000));

    [Fact]
    public void DevolveOStdoutDoProcesso()
    {
        var (exe, args) = OperatingSystem.IsWindows()
            ? ("cmd.exe", new[] { "/c", "echo ok" })
            : ("/bin/echo", new[] { "ok" });

        Assert.Equal("ok", ToolProcess.Run(exe, args, 5000)?.TrimEnd('\r', '\n'));
    }

    [Fact]
    public void RunDetailed_EsperaPeloStderrNoSucesso()
    {
        var (exe, args) = OperatingSystem.IsWindows()
            ? ("cmd.exe", new[] { "/c", "echo out&& echo erro>&2" })
            : ("/bin/sh", new[] { "-c", "echo out; echo erro >&2" });

        var result = ToolProcess.RunDetailed(exe, args, 5000);

        Assert.True(result.Completed);
        Assert.Equal("out", result.Stdout?.TrimEnd('\r', '\n'));
        Assert.Equal("erro", result.Stderr.TrimEnd('\r', '\n'));
    }

    [Fact]
    public void EntradaFechada_UmaPerguntaNaoFicaAEspera()
    {
        var (exe, args) = OperatingSystem.IsWindows()
            ? ("cmd.exe", new[] { "/c", "set /p x=& echo fim" })
            : ("/bin/sh", new[] { "-c", "read x; echo fim" });

        var result = ToolProcess.RunDetailed(exe, args, 5000, closeInput: true);

        Assert.True(result.Completed);
        Assert.Equal("fim", result.Stdout?.Trim());
    }

    [Fact]
    public void Vigiada_VeOQueJaEscreveu_EParaQuandoSeManda()
    {
        var (exe, args) = OperatingSystem.IsWindows()
            ? ("cmd.exe", new[] { "/c", "echo inicio& ping -n 60 127.0.0.1 >nul" })
            : ("/bin/sh", new[] { "-c", "echo inicio; sleep 60" });

        var result = ToolProcess.RunDetailed(exe, args, 30_000, pulse: p => !p.Output.Contains("inicio"));

        Assert.True(result.Completed);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Equal("inicio", result.Stdout?.Trim());
    }

    [Fact]
    public void Vigiada_UmErroAMostrarOProgresso_NaoLargaAFerramenta()
    {
        var (exe, args) = OperatingSystem.IsWindows()
            ? ("cmd.exe", new[] { "/c", "ping -n 3 127.0.0.1 >nul& echo fim" })
            : ("/bin/sh", new[] { "-c", "sleep 2; echo fim" });

        var result = ToolProcess.RunDetailed(exe, args, 30_000, pulse: _ => throw new InvalidOperationException());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("fim", result.Stdout?.Trim());
    }

    [Fact]
    public async Task ThreadpoolOcupado_NaoAtrasaALeituraDaResposta()
    {
        // No A10 real, com a recolha longa em curso, o adb respondia em 100 ms
        // e a leitura esperava mais de 2 s por uma thread livre.
        using var libertar = new ManualResetEventSlim();
        var ocupados = Enumerable.Range(0, Environment.ProcessorCount * 32)
            .Select(_ => Task.Run(() => libertar.Wait(TimeSpan.FromSeconds(30)))).ToArray();
        try
        {
            var (exe, args) = OperatingSystem.IsWindows()
                ? ("cmd.exe", new[] { "/c", "echo ok" })
                : ("/bin/echo", new[] { "ok" });

            var result = ToolProcess.RunDetailed(exe, args, 5000);

            Assert.True(result.Completed);
            Assert.Equal("ok", result.Stdout?.TrimEnd('\r', '\n'));
        }
        finally
        {
            libertar.Set();
            await Task.WhenAll(ocupados);
        }
    }

    [Fact]
    public void StdoutEncodingUtf8_PreservaAcentos()
    {
        // O plist do ideviceinstaller sai em UTF-8; sem encoding explícito
        // o .NET lê com a página de códigos do Windows e "Médis" corrompe.
        // Emissor real: `dotnet fsi` com Console.OutputEncoding=UTF8 — o
        // `cmd /c chcp 65001` NÃO serve: o echo fica na codepage OEM
        // (verificado a bytes: 0x82 em vez de C3 A9).
        var dir = Directory.CreateTempSubdirectory("oficinadiag-utf8-");
        try
        {
            var script = Path.Combine(dir.FullName, "emit.fsx");
            File.WriteAllText(script, """
                open System
                open System.Text
                Console.OutputEncoding <- Encoding.UTF8
                Console.Out.Write("Médis-Ação")
                """, new System.Text.UTF8Encoding(true));

            // o primeiro arranque do fsi numa máquina de CI fria já passou dos 20 s
            var saida = ToolProcess.Run("dotnet", ["fsi", script], 90_000,
                outputEncoding: System.Text.Encoding.UTF8);

            Assert.Contains("Médis-Ação", saida);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task TimeoutMataAFilhaToda()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-kill-");
        try
        {
            // 5 s, não 2: o lançador e o filho arrancam em ms, mas dar folga
            // ao *arranque* não enfraquece a asserção — ela é sobre o kill.
            var launch = await StartChildAsync(dir, timeoutMs: 5000);

            var saida = await launch.Run;
            launch.Clock.Stop();

            Assert.Null(saida);
            Assert.InRange(launch.Clock.ElapsedMilliseconds, 4500, 20000);
            Assert.True(await ParouDeBaterAsync(launch.BeatFile),
                $"o filho continuou vivo depois do timeout — {Diagnostico(dir)}");
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task PipeHerdadoPorDescendenteTemTetoDepoisDoPaiSair()
    {
        // O pai sai já, mas o descendente herda o stdout e fica vivo alguns
        // segundos. Sem teto próprio na drenagem, `ReadToEndAsync` segurava a
        // recolha muito depois de o processo adb ter desaparecido.
        if (OperatingSystem.IsWindows())
        {
            var dir = Directory.CreateTempSubdirectory("oficinadiag-pipe-");
            try
            {
                // Em cmd é preciso um neto `cmd /c`: `start /b ping` direto
                // deixa o pai à espera e não reproduz o caso. O neto herda o
                // pipe e fica vivo depois de o lançador sair.
                var beat = Path.Combine(dir.FullName, "pipe-beat.txt");
                var filho = Path.Combine(dir.FullName, "child.cmd");
                File.WriteAllText(filho, $"""
                    @echo off
                    :loop
                    echo %RANDOM% > "{beat}"
                    ping -n 2 127.0.0.1 >NUL
                    goto loop
                    """);
                var lancador = Path.Combine(dir.FullName, "launcher.cmd");
                File.WriteAllText(lancador, $"@echo off\nstart \"\" /b cmd /c \"{filho}\"\nexit /b\n");

                var clock = Stopwatch.StartNew();
                var result = await Task.Run(() =>
                    ToolProcess.RunDetailed("cmd.exe", ["/c", lancador], 10_000));
                clock.Stop();

                Assert.True(result.TimedOut);
                Assert.Null(result.Stdout);
                Assert.True(clock.ElapsedMilliseconds < 8000,
                    $"a drenagem do pipe ficou presa {clock.ElapsedMilliseconds} ms");
                Assert.True(await ParouDeBaterAsync(beat),
                    "o descendente que herdou o pipe continuou vivo depois do teto da drenagem");
            }
            finally
            {
                // O neto ainda pode estar dentro do ping quando a asserção já
                // passou — esperar o fim dele deixa a pasta apagável.
                await Task.Delay(1600);
                try { dir.Delete(true); } catch (IOException) { }
            }
        }
        else
        {
            var clock = Stopwatch.StartNew();
            var result = await Task.Run(() =>
                ToolProcess.RunDetailed("/bin/sh", ["-c", "sleep 4 & exit 0"], 10_000));
            clock.Stop();

            Assert.True(result.TimedOut);
            Assert.Null(result.Stdout);
            Assert.True(clock.ElapsedMilliseconds < 8000,
                $"a drenagem do pipe ficou presa {clock.ElapsedMilliseconds} ms");
        }
    }

    [Fact]
    public async Task CancelamentoDuranteDrenagemDevolveCancelado()
    {
        // O pai sai já mas o descendente herda o pipe — a drenagem fica
        // bloqueada à espera dele. Se o operador cancela nessa janela, o
        // resultado tem de ser Cancelled (nunca TimedOut): o motivo real é a
        // intenção do operador, não o prazo.
        if (!OperatingSystem.IsWindows()) return; // o cenário cmd/start é Windows-only aqui
        var dir = Directory.CreateTempSubdirectory("oficinadiag-draincancel-");
        try
        {
            var filho = Path.Combine(dir.FullName, "child.cmd");
            var batimento = Path.Combine(dir.FullName, "beat");
            // O filho prova estar vivo gravando um batimento antes de segurar
            // o pipe — o cancelamento dispara sobre esse sinal, nunca sobre
            // relógio de parede (numa máquina carregada o Task.Delay tanto
            // chega atrasado como atrasa o próprio Cancel, e a corrida ficava
            // dependente do agendador em vez do cenário testado).
            File.WriteAllText(filho, "@echo off\r\necho beat>\"" + batimento + "\"\r\nping -n 8 127.0.0.1 >NUL\r\n");
            var lancador = Path.Combine(dir.FullName, "launcher.cmd");
            File.WriteAllText(lancador, "@echo off\r\nstart \"\" /b cmd /c \"" + filho + "\"\r\nexit /b\r\n");

            using var cts = new CancellationTokenSource();
            // Janela de drenagem alargada no teste: o batimento do descendente
            // pode demorar segundos a aparecer numa máquina carregada (a
            // criação do processo neto não depende de nós) e a janela de
            // produção — 2 s — fechava antes de o cancelamento sequer existir.
            // Com 8 s há folga real para o cancelamento cair dentro da drenagem.
            var corrida = Task.Run(() =>
                ToolProcess.RunDetailed("cmd.exe", ["/c", lancador], 30_000, cts.Token, drainGraceMs: 8000));
            // O cancelamento é chamado na thread do próprio teste — síncrono,
            // sem depender de o agendador dar uma thread a uma task auxiliar.
            // O batimento prova que o descendente está vivo e a segurar o
            // pipe: só aí a drenagem está garantidamente em curso.
            var reloj = System.Diagnostics.Stopwatch.StartNew();
            while (!File.Exists(batimento) && !corrida.IsCompleted && reloj.ElapsedMilliseconds < 7000)
                await Task.Delay(20);
            cts.Cancel();
            var result = await corrida.WaitAsync(TimeSpan.FromSeconds(12));

            Assert.True(result.Cancelled,
                $"cancelamento na drenagem devolveu timeout={result.TimedOut} em vez de cancelado");
            Assert.False(result.TimedOut);
        }
        finally
        {
            await Task.Delay(1600);
            try { dir.Delete(true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task CancelamentoTambemMataAFilha()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-cancel-");
        try
        {
            using var cts = new CancellationTokenSource();
            var launch = await StartChildAsync(dir, timeoutMs: 60_000, cts.Token);

            cts.Cancel();

            // O limite de 5 s é o que dá sentido ao teste: sem ele, um
            // cancelamento que não mata nada passava na mesma, porque o
            // lançador acaba sozinho aos 60 s e o `Run` devolve null.
            string? saida;
            try
            {
                saida = await launch.Run.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (TimeoutException)
            {
                Assert.Fail($"o cancelamento não matou o processo em 5 s — {Diagnostico(dir)}");
                return;
            }

            Assert.Null(saida);
            Assert.True(await ParouDeBaterAsync(launch.BeatFile),
                $"o filho continuou vivo depois do cancelamento — {Diagnostico(dir)}");
        }
        finally { dir.Delete(true); }
    }

    private sealed record Launch(Task<string?> Run, string BeatFile, Stopwatch Clock);

    /// <summary>
    /// Arranca o lançador e espera que o filho dê sinal de vida. O `Run` corre
    /// em paralelo com essa espera: o teste não depende de o filho aparecer
    /// depressa, só de aparecer.
    /// </summary>
    private static async Task<Launch> StartChildAsync(
        DirectoryInfo dir, int timeoutMs, CancellationToken ct = default)
    {
        var beat = Path.Combine(dir.FullName, "beat.txt");
        var (exe, args) = Spawner(dir);

        var clock = Stopwatch.StartNew();
        var run = Task.Run(() => ToolProcess.Run(exe, args, timeoutMs, ct), CancellationToken.None);

        var espera = Stopwatch.StartNew();
        while (!File.Exists(beat) && espera.ElapsedMilliseconds < 30_000)
            await Task.Delay(20);

        Assert.True(File.Exists(beat), $"o filho não chegou a bater — {Diagnostico(dir)}");
        return new Launch(run, beat, clock);
    }

    /// <summary>
    /// O que ficou no diretório. Sem isto, uma falha dizia só «não apareceu»;
    /// com isto distingue-se «o lançador nunca correu» de «correu e o filho
    /// não arrancou».
    /// </summary>
    private static string Diagnostico(DirectoryInfo dir)
    {
        string Ler(string nome)
        {
            var p = Path.Combine(dir.FullName, nome);
            try { return File.Exists(p) ? File.ReadAllText(p).Trim() : "(ausente)"; }
            catch (IOException) { return "(bloqueado)"; }
        }

        return $"started={Ler("launcher-started.txt")}; beat={Ler("beat.txt")}; " +
               $"ficheiros={string.Join(",", dir.GetFileSystemInfos().Select(f => f.Name))}";
    }

    /// <summary>
    /// Espera 2,5 s e diz se o ficheiro parou de mudar. O filho bate a cada
    /// ~0,5 s (Unix) / ~1 s (Windows), por isso quatro batidas perdidas são
    /// morte, não lentidão.
    /// </summary>
    private static async Task<bool> ParouDeBaterAsync(string beatFile)
    {
        static DateTime Mtime(string path)
        {
            try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue; }
            catch (IOException) { return DateTime.MinValue; }
        }

        var antes = Mtime(beatFile);
        await Task.Delay(2500);
        return Mtime(beatFile) == antes;
    }

    /// <summary>
    /// Lançador nativo: `sh` no Unix, `cmd` no Windows. O lançador deixa um
    /// marcador, arranca o filho e fica vivo até ser morto — é ele que o
    /// `ToolProcess` lança e cuja árvore tem de morrer.
    /// </summary>
    private static (string Exe, IReadOnlyList<string> Args) Spawner(DirectoryInfo dir)
    {
        var beat = Path.Combine(dir.FullName, "beat.txt");
        var marcador = Path.Combine(dir.FullName, "launcher-started.txt");

        if (OperatingSystem.IsWindows())
        {
            var filho = Path.Combine(dir.FullName, "child.cmd");
            File.WriteAllText(filho, $"""
                @echo off
                :loop
                echo %RANDOM% > "{beat}"
                ping -n 2 127.0.0.1 >NUL
                goto loop
                """);

            var lancador = Path.Combine(dir.FullName, "launcher.cmd");
            File.WriteAllText(lancador, $"""
                @echo off
                echo ok > "{marcador}"
                start "" /b cmd /c "{filho}"
                ping -n 60 127.0.0.1 >NUL
                """);
            return ("cmd.exe", new[] { "/c", lancador });
        }

        var shFilho = Path.Combine(dir.FullName, "child.sh");
        File.WriteAllText(shFilho, $"#!/bin/sh\nwhile :; do echo $$ > \"{beat}\"; sleep 0.5; done\n");
        File.SetUnixFileMode(shFilho,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var sh = Path.Combine(dir.FullName, "launcher.sh");
        File.WriteAllText(sh,
            $"#!/bin/sh\necho ok > \"{marcador}\"\n\"{shFilho}\" &\nwait\n");
        File.SetUnixFileMode(sh,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return ("/bin/sh", new[] { sh });
    }
}
