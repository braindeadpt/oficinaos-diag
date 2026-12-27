using System.Windows;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Tests;
using QRCoder;

namespace OficinaDiag;

public partial class MainWindow : Window
{
    /// <summary>
    /// A Coruja só abre páginas seguras e não deixa sair para outro navegador:
    /// as páginas de teste nunca chegavam a aparecer. Diz-se isso à pessoa.
    /// </summary>
    private async Task<bool> CorujaBlocksPagesAsync(DetectedDevice device)
    {
        if (device.Kind != DeviceKind.Android || !await CorujaActiveAsync(device.Id)) return false;
        NotifyUser(L10n.T("log.test.coruja"));
        AssistantScreen.AgentSaid(L10n.T("log.test.coruja"));
        return true;
    }

    private async Task<bool> CorujaActiveAsync(string id)
    {
        var policy = await _deviceExec.ExecuteAsync(id.TrimEnd('!'), AdbCommands.DumpsysDevicePolicy(), 10_000);
        return Install.CorujaInstallPrechecks.ParseDeviceOwnerPackage(policy.Output ?? "")
            == Install.CorujaInstallPrechecks.CorujaPackage;
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_current?.State != "ready" || (_report is not null && !MatchesReport))
        {
            NotifyUser(L10n.T("log.test.mismatch"));
            return;
        }
        try
        {
            if (_report is null)
            {
                // Sem relatório aberto, criar um para o aparelho selecionado —
                // como na bancada: o resultado tem sempre onde aterrar.
                _report = new DeviceReport
                {
                    Platform = _current.Kind == DeviceKind.Android ? "android" : "ios",
                    Device = { Serial = _current.Id },
                };
                _reportDeviceId = _current.Id;
            }
            var target = _current;
            var testedId = target.Id;
            BeginBusy(L10n.T("busy.test"), cancellable: false);
            StopPhoneTest();
            _notice = null;
            if (await CorujaBlocksPagesAsync(target)) return;
            await _tunnel.ClearAsync(); // túnel da sessão anterior não fica pendurado
            _testServer?.Dispose(); // sessão anterior abandonada — liberta a porta
            var server = _testServer = new TestServer(
                language: L10n.Current, theme: ThemeManager.Current);
            if (_current?.Id != testedId || _current.State != "ready") { StopPhoneTest(); return; }
            if (!server.Start())
            {
                _testServer = null;
                server.Dispose();
                NotifyUser(L10n.F("log.test.fail", L10n.T("err.test.htmlmissing")));
                return;
            }
            // InvokeAsync + await: a UI atualiza já e a limpeza do túnel espera
            // fora do dispatcher, sem prender a janela 3 s.
            if (server.IsLoopbackOnly && _current.Kind == DeviceKind.Ios)
            {
                StopPhoneTest();
                NotifyUser(L10n.T("ux.lan"));
                return;
            }
            // O ACK ao telemóvel só sai se houver um relatório DESTE aparelho
            // a receber o resultado — sem ele a página mostrava «entregue» e
            // nada era gravado. Por identidade (não instância): um rescan do
            // mesmo aparelho durante a sessão não condena o retry a 409.
            server.AcceptResult = _ =>
                ReferenceEquals(server, _testServer) && _report is not null && DeviceIds.Same(_reportDeviceId, testedId);
            server.ResultReceived += data => Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    // O resultado pertence ao aparelho em teste — se o relatório
                    // aberto descreve outro dispositivo, recusar em vez de
                    // contaminar o diagnóstico do cliente seguinte.
                    if (!ReferenceEquals(server, _testServer) || _report is null || !DeviceIds.Same(_reportDeviceId, testedId))
                    {
                        NotifyUser(L10n.T("log.test.wrongdev"));
                        return;
                    }
                    TestResultMapper.Apply(_report, data);
                    NotifyUser(L10n.T("log.test.received"));
                    ApplyGrade();
                    // O teste pode correr antes do primeiro scan — os botões
                    // do relatório têm de acordar como no scan/bancada, senão
                    // as medições ficavam invisíveis para exportar/enviar.
                    SyncReportButtons();
                }
                finally
                {
                    // O túnel e a porta fecham mesmo quando o resultado é
                    // recusado — antes o return saltava a limpeza.
                    if (ReferenceEquals(_testServer, server)) StopPhoneTest();
                }
            });

            var url = server.LanUrl;
            // Sem IP de LAN o servidor ficou em loopback — o QR/URL não abre
            // no telemóvel. O Android ainda pode abrir os testes pelo cabo, por
            // isso só o iPhone recebe já o aviso.
            if (server.IsLoopbackOnly)
            {
                Log(L10n.T("log.test.nolan"));
                if (target.Kind == DeviceKind.Ios) NotifyUser(L10n.T("ux.lan"));
            }
            // SafeUrl: o log pode ir para a cloud — o token da sessão é a
            // autorização ativa da página e não pode ficar gravado em claro.
            Log(L10n.F("log.test.url", server.SafeUrl));
            if (target.Kind == DeviceKind.Android)
            {
                // O cabo USB já está ligado: `adb reverse` faz o telefone chegar
                // a 127.0.0.1 sem Wi-Fi nenhum e em contexto seguro — o que
                // também destranca o teste de microfone no browser.
                var serial = testedId.TrimEnd('!');
                var loop = server.LoopbackUrl;
                if (server.HasLoopbackListener && await RunDeviceAsync(serial, AdbCommands.ReverseAdd(server.Port)))
                {
                    _tunnel.Mount(serial, server.Port);
                    if (!ReferenceEquals(server, _testServer) || _current?.Id != testedId)
                    {
                        await _tunnel.ClearAsync();
                        return;
                    }
                    if (!await RunDeviceAsync(serial, AdbCommands.OpenUrl(loop)))
                    {
                        StopPhoneTest();
                        NotifyUser(L10n.T("ux.try"));
                        return;
                    }
                    Log(L10n.T("log.test.reverse"));
                }
                else
                {
                    // adb sem reverse: fica o caminho LAN (Wi-Fi) como antes.
                    if (!ReferenceEquals(server, _testServer) || _current?.Id != testedId) return;
                    if (server.IsLoopbackOnly || !await RunDeviceAsync(serial, AdbCommands.OpenUrl(url)))
                    {
                        StopPhoneTest();
                        NotifyUser(L10n.T("ux.lan"));
                        return;
                    }
                }
                Log(L10n.T("log.test.android"));
            }
            else
            {
                // iPhone: QR para o cliente ler com a câmara
                using var gen = new QRCodeGenerator();
                using var qr = gen.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
                _phoneQr = new QrWindow(qr) { Owner = this };
                _phoneQr.Show();
                Log(L10n.T("log.test.qr"));
            }
        }
        catch (Exception ex) { StopPhoneTest(); NotifyUser(L10n.F("log.test.fail", ex.Message)); }
        finally { EndBusy(); }
    }

    /// <summary>SCAN+ — sessão guiada de potência na janela bancada.</summary>
    private void Bench_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_current is null || _current.State != "ready")
        {
            NotifyUser(L10n.T("log.nodev.usb"));
            return;
        }
        if (HasInteractive)
        {
            NotifyUser(L10n.T("log.interactive.busy"));
            return;
        }
        var d = _current;
        // A sessão recolhe medições para o relatório aberto. Se ele descreve
        // outro aparelho, parar ANTES da bancada — não deixar o técnico
        // percorrer as três fases para o resultado ser descartado ao gravar.
        if (_report is not null && !DeviceIds.Same(_reportDeviceId, d.Id))
        {
            NotifyUser(L10n.T("log.test.mismatch"));
            return;
        }
        Func<Task<LiveTelemetry?>> probe;
        Func<Task>? loadOn = null, loadOff = null;
        if (d.Kind == DeviceKind.Android)
        {
            var adb = new AndroidCollector(_adbPath);
            var serial = d.Id.TrimEnd('!');
            // probe + zonas térmicas — célula vs SoC distingue defeito de peça
            // de throttling; segundo adb por tick é barato a 2s de cadência
            probe = async () =>
            {
                var t = await adb.ProbeAsync(serial);
                if (t is null) return null;
                var soc = await adb.ProbeSocTempAsync(serial);
                return t with { SocTempC = soc };
            };
            // carga de trabalho automática: ecrã acordado + brilho máximo
            loadOn = async () => await adb.ApplyScreenStressAsync(serial);
            loadOff = async () => await adb.ResetBenchScreenStateAsync(serial);
        }
        else
        {
            probe = () => new IosCollector().ProbeAsync(d.Id);
        }

        _busy = true; // ticker pausa durante a sessão
        UpdateAiButtons();
        // O host conta as quedas USB durante a sessão — cruz com o fuel gauge
        // distingue porta/cabo instável de bateria fraca. A contagem é por
        // tentativa e só durante as medições: Begin repõe-a e End desarma-a
        // (sessionStarted/sessionEnded) — quedas antes do Iniciar ou depois
        // do fim do teste não são do relatório.
        var drops = new UsbDropCounter(d.Id);
        void OnDrop(DetectedDevice dd) => drops.OnDeviceDetached(dd.Id);
        var detector = _detector;
        if (detector is not null) detector.Detached += OnDrop;
        // A bancada é um painel embutido na etapa ①, não uma janela solta —
        // o resultado aterra na sessão do aparelho quando o técnico grava.
        var bench = new BenchPanel(d.Label, probe, loadOn, loadOff,
            drops.Begin, drops.End);
        bench.CloseRequested += (_, _) =>
        {
            CloseInteractive();
            _busy = false;
            if (detector is not null) detector.Detached -= OnDrop;
            SyncReportButtons();
            var res = bench.Result;
            if (!bench.SavedAndDone || res is null) return;
            if (_report is not null && !DeviceIds.Same(_reportDeviceId, d.Id))
            {
                // O bench correu no aparelho d mas o relatório aberto descreve
                // outro — gravar aqui contaminava o diagnóstico desse cliente.
                NotifyUser(L10n.T("log.test.wrongdev"));
                return;
            }
            if (_report is null)
            {
                _report = new DeviceReport
                {
                    Platform = d.Kind == DeviceKind.Android ? "android" : "ios",
                    Device = { Serial = d.Id },
                };
                _reportDeviceId = d.Id;
            }
            res.UsbDrops = drops.Count;
            res.ApplyTo(_report);
            ApplyGrade();
            SyncReportButtons();
            NotifyUser(L10n.F("log.bench.saved", res.ChargeValue, res.SampleCount));
        };
        OpenInteractive(bench);
    }
}
