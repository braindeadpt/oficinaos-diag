using System.IO.Compression;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;

namespace OficinaDiag.Tests;

[Collection(SerialCollection.Name)]
public class AndroidScanInteractionTests
{
    private const string Serial = "SERIALINTERACAO1";

    [Fact]
    public async Task SaltarPassoCancelaSóEssePassoEOScanContinua()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-scan-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var identityStarted = new TaskCompletionSource<object?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var exec = new DeviceExec(adb, null, (_, arguments, _, token, _) =>
            {
                if (arguments.Contains("getprop"))
                {
                    identityStarted.TrySetResult(null);
                    token.WaitHandle.WaitOne(10_000);
                    return new ToolProcessResult(null, "", null, false,
                        token.IsCancellationRequested, true);
                }
                return new ToolProcessResult("", "", 0, false, false, true);
            });
            var control = new AndroidScanControl();
            var events = new List<AndroidScanProgress>();
            var collector = new AndroidCollector(exec, securityAudit: false, bugreportConsent: false,
                control: control);
            var collect = collector.CollectAsync(Serial, CancellationToken.None,
                new ImmediateProgress<AndroidScanProgress>(events.Add));
            await identityStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

            control.SkipCurrentStep();
            var report = await collect.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Contains(events, p => p.StepId == "identity" && p.Event == AndroidScanStepEvent.Skipped);
            Assert.Equal("warn", report.Results["scan"].Status);
            Assert.Contains("identidade", report.Results["scan"].Detail);
            Assert.Contains(events, p => p.StepId == "security" && p.Event == AndroidScanStepEvent.Started);
            Assert.Contains(events, p => p.StepId == "logs" && p.Event == AndroidScanStepEvent.Started);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task SaltarDuranteBugreportRegistaPassoSaltadoSemOTratarComoFalha()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-scan-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var bugreportStarted = new TaskCompletionSource<object?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var exec = new DeviceExec(adb, null, (_, arguments, _, token, _) =>
            {
                var line = string.Join(' ', arguments);
                if (line.Contains("dumpstate.is_running"))
                    return new ToolProcessResult("running=0\nsvcz=stopped\nsvc=stopped\n",
                        "", 0, false, false, true);
                if (arguments.Contains("bugreport"))
                {
                    bugreportStarted.TrySetResult(null);
                    token.WaitHandle.WaitOne(10_000);
                    return new ToolProcessResult(null, "", null, false,
                        token.IsCancellationRequested, true);
                }
                return new ToolProcessResult("", "", 0, false, false, true);
            });
            var control = new AndroidScanControl();
            var events = new List<AndroidScanProgress>();
            var collector = new AndroidCollector(exec, securityAudit: false, bugreportConsent: true,
                control: control, failureHandler: new SkipHandler());
            var collect = collector.CollectAsync(Serial, CancellationToken.None,
                new ImmediateProgress<AndroidScanProgress>(events.Add));
            await bugreportStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            control.SkipCurrentStep();
            var report = await collect.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal("skipped", report.Results["logs.bugreport"].Status);
            Assert.Equal("passo saltado", report.Results["logs.bugreport"].Value);
            Assert.Contains(events, p => p.StepId == "bugreport" && p.Event == AndroidScanStepEvent.Skipped);
            Assert.DoesNotContain(events, p => p.StepId == "bugreport" && p.Event == AndroidScanStepEvent.Failed);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task BugreportEmTimeoutPedeDecisaoETentaOutraVez()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-scan-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var attempts = 0;
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
            {
                var line = string.Join(' ', arguments);
                if (line.Contains("dumpstate.is_running"))
                    return new ToolProcessResult("running=0\nsvcz=stopped\nsvc=stopped\n",
                        "", 0, false, false, true);
                if (arguments.Contains("getprop"))
                    return new ToolProcessResult(
                        "[ro.product.brand]: [samsung]\n[ro.product.model]: [SM-A105F]\n[ro.build.version.release]: [11]\n",
                        "", 0, false, false, true);
                if (arguments.Contains("bugreport"))
                {
                    attempts++;
                    if (attempts == 1)
                        return new ToolProcessResult(null, "", null, true, false, true);
                    var index = Array.IndexOf(arguments.ToArray(), "bugreport");
                    var zipPath = arguments[index + 1];
                    using (var stream = File.Create(zipPath))
                    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                        zip.CreateEntry("bugreport-test.txt");
                    return new ToolProcessResult("", "", 0, false, false, true);
                }
                return new ToolProcessResult("", "", 0, false, false, true);
            });
            var handler = new RetryOnceHandler();
            var events = new List<AndroidScanProgress>();
            var collector = new AndroidCollector(exec, securityAudit: false, bugreportConsent: true,
                failureHandler: handler);

            var report = await collector.CollectAsync(Serial, CancellationToken.None,
                new ImmediateProgress<AndroidScanProgress>(events.Add)).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(2, attempts);
            Assert.Equal(1, handler.Calls);
            Assert.Equal("info", report.Results["logs.bugreport"].Status);
            Assert.Equal("Galaxy A10", report.Device.MarketingName);
            Assert.Equal("Samsung Galaxy A10", report.Results["identity.model"].Value);
            Assert.Contains("SM-A105F", report.Results["identity.model"].Detail);
            Assert.Contains(events, p => p.DeviceName == "Samsung Galaxy A10");
            Assert.Contains(events, p => p.StepId == "bugreport" && p.Event == AndroidScanStepEvent.Failed);
            Assert.Contains(events, p => p.StepId == "bugreport" && p.Subphase == "receiving");
        }
        finally { dir.Delete(true); }
    }


    [Fact]
    public async Task BugreportEmTimeoutComSaltarNaoTentaOutraVez()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-scan-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var attempts = 0;
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
            {
                var line = string.Join(' ', arguments);
                if (line.Contains("dumpstate.is_running"))
                    return new ToolProcessResult("running=0\nsvcz=stopped\nsvc=stopped\n",
                        "", 0, false, false, true);
                if (arguments.Contains("bugreport"))
                {
                    attempts++;
                    return new ToolProcessResult(null, "", null, true, false, true);
                }
                return new ToolProcessResult("", "", 0, false, false, true);
            });
            var handler = new SkipHandler();
            var collector = new AndroidCollector(exec, securityAudit: false, bugreportConsent: true,
                failureHandler: handler);

            var report = await collector.CollectAsync(Serial, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(1, attempts);
            Assert.Equal(1, handler.Calls);
            Assert.Equal("skipped", report.Results["logs.bugreport"].Status);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task EsperaDaDecisaoContaParaOOrcamentoRealDoScan()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-scan-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var attempts = 0;
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
            {
                var line = string.Join(' ', arguments);
                if (line.Contains("dumpstate.is_running"))
                    return new ToolProcessResult("running=0\nsvcz=stopped\nsvc=stopped\n",
                        "", 0, false, false, true);
                if (arguments.Contains("bugreport"))
                {
                    attempts++;
                    return new ToolProcessResult(null, "", null, true, false, true);
                }
                return new ToolProcessResult("", "", 0, false, false, true);
            });
            // Tempo falso partilhado pelo orçamento e pelo atraso da decisão:
            // o esgotamento só acontece quando a prova manda — depois de o
            // handler ser consultado — e nunca antes de o scan chegar ao
            // passo bugreport, que era a corrida que zerava o handler.Calls
            // sob carga (o orçamento de 600 ms esgotava-se no arranque).
            var tempoFalso = new FakeTimeProvider();
            var consultado = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new DelayedRetryHandler(1500, tempoFalso, consultado);
            var collector = new AndroidCollector(exec, securityAudit: false, bugreportConsent: true,
                scanBudgetMs: 600, failureHandler: handler, timeProvider: tempoFalso);

            var recolha = collector.CollectAsync(Serial, CancellationToken.None);
            await consultado.Task.WaitAsync(TimeSpan.FromSeconds(30));
            tempoFalso.Advance(TimeSpan.FromMilliseconds(600));
            var report = await recolha.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal(1, handler.Calls);
            Assert.Equal(1, attempts);
            Assert.Equal("skipped", report.Results["logs.bugreport"].Status);
            Assert.Equal("tempo limite", report.Results["logs.bugreport"].Value);
            Assert.Equal("incompleto", report.Results["scan"].Value);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task BugreportRetriesTemTetoMesmoSeHandlerInsistir()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-scan-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var attempts = 0;
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
            {
                var line = string.Join(' ', arguments);
                if (line.Contains("dumpstate.is_running"))
                    return new ToolProcessResult("running=0\nsvcz=stopped\nsvc=stopped\n",
                        "", 0, false, false, true);
                if (arguments.Contains("bugreport"))
                {
                    attempts++;
                    return new ToolProcessResult(null, "", null, true, false, true);
                }
                return new ToolProcessResult("", "", 0, false, false, true);
            });
            var handler = new AlwaysRetryHandler();
            var events = new List<AndroidScanProgress>();
            var collector = new AndroidCollector(exec, securityAudit: false, bugreportConsent: true,
                failureHandler: handler);

            var report = await collector.CollectAsync(Serial, CancellationToken.None,
                new ImmediateProgress<AndroidScanProgress>(events.Add)).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(AndroidCollector.BugreportMaxAttempts, attempts);
            Assert.Equal(AndroidCollector.BugreportMaxAttempts - 1, handler.Calls);
            Assert.Equal("skipped", report.Results["logs.bugreport"].Status);
            Assert.Equal(2, events.Count(p => p.StepId == "bugreport"
                && p.Event == AndroidScanStepEvent.Failed));
            Assert.DoesNotContain(events, p => p.StepId == "bugreport"
                && p.Event == AndroidScanStepEvent.Skipped);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task RetryDoBugreportConsomeOMesmoOrcamentoDoScan()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-scan-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var attempts = 0;
            var segundaTentativa = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var exec = new DeviceExec(adb, null, (_, arguments, _, token, _) =>
            {
                var line = string.Join(' ', arguments);
                if (line.Contains("dumpstate.is_running"))
                    return new ToolProcessResult("running=0\nsvcz=stopped\nsvc=stopped\n",
                        "", 0, false, false, true);
                if (arguments.Contains("bugreport"))
                {
                    attempts++;
                    if (attempts == 1)
                        return new ToolProcessResult(null, "", null, true, false, true);
                    if (attempts == 2)
                        segundaTentativa.TrySetResult();
                    token.WaitHandle.WaitOne(5000);
                    return new ToolProcessResult(null, "", null, false,
                        token.IsCancellationRequested, true);
                }
                return new ToolProcessResult("", "", 0, false, false, true);
            });
            // O tempo falso avança em fases, como acontecia ao acaso no relógio
            // real: primeiro os 200 ms da decisão (o retry arranca), depois o
            // resto do orçamento com a segunda tentativa já em curso. Sem as
            // fases, o orçamento de 1000 ms podia esgotar-se antes de a
            // decisão sequer começar — e attempts ficava em 1 ao acaso.
            var tempoFalso = new FakeTimeProvider();
            var consultado = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new DelayedRetryHandler(200, tempoFalso, consultado);
            var collector = new AndroidCollector(exec, securityAudit: false, bugreportConsent: true,
                scanBudgetMs: 1000, failureHandler: handler, timeProvider: tempoFalso);

            var recolha = collector.CollectAsync(Serial, CancellationToken.None);
            await consultado.Task.WaitAsync(TimeSpan.FromSeconds(30));
            tempoFalso.Advance(TimeSpan.FromMilliseconds(200));
            await segundaTentativa.Task.WaitAsync(TimeSpan.FromSeconds(30));
            tempoFalso.Advance(TimeSpan.FromMilliseconds(800));
            var report = await recolha.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal(2, attempts);
            Assert.Equal(1, handler.Calls);
            Assert.Equal("warn", report.Results["scan"].Status);
        }
        finally { dir.Delete(true); }
    }


    [Fact]
    public async Task BugreportNaoProduzidoPedeDecisaoETentaOutraVez()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-scan-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var attempts = 0;
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
            {
                var line = string.Join(' ', arguments);
                if (line.Contains("dumpstate.is_running"))
                    return new ToolProcessResult("running=0\nsvcz=stopped\nsvc=stopped\n",
                        "", 0, false, false, true);
                if (arguments.Contains("bugreport"))
                {
                    attempts++;
                    if (attempts == 1)
                        return new ToolProcessResult("", "", 0, false, false, true); // saída 0, mas zip vazio/ausente
                    var index = Array.IndexOf(arguments.ToArray(), "bugreport");
                    var zipPath = arguments[index + 1];
                    using (var stream = File.Create(zipPath))
                    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                        zip.CreateEntry("bugreport-test.txt");
                    return new ToolProcessResult("", "", 0, false, false, true);
                }
                return new ToolProcessResult("", "", 0, false, false, true);
            });
            var handler = new RetryOnceHandler("not-produced");
            var collector = new AndroidCollector(exec, securityAudit: false, bugreportConsent: true,
                failureHandler: handler);

            var report = await collector.CollectAsync(Serial, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(2, attempts);
            Assert.Equal(1, handler.Calls);
            Assert.Equal("info", report.Results["logs.bugreport"].Status);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task BugreportIlegivelPedeDecisaoETentaOutraVez()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-scan-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var attempts = 0;
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
            {
                var line = string.Join(' ', arguments);
                if (line.Contains("dumpstate.is_running"))
                    return new ToolProcessResult("running=0\nsvcz=stopped\nsvc=stopped\n",
                        "", 0, false, false, true);
                if (arguments.Contains("bugreport"))
                {
                    attempts++;
                    var index = Array.IndexOf(arguments.ToArray(), "bugreport");
                    var zipPath = arguments[index + 1];
                    if (attempts == 1)
                        File.WriteAllText(zipPath, "isto não é um zip");
                    else
                    {
                        using var stream = File.Create(zipPath);
                        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
                        zip.CreateEntry("bugreport-test.txt");
                    }
                    return new ToolProcessResult("", "", 0, false, false, true);
                }
                return new ToolProcessResult("", "", 0, false, false, true);
            });
            var handler = new RetryOnceHandler("read-failed");
            var collector = new AndroidCollector(exec, securityAudit: false, bugreportConsent: true,
                failureHandler: handler);

            var report = await collector.CollectAsync(Serial, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(2, attempts);
            Assert.Equal(1, handler.Calls);
            Assert.Equal("info", report.Results["logs.bugreport"].Status);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task SaltarDepoisDeFalhaMarcaOPassoComoSaltadoNaoComoFeito()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-scan-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
            {
                var line = string.Join(' ', arguments);
                if (line.Contains("dumpstate.is_running"))
                    return new ToolProcessResult("running=0\nsvcz=stopped\nsvc=stopped\n",
                        "", 0, false, false, true);
                if (arguments.Contains("bugreport"))
                    return new ToolProcessResult(null, "", null, true, false, true);
                return new ToolProcessResult("", "", 0, false, false, true);
            });
            var events = new List<AndroidScanProgress>();
            var collector = new AndroidCollector(exec, securityAudit: false, bugreportConsent: true,
                failureHandler: new SkipHandler());

            var report = await collector.CollectAsync(Serial, CancellationToken.None,
                new ImmediateProgress<AndroidScanProgress>(events.Add)).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal("skipped", report.Results["logs.bugreport"].Status);
            Assert.Contains(events, p => p.StepId == "bugreport" && p.Event == AndroidScanStepEvent.Skipped);
        }
        finally { dir.Delete(true); }
    }

    private sealed class AlwaysRetryHandler : IAndroidScanFailureHandler
    {
        public int Calls { get; private set; }

        public Task<AndroidScanFailureDecision> ResolveAsync(
            AndroidScanStepFailure failure, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(AndroidScanFailureDecision.Retry);
        }
    }

    private sealed class DelayedRetryHandler(
        int delayMs, TimeProvider? timeProvider = null,
        TaskCompletionSource? consultado = null) : IAndroidScanFailureHandler
    {
        public int Calls { get; private set; }

        public async Task<AndroidScanFailureDecision> ResolveAsync(
            AndroidScanStepFailure failure, CancellationToken cancellationToken)
        {
            Calls++;
            consultado?.TrySetResult();
            // O atraso corre no mesmo relógio do orçamento quando o teste lhe
            // passa um: só assim o avanço do tempo falso move os dois ao mesmo
            // ritmo e a corrida decisão/orçamento deixa de depender do relógio real.
            await Task.Delay(TimeSpan.FromMilliseconds(delayMs), timeProvider ?? TimeProvider.System, cancellationToken);
            return AndroidScanFailureDecision.Retry;
        }
    }

    private sealed class SkipHandler : IAndroidScanFailureHandler
    {
        public int Calls { get; private set; }

        public Task<AndroidScanFailureDecision> ResolveAsync(
            AndroidScanStepFailure failure, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(AndroidScanFailureDecision.Skip);
        }
    }

    private sealed class RetryOnceHandler(string expectedError = "timeout") : IAndroidScanFailureHandler
    {
        public int Calls { get; private set; }

        public Task<AndroidScanFailureDecision> ResolveAsync(
            AndroidScanStepFailure failure, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal("bugreport", failure.StepId);
            Assert.Equal(expectedError, failure.Error);
            return Task.FromResult(AndroidScanFailureDecision.Retry);
        }
    }

    private sealed class ImmediateProgress<T> : IProgress<T>
    {
        private readonly Action<T> _report;
        public ImmediateProgress(Action<T> report) => _report = report;
        public void Report(T value) => _report(value);
    }
}
