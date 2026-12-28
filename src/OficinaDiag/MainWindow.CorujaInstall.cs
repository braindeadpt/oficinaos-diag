using System.Net.Http;
using System.Text.Json;
using System.Windows;
using OficinaDiag.Cloud;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Install;
using OficinaDiag.Recipes;
using OficinaDiag.Recipes.Ui;

namespace OficinaDiag;

public partial class MainWindow
{
    private int _compatLookupVersion;
    private Func<Task<bool>>? _corujaCloseRequest;
    private bool _corujaDismissOnTargetChange;
    private bool _corujaFlowActive;
    private bool _corujaOwnerClosePending;

    private async Task RequestCorujaOwnerCloseAsync()
    {
        if (_corujaOwnerClosePending) return;
        _corujaOwnerClosePending = true;
        try
        {
            if (_corujaCloseRequest is not null && !await _corujaCloseRequest())
                _corujaOwnerClosePending = false;
        }
        catch (Exception ex)
        {
            _corujaOwnerClosePending = false;
            OficinaDiag.Log.AppLog.Write("coruja: pedido de fecho falhou (" + ex.GetType().Name + ")");
        }
    }

    private async Task UpdateCorujaCompatAsync(Presentation.InstallPlan plan)
    {
        var version = Interlocked.Increment(ref _compatLookupVersion);
        if (plan.Brand is null || plan.Model is null || plan.Sdk is null
            || plan.Compatibility is not (Presentation.CorujaCompatibility.Compatible or Presentation.CorujaCompatibility.UnknownVersion))
        {
            InstallScreen.ShowCompatLine(null);
            return;
        }
        try
        {
            var (ok, lookup, _) = await _cloud.GetCompatAsync("coruja", plan.Brand, plan.Model, plan.Sdk.Value);
            if (!ok || lookup is null || version != _compatLookupVersion) return;
            var text = lookup.Nivel switch
            {
                "testado_oficinaos" => L10n.T("install.compat.testado"),
                "confirmado" => L10n.F("install.compat.confirmado", lookup.ConfirmadosOk),
                "instalado" => L10n.F("install.compat.instalado", lookup.Instalados),
                _ => L10n.T("install.compat.semdados"),
            };
            if (lookup.ProblemasConhecidos.Count > 0)
            {
                var problems = lookup.ProblemasConhecidos
                    .Select(m => L10n.T("coruja.try.motive." + m) is { } translated && !translated.StartsWith("coruja.", StringComparison.Ordinal) ? translated : m)
                    .Take(3);
                text += " " + L10n.F("install.compat.problems", string.Join("; ", problems));
            }
            InstallScreen.ShowCompatLine(text);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (version == _compatLookupVersion) InstallScreen.ShowCompatLine(null);
        }
    }

