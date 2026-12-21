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
        try
        {
            // «Tentar outra vez» recomeça o fluxo inteiro — a reserva anterior
            // já foi abortada e não pode ser reutilizada.
            // A confirmação da reposição de fábrica pede-se UMA vez por fluxo:
            // num erro de rede ou de catálogo (que não alterou o aparelho),
            // reconfirmar em cada repetição era ruído e treinava o operador a
            // aceitar por hábito um passo destrutivo. O alvo não pode mudar a
            // meio — o TargetStillValid aborta nesse caso.
            var resetConfirmed = false;
            bool ConfirmFactoryResetOnce()
            {
                if (resetConfirmed) return true;
                var confirmSerial = target.Id.TrimEnd('!');
                var answer = MessageBox.Show(this,
                    L10n.F("install.reset.confirm", target.Label, confirmSerial),
                    L10n.T("coruja.reset.title"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);
                if (answer != MessageBoxResult.Yes) return false;
                resetConfirmed = true;
                return true;
            }
            while (await TryRunCorujaInstallOnceAsync(target, voucher, token, TargetStillValid, ConfirmFactoryResetOnce))
            {
            }
        }
        finally
        {
            _busy = false;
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
        Func<bool> confirmFactoryReset)
    {
        var serial = target.Id.TrimEnd('!');
        var exec = new DeviceExec(_adbPath);
        var precheck = await CorujaInstallPrechecks.RunAsync(exec, serial);
        if (!targetStillValid())
        {
            InstallScreen.ShowInstallResult("install.target.changed");
            return false;
        }
        if (!precheck.Ok)
            return await ShowInstallErrorAsync(precheck.ErrorKey ?? "coruja.err.nodevice",
                precheck.Detail, allowRetry: true, target);

        if (!confirmFactoryReset()) return false;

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
        if (!targetStillValid())
        {
            await AbortInstallQuietlyAsync(claim);
            InstallScreen.ShowInstallResult("install.target.changed");
            return false;
        }
        var envelope = claim.License.RecipeEnvelope;
        if (envelope is null)
        {
            await AbortInstallQuietlyAsync(claim);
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
            await AbortInstallQuietlyAsync(claim);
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
            await AbortInstallQuietlyAsync(claim);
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
                await AbortInstallQuietlyAsync(claim);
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
            return window.Dispatcher.CheckAccess()
                ? CollectCorujaCompletion(window, claim, precheck, diagVersion, resolution)
                : window.Dispatcher.Invoke(() => CollectCorujaCompletion(window, claim, precheck, diagVersion, resolution));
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

        var gate = new PreclaimedLicenseGate(claim.License, CollectCompletion, CompleteCloud, AbortCloud,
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
            supportSender: context => SendSupportLogAsync(context)) { Owner = this };
        if (!targetStillValid())
        {
            await AbortInstallQuietlyAsync(claim);
            InstallScreen.ShowInstallResult("install.target.changed");
            return false;
        }
        window.ShowDialog();
        if (!gate.Claimed && !gate.Completed && !gate.Aborted)
            await AbortInstallQuietlyAsync(claim);
        // «Tentar outra vez» no fim de uma falha: a execução anterior está
        // fechada e a reserva tratada — o loop recomeça com claim novo.
        return window.ViewModel.RetryRequested;
    }

    /// <summary>Erro da instalação antes de o plano abrir — mensagem simples,
    /// detalhe técnico atrás do «Ver o que falhou» e as três ações.</summary>
    private async Task<bool> ShowInstallErrorAsync(
        string messageKey, string? technicalDetail, bool allowRetry, Devices.DetectedDevice target)
    {
        InstallScreen.HideInstallResult();
        var context = $"coruja install — diag {DiagVersionText()} — {target.Label}";
        var dialog = new InstallErrorDialog(
            L10n.T(messageKey), technicalDetail, allowRetry,
            ctx => SendSupportLogAsync(ctx), context)
        { Owner = this };
        await Task.Yield();
        dialog.ShowDialog();
        return dialog.RetryRequested;
    }

    private CorujaCompletionPayload CollectCorujaCompletion(
        RecipeRunWindow window,
        CorujaInstallClaim claim,
        CorujaInstallPrecheck precheck,
        string diagVersion,
        CorujaInstalledVersionResolution versionResolution)
    {
        var dialog = new CorujaTryNowDialog { Owner = window };
        dialog.ShowDialog();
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
        "voucher_invalid" or "voucher_expired" or "voucher_used" or "voucher_conflict" => "coruja.err.voucher",
        "network" => "coruja.err.network",
        null => "coruja.err.claim",
        _ => "coruja.err.claim",
    };

    private static string DiagVersionText()
    {
        var version = typeof(MainWindow).Assembly.GetName().Version;
        return version?.ToString(3) ?? "0.0.0";
    }
}
