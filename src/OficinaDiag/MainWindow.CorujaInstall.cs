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
            var serial = target.Id.TrimEnd('!');
            var exec = new DeviceExec(_adbPath);
            var precheck = await CorujaInstallPrechecks.RunAsync(exec, serial);
            if (!TargetStillValid())
            {
                InstallScreen.ShowInstallResult("install.target.changed");
                return;
            }
            if (!precheck.Ok)
            {
                InstallScreen.ShowInstallResult(precheck.ErrorKey ?? "coruja.err.nodevice");
                return;
            }

            var reset = MessageBox.Show(this,
                L10n.F("install.reset.confirm", target.Label, serial),
                L10n.T("coruja.reset.title"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (reset != MessageBoxResult.Yes) return;

            if (!TargetStillValid())
            {
                InstallScreen.ShowInstallResult("install.target.changed");
                return;
            }
            var model = report?.Device.Model;
            if (string.IsNullOrWhiteSpace(model)) model = target.Label;
            var deviceKey = RecipeDeviceKey.Compute("coruja", serial, model);
            var diagVersion = DiagVersionText();
            var claimResult = await _cloud.ClaimInstallAsync("coruja", deviceKey, diagVersion, token, voucher);
            if (!claimResult.Ok || claimResult.Claim is null)
            {
                InstallScreen.ShowInstallResult(CorujaClaimErrorKey(claimResult.ErrorCode));
                return;
            }

            var claim = claimResult.Claim;
            if (!TargetStillValid())
            {
                await AbortInstallQuietlyAsync(claim);
                InstallScreen.ShowInstallResult("install.target.changed");
                return;
            }
            var envelope = claim.License.RecipeEnvelope;
            if (envelope is null)
            {
                await AbortInstallQuietlyAsync(claim);
                InstallScreen.ShowInstallResult("coruja.err.recipe_signature");
                return;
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
                InstallScreen.ShowInstallResult("coruja.err.recipe_signature");
                return;
            }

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
            using var artifacts = new ArtifactStore();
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
            }, preset, () => new DeviceExec(_adbPath)) { Owner = this };
            if (!TargetStillValid())
            {
                await AbortInstallQuietlyAsync(claim);
                InstallScreen.ShowInstallResult("install.target.changed");
                return;
            }
            window.ShowDialog();
            if (!gate.Claimed && !gate.Completed && !gate.Aborted)
                await AbortInstallQuietlyAsync(claim);
        }
        finally
        {
            _busy = false;
        }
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