    /// <summary>
    /// Fluxo antigo, sem botão: o ecrã Instalar abre a conversa com o agente.
    /// Fica até o agente estar provado num telemóvel real.
    ///
    /// Instalação real da Coruja. A Cloud reserva a licença e devolve a receita
    /// assinada; o Diag verifica a assinatura antes de executar qualquer byte
    /// do manifesto. O ponto sem retorno continua a ser o dpm da receita.
    /// </summary>
    private async Task OpenCorujaInstallAsync(string? voucher)
    {
        if (_busy) return;
        var target = _current;
        var report = _report;
        var reportId = _reportDeviceId;
        bool TargetStillValid() => target is not null && _current is not null
            && _current.Kind == Devices.DeviceKind.Android && _current.State == "ready"
            && Devices.DeviceIds.Same(target.Id, _current.Id)
            && ReferenceEquals(report, _report)
            && Devices.DeviceIds.Same(reportId, _current.Id);
        if (!TargetStillValid() || target is null)
        {
            InstallScreen.ShowInstallResult("install.target.changed");
            return;
        }
        var token = _config.GetShopToken();
        if (token is null && string.IsNullOrWhiteSpace(voucher))
        {
            InstallScreen.ShowInstallResult("coruja.err.auth");
            return;
        }
        _busy = true;
        UpdateAiButtons();
        _corujaFlowActive = true;
        var targetInvalidated = false;
        var panelMonitor = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        panelMonitor.Tick += async (_, _) =>
        {
            try
            {
                if (!_corujaDismissOnTargetChange || TargetStillValid()) return;
                targetInvalidated = true;
                _corujaDismissOnTargetChange = false;
                if (_corujaCloseRequest is not null) await _corujaCloseRequest();
            }
            catch (Exception ex) { OficinaDiag.Log.AppLog.Write("coruja: fecho do painel: " + ex.Message); }
        };
        var navEnabled = RedesignNav.IsEnabled;
        var headerEnabled = RedesignHeader.IsEnabled;
        var sessionEnabled = SessionBar.IsEnabled;
        var selectorEnabled = DeviceSelector.IsEnabled;
        RedesignNav.IsEnabled = false;
        RedesignHeader.IsEnabled = false;
        SessionBar.IsEnabled = false;
        DeviceSelector.IsEnabled = false;
        try
        {
            panelMonitor.Start();
            // «Tentar outra vez» recomeça o fluxo inteiro — a reserva anterior
            // já foi abortada e não pode ser reutilizada.
            // A confirmação da reposição de fábrica pede-se UMA vez por fluxo:
            // num erro de rede ou de catálogo (que não alterou o aparelho),
            // reconfirmar em cada repetição era ruído e treinava o operador a
            // aceitar por hábito um passo destrutivo. O alvo não pode mudar a
            // meio — o TargetStillValid aborta nesse caso.
            var resetConfirmed = false;
            async Task<bool> ConfirmFactoryResetOnceAsync()
            {
                if (resetConfirmed) return true;
                var confirmSerial = target.Id.TrimEnd('!');
                if (!await ConfirmCorujaResetAsync(L10n.F("install.reset.confirm", target.Label, confirmSerial)))
                    return false;
                resetConfirmed = true;
                return true;
            }
            while (!_corujaOwnerClosePending && await TryRunCorujaInstallOnceAsync(target, voucher, token, TargetStillValid, ConfirmFactoryResetOnceAsync))
            {
            }
        }
        catch (Exception ex)
        {
            OficinaDiag.Log.AppLog.Write("coruja: instalação interrompida (" + ex.GetType().Name + ")");
            InstallScreen.ShowInstallResult(TargetStillValid() ? "recipe.end.failed.simple" : "install.target.changed");
        }
        finally
        {
            panelMonitor.Stop();
            InstallScreen.HideFlow();
            _corujaDismissOnTargetChange = false;
            if (targetInvalidated) InstallScreen.ShowInstallResult("install.target.changed");
            _corujaFlowActive = false;
            RedesignNav.IsEnabled = navEnabled;
            RedesignHeader.IsEnabled = headerEnabled;
            SessionBar.IsEnabled = sessionEnabled;
            DeviceSelector.IsEnabled = selectorEnabled;
            _corujaCloseRequest = null;
            _busy = false;
            UpdateAiButtons();
            if (_corujaOwnerClosePending)
            {
                _corujaOwnerClosePending = false;
                _ = Dispatcher.BeginInvoke(new Action(Close));
            }
        }
    }

    /// <summary>
    /// Uma tentativa completa de instalação. Devolve verdade quando o operador
    /// pediu «Tentar outra vez» no diálogo de erro — qualquer reserva feita à
    /// Cloud é abortada antes de o diálogo abrir, por isso a repetição começa
    /// do zero em segurança.
    /// </summary>
    private async Task<bool> TryRunCorujaInstallOnceAsync(
        Devices.DetectedDevice target,
        string? voucher,
        string? token,
        Func<bool> targetStillValid,
        Func<Task<bool>> confirmFactoryReset)
    {
        var serial = target.Id.TrimEnd('!');
        var exec = new DeviceExec(_adbPath);
        var precheck = await CorujaInstallPrechecks.RunAsync(exec, serial);
        if (_corujaOwnerClosePending) return false;
        if (!targetStillValid())
        {
            InstallScreen.ShowInstallResult("install.target.changed");
            return false;
        }
        if (!precheck.Ok)
            return await ShowInstallErrorAsync(precheck.ErrorKey ?? "coruja.err.nodevice",
                precheck.Detail, allowRetry: true, target);

        if (!await confirmFactoryReset() || _corujaOwnerClosePending) return false;

        if (!targetStillValid())
        {
            InstallScreen.ShowInstallResult("install.target.changed");
            return false;
        }
        var model = _report?.Device.Model;
        if (string.IsNullOrWhiteSpace(model)) model = target.Label;
        var deviceKey = RecipeDeviceKey.Compute("coruja", serial, model);
        var diagVersion = DiagVersionText();
        InstallScreen.ShowInstallResult("install.preparing");
        var claimResult = await _cloud.ClaimInstallAsync("coruja", deviceKey, diagVersion, token, voucher);
        if (!claimResult.Ok || claimResult.Claim is null)
        {
            var retryable = claimResult.ErrorCode is "network" or "device_busy";
            return await ShowInstallErrorAsync(CorujaClaimErrorKey(claimResult.ErrorCode),
                claimResult.Message, allowRetry: retryable, target);
        }

        var claim = claimResult.Claim;
        PreclaimedLicenseGate? gate = null;
        var abortAttempted = false;
        async Task AbortUnclaimedOnceAsync()
        {
            if (abortAttempted || gate is { Claimed: true } or { Completed: true } or { Aborted: true }) return;
            abortAttempted = true;
            await AbortInstallQuietlyAsync(claim);
        }

        try
        {
            if (_corujaOwnerClosePending) return false;
            if (!targetStillValid())
            {
                await AbortUnclaimedOnceAsync();
                InstallScreen.ShowInstallResult("install.target.changed");
                return false;
            }
            var envelope = claim.License.RecipeEnvelope;
            if (envelope is null)
            {
                await AbortUnclaimedOnceAsync();
                return await ShowInstallErrorAsync("install.catalog.recipe",
                    "o claim não trouxe envelope de receita", allowRetry: false, target);
            }

            Recipe recipe;
            try
            {
                var envelopeJson = JsonSerializer.Serialize(new
                {
                    keyId = envelope.KeyId,
                    manifest = envelope.Manifest,
                    sig = envelope.Sig,
                });
                recipe = SignedRecipeLoader.LoadSigned(envelopeJson, expectedProduct: "coruja");
                if (recipe.Id != "coruja.android")
                    throw new RecipeSignatureException("product-mismatch", "receita inesperada");
            }
            catch (Exception ex) when (ex is RecipeSignatureException or RecipeValidationException)
            {
                await AbortUnclaimedOnceAsync();
                return await ShowInstallErrorAsync("install.catalog.recipe",
                    ex.Message, allowRetry: false, target);
            }

            // Pré-verificação do catálogo ANTES de o plano abrir: a receita tem de
            // referenciar só artefactos entregues no claim e cada entrada passa a
            // mesma validação estática do ArtifactStore (https, sha256, certificado).
            // Se faltar algo, o estado é «indisponível» com motivo simples — o plano
            // não abre e a reserva é abortada.
            using var artifacts = new ArtifactStore();
            var catalog = InstallCatalogPreflightChecker.Validate(recipe, claim.License);
            if (!catalog.Ok)
            {
                await AbortUnclaimedOnceAsync();
                return await ShowInstallErrorAsync(catalog.MessageKey ?? "install.catalog.recipe",
                    catalog.TechnicalDetail, allowRetry: false, target);
            }

            // «APK disponível» prova-se a descarregar: os bytes entram na cache do
            // ArtifactStore (validados por SHA-256 + certificado) e o passo de
            // instalação reutiliza-os — a falha de rede ou de integridade acontece
            // aqui, antes de qualquer compromisso, e não a meio da execução.
            InstallScreen.ShowInstallResult("install.downloading");
            foreach (var artifactId in InstallCatalogPreflightChecker.RequiredArtifactIds(recipe))
            {
                var entry = claim.License.Artifacts.FirstOrDefault(a => a.Id == artifactId);
                if (entry is null) continue; // já validado acima — não acontece
                try
                {
                    await artifacts.ResolveAsync(entry);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    await AbortUnclaimedOnceAsync();
                    // A mensagem nem sempre denuncia a rede (HttpRequestException
                    // localizada, SocketException embrulhada): o tipo da exceção
                    // manda. Um corte de rede transitório tem de oferecer «Tentar
                    // outra vez» — classificá-lo como catálogo inválido mandava o
                    // operador ao suporte por um problema que uma nova tentativa
                    // resolve.
                    var isNetwork = RecipeRunViewModel.CorujaSimpleErrorKey(ex.Message) == "recipe.error.network"
                        || ex is HttpRequestException or System.Net.Sockets.SocketException
                        || ex.InnerException is System.Net.Sockets.SocketException;
                    var simpleKey = isNetwork ? "recipe.error.network" : "install.catalog.artifactinvalid";
                    return await ShowInstallErrorAsync(simpleKey,
                        artifactId + ": " + ex.Message,
                        allowRetry: isNetwork, target);
                }
            }
            if (_corujaOwnerClosePending) return false;
            InstallScreen.HideInstallResult();

            RecipeRunWindow? window = null;
            async Task<CorujaCompletionPayload> CollectCompletion(CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                if (window is null) throw new InvalidOperationException("janela de execução em falta");
                // A versão reportada é a que ficou mesmo no aparelho; a do
                // catálogo fica só no registo local (a Cloud é estrita e não
                // aceita campos extra no corpo do complete).
                string? deviceVersion = null;
                try
                {
                    var dump = await exec.ExecuteAsync(serial,
                        AdbCommands.DumpsysPackage("pt.oficinaos.coruja"), 10000, ct);
                    deviceVersion = CorujaCompletionBuilder.ParseVersionName(dump.Output);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    deviceVersion = null;
                }
                var resolution = CorujaCompletionBuilder.ResolveInstalledVersion(
                    deviceVersion, claim.License.Artifacts);
                if (resolution.UsedCatalogFallback)
                    OficinaDiag.Log.AppLog.Write($"coruja: versionName ilegível no aparelho — complete usa a versão do catálogo {resolution.CatalogVersion}");
                else
                    OficinaDiag.Log.AppLog.Write($"coruja: versão no aparelho {resolution.VersionToReport} (catálogo {resolution.CatalogVersion})");
                return await Dispatcher.InvokeAsync(async () =>
                {
                    var dialog = new CorujaTryNowDialog();
                    Task<bool> shown;
                    try
                    {
                        shown = dialog.ShowEmbeddedAsync(InstallScreen.ShowFlow);
                        _corujaCloseRequest = CorujaTryNowCloseRequest(dialog, window, shown);
                        await shown;
                    }
                    finally
                    {
                        _corujaCloseRequest = window.RequestEmbeddedCloseAsync;
                        window.RestoreEmbedded(InstallScreen.ShowFlow);
                    }
                    return CollectCorujaCompletion(window, dialog, claim, precheck, diagVersion, resolution);
                }).Task.Unwrap();
            }

            async Task CompleteCloud(CorujaCompletionPayload payload, CancellationToken ct)
            {
                var result = await _cloud.CompleteInstallAsync(
                    claim.License.InstallId ?? "", payload.InstalledVersion, payload.Compat,
                    claim.ShopToken, claim.Voucher, ct);
                if (!result.Ok)
                    throw new InvalidOperationException(L10n.T("coruja.err.complete"));
            }

            async Task AbortCloud(CancellationToken ct) =>
                await _cloud.AbortInstallAsync(claim.License.InstallId ?? "", claim.ShopToken, claim.Voucher, ct);

            gate = new PreclaimedLicenseGate(claim.License, CollectCompletion, CompleteCloud, AbortCloud,
                recipe, deviceKey);
            var journal = new RecipeRunJournal();
            var engine = new RecipeEngine(exec, licenseGate: gate, journal: journal);
            var preset = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["owner_created_estimate"] = precheck.OwnerAlreadyActive ? "false" : "true",
                ["modelo_aparelho"] = model,
                ["sdk31plus"] = precheck.Sdk >= 31,
            };
            window = new RecipeRunWindow(recipe, engine, journal, new RecipeRunRequest
            {
                TargetSerial = serial,
                Model = model,
                Platform = RecipePlatform.Android,
                ArtifactResolver = artifacts,
            }, preset, () => new DeviceExec(_adbPath),
                profile: _profile,
                supportSender: context => SendSupportLogAsync(context));
            if (!targetStillValid())
            {
                window.ReleaseUnusedOrFinished();
                await AbortUnclaimedOnceAsync();
                InstallScreen.ShowInstallResult("install.target.changed");
                return false;
            }
            _corujaCloseRequest = window.RequestEmbeddedCloseAsync;
            var targetMonitor = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            targetMonitor.Tick += async (_, _) =>
            {
                try
                {
                    if (targetStillValid()) return;
                    // Durante a execução a receita conserva a responsabilidade pela
                    // paragem e limpeza. Uma reenumeração pode ser parte da instalação.
                    if (window.ViewModel.State == RecipeRunViewState.Running) return;
                    targetMonitor.Stop();
                    await window.RequestEmbeddedCloseAsync();
                }
                catch (Exception ex) { OficinaDiag.Log.AppLog.Write("coruja: fecho da receita: " + ex.Message); }
            };
            try
            {
                targetMonitor.Start();
                await window.ShowEmbeddedAsync(InstallScreen.ShowFlow, targetStillValid);
            }
            finally
            {
                targetMonitor.Stop();
                try { window.ReleaseUnusedOrFinished(); }
                finally
                {
                    _corujaCloseRequest = null;
                    InstallScreen.HideFlow();
                }
            }
            if (window.ViewModel.EndErrorDetail is { } failure)
            {
                var failed = window.ViewModel.StepRows.FirstOrDefault(row => row.Status == RecipeStepRunStatus.Failed);
                ReportProblem("install", "Instalação: " + (failed?.LabelKey ?? "falha inesperada"), failure, "coruja");
            }
            if (gate.Completed && window.FamilyConnectionSucceeded && targetStillValid())
                InstallScreen.SetFamilyLinked(true);
            if (!targetStillValid() && !gate.Claimed && !gate.Completed)
                InstallScreen.ShowInstallResult("install.target.changed");
            if (!gate.Claimed && !gate.Completed && !gate.Aborted)
                await AbortUnclaimedOnceAsync();
            // «Tentar outra vez» no fim de uma falha: a execução anterior está
            // fechada e a reserva tratada — o loop recomeça com claim novo.
            return window.ViewModel.RetryRequested;
        }
        finally
        {
            await AbortUnclaimedOnceAsync();
        }
    }

    /// <summary>Erro da instalação antes de o plano abrir — mensagem simples,
    /// detalhe técnico atrás do «Ver o que falhou» e as três ações.</summary>
    private async Task<bool> ShowInstallErrorAsync(
        string messageKey, string? technicalDetail, bool allowRetry, Devices.DetectedDevice target)
    {
        if (_corujaOwnerClosePending) return false;
        InstallScreen.HideInstallResult();
        // Contas, códigos e falta de rede resolvem-se com a pessoa. Um ficheiro nosso que não passa é connosco.
        if (messageKey.StartsWith("install.catalog", StringComparison.Ordinal) || messageKey == "coruja.err.claim")
            ReportProblem("install", "Instalação: " + messageKey, technicalDetail, "coruja");
        var context = $"coruja install — diag {DiagVersionText()} — {target.Label}";
        var dialog = new InstallErrorDialog(
            L10n.T(messageKey), technicalDetail, allowRetry,
            ctx => SendSupportLogAsync(ctx), context);
        _corujaCloseRequest = () => { dialog.DismissEmbedded(); return Task.FromResult(true); };
        _corujaDismissOnTargetChange = true;
        try
        {
            await dialog.ShowEmbeddedAsync(InstallScreen.ShowFlow);
            return dialog.RetryRequested;
        }
        finally
        {
            _corujaDismissOnTargetChange = false;
            _corujaCloseRequest = null;
            InstallScreen.HideFlow();
        }
    }

    private static Func<Task<bool>> CorujaTryNowCloseRequest(
        CorujaTryNowDialog dialog, RecipeRunWindow window, Task<bool> shown) =>
        async () =>
        {
            dialog.DismissEmbedded();
            await shown;
            return await window.RequestEmbeddedCloseAsync();
        };

    private CorujaCompletionPayload CollectCorujaCompletion(
        RecipeRunWindow window,
        CorujaTryNowDialog dialog,
        CorujaInstallClaim claim,
        CorujaInstallPrecheck precheck,
        string diagVersion,
        CorujaInstalledVersionResolution versionResolution)
    {

        var answers = dialog.Answers();
        var verifications = CorujaCompletionBuilder.AutomaticVerifications(
            window.ViewModel.StepRows.Select(row => (row.LabelKey, row.Status)));
        var installedVersion = versionResolution.VersionToReport;
        var brand = (_report?.Device.Brand ?? "").Trim().ToLowerInvariant();
        var model = (_report?.Device.Model ?? window.ViewModel.DeviceLine ?? "").Trim();
        var marketing = _report?.Device.MarketingName;
        var compat = CorujaCompat.BuildPayload(
            string.IsNullOrWhiteSpace(brand) ? "desconhecido" : brand,
            string.IsNullOrWhiteSpace(model) ? "desconhecido" : model,
            marketing,
            precheck.Sdk ?? 28,
            installedVersion,
            diagVersion,
            null,
            verifications,
            answers);
        return new CorujaCompletionPayload(installedVersion, compat);
    }

    private async Task AbortInstallQuietlyAsync(CorujaInstallClaim claim)
    {
        try
        {
            await _cloud.AbortInstallAsync(claim.License.InstallId ?? "", claim.ShopToken, claim.Voucher);
        }
        catch { }
    }

    private static string CorujaClaimErrorKey(string? code) => code switch
    {
        "device_busy" => "coruja.err.device_busy",
        "diag_too_old" => "coruja.err.diag_too_old",
        "no_credits" => "coruja.err.no_credits",
        "product_unavailable" => "coruja.err.product_unavailable",
        "voucher_invalid" or "voucher_expired" or "voucher_used" or "voucher_limit" => "coruja.err." + code,
        "voucher_conflict" => "coruja.err.voucher",
        "rate_limited" => "coruja.err.rate_limited",
        "network" => "coruja.err.network",
        "UNAUTHORIZED" => "coruja.err.auth",
        null => "coruja.err.claim",
        _ => "coruja.err.claim",
    };

    private static string DiagVersionText()
    {
        var version = typeof(MainWindow).Assembly.GetName().Version;
        return version?.ToString(3) ?? "0.0.0";
    }
}
