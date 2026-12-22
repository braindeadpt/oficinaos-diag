using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using OficinaDiag.Profiles;
using OficinaDiag.Recipes;
using OficinaDiag.Recipes.Ui;

namespace OficinaDiag;

/// <summary>
/// Janela genérica de execução de receitas — a primeira peça MVVM da app.
/// Toda a lógica vive no <see cref="RecipeRunViewModel"/> (Core, testável);
/// aqui ficam só os botões por estado, o overlay de confirmação e os diálogos
/// que precisam de uma janela real.
/// </summary>
public sealed partial class RecipeRunWindow : Window, IRecipeRunUi
{
    private readonly RecipeRunViewModel _vm;
    private readonly string _auditDir;
    private readonly UserProfile _profile;
    private readonly Func<string, Task<bool>>? _supportSender;
    private bool _forceClose;
    private bool _closed;
    internal void ReleaseUnusedOrFinished()
    {
        if (_closed) return;
        _forceClose = true;
        Close();
    }

    /// <summary>
    /// A janela constrói o próprio ViewModel — é ela que implementa os diálogos
    /// (<see cref="IRecipeRunUi"/>), por isso não podia recebê-lo já feito.
    /// </summary>
    public RecipeRunWindow(
        Recipe recipe,
        RecipeEngine engine,
        RecipeRunJournal journal,
        RecipeRunRequest baseRequest,
        IReadOnlyDictionary<string, object?>? presetInputs = null,
        Func<Devices.Exec.DeviceExec>? execFactory = null,
        Maintenance.MaintenanceReport? previousMaintenance = null,
        UserProfile profile = UserProfile.Balcao,
        Func<string, Task<bool>>? supportSender = null)
    {
        InitializeComponent();
        _auditDir = Path.GetDirectoryName(journal.FilePath) ?? ".";
        _profile = profile;
        _isCoruja = recipe.Product == "coruja";
        _supportSender = supportSender;
        _vm = new RecipeRunViewModel(recipe, engine, journal, baseRequest, this, presetInputs, execFactory,
            previousMaintenance, profile);
        DataContext = _vm;

        ApplyStrings();
        UpdateButtons();
        L10n.Changed += ApplyStrings;
        _vm.PropertyChanged += Vm_PropertyChanged;
        Closed += (_, _) =>
        {
            _closed = true;
            L10n.Changed -= ApplyStrings;
            ReleaseCorujaWizard();
            _vm.PropertyChanged -= Vm_PropertyChanged;
        };

        Loaded += (_, _) =>
        {
            var wa = SystemParameters.WorkArea;
            MaxWidth = Math.Min(MaxWidth, wa.Width);
            MaxHeight = Math.Min(MaxHeight, wa.Height);
            MinWidth = Math.Min(MinWidth, MaxWidth);
            MinHeight = Math.Min(MinHeight, MaxHeight);
            if (Width > wa.Width) Width = wa.Width;
            if (Height > wa.Height) Height = wa.Height;
            _ = _vm.InitializeAsync();
        };

        // Só se intercepta o fecho a meio da execução — fora isso a janela
        // fecha direto. A confirmação NÃO pode correr dentro do evento: o
        // MessageBox é síncrono e bloqueava o Closing a meio, deixando a janela
        // no estado «a fechar» durante toda a espera — o Close depois da
        // resposta era reentrante e explodia (InvalidOperationException).
        Closing += (_, e) =>
        {
            if (_forceClose || _vm.State != Recipes.Ui.RecipeRunViewState.Running) return;
            e.Cancel = true;
            if (!_confirmandoFecho) _ = FecharAposConfirmacaoAsync();
        };
    }

    private bool _confirmandoFecho;
    private TaskCompletionSource<bool>? _embeddedCompletion;
    private FrameworkElement? _embeddedHost;
    private Func<bool>? _embeddedTargetValid;
    internal void RestoreEmbedded(Action<FrameworkElement> show) => show(_embeddedHost ?? throw new InvalidOperationException());

    /// <summary>Apresenta a árvore existente no separador sem abrir uma janela.</summary>
    internal Task ShowEmbeddedAsync(Action<FrameworkElement> show, Func<bool>? targetValid = null)
    {
        if (_embeddedCompletion is not null) throw new InvalidOperationException("Fluxo já apresentado.");
        _embeddedTargetValid = targetValid;
        _embeddedCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var content = Content as FrameworkElement ?? throw new InvalidOperationException("Conteúdo em falta.");
        Content = null;
        var host = new System.Windows.Controls.ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Content = content,
        };
        foreach (System.Collections.DictionaryEntry entry in Resources)
            host.Resources[entry.Key] = entry.Value;
        host.DataContext = _vm;
        _embeddedHost = host;
        InitializeCorujaWizard();
        host.PreviewKeyDown += EmbeddedKeyDown;
        show(host);
        _ = InitializeEmbeddedAsync(); // Propaga também as falhas de inicialização ao dono.
        return _embeddedCompletion.Task;
    }

    private async void EmbeddedKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape)
        {
            e.Handled = true;
            if (_vm.PendingConfirmation is not null) _vm.ResolveConfirmation(false);
            else await RequestEmbeddedCloseAsync();
        }
        else if (e.Key == System.Windows.Input.Key.Enter
                 && (e.OriginalSource is TextBox { AcceptsReturn: false } || e.OriginalSource is PasswordBox)
                 && PrimaryBtn.IsEnabled && PrimaryBtn.Visibility == Visibility.Visible
                 && _vm.PendingConfirmation is null)
        {
            e.Handled = true;
            PrimaryBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }
    }

    private async Task InitializeEmbeddedAsync()
    {
        try { await _vm.InitializeAsync(); }
        catch (Exception ex)
        {
            FailEmbedded(ex);
            return;
        }
        if (!_corujaWizard) return;
        // O pedido de fecho e a continuação são serializados pelo Dispatcher.
        if (_corujaClosePending) { FinishOrClose(); return; }
        _corujaReady = true;
        if (_vm.State == RecipeRunViewState.ResumeOffer) SetCorujaPhase(4);
        UpdateCorujaVisibility();
        UpdateButtons();
    }

    private void FinishOrClose()
    {
        if (_embeddedCompletion is null) { Close(); return; }
        var completion = _embeddedCompletion;
        if (completion.Task.IsCompleted) return;
        _forceClose = true;
        if (_embeddedHost is not null) _embeddedHost.PreviewKeyDown -= EmbeddedKeyDown;
        Close();
        completion.TrySetResult(true);
    }

    private void FailEmbedded(Exception ex)
    {
        if (_corujaClosePending) FinishOrClose();
        else _embeddedCompletion?.TrySetException(ex);
    }

    internal async Task<bool> RequestEmbeddedCloseAsync()
    {
        if (_embeddedCompletion is null || _embeddedCompletion.Task.IsCompleted) return true;
        if (_corujaWizard && (!_corujaReady || _corujaAdvancing))
        {
            _corujaClosePending = true;
            return true;
        }
        if (!await _vm.ConfirmCloseAsync()) return false;
        if (_vm.IsRunning) _corujaClosePending = true;
        else FinishOrClose();
        return true;
    }

    /// <summary>Fora do evento Closing (o Yield garante-o) pergunta-se ao operador;
    /// o Close depois do Sim já encontra a janela fora do estado «a fechar».</summary>
    private async Task FecharAposConfirmacaoAsync()
    {
        _confirmandoFecho = true;
        try
        {
            await Task.Yield();
            if (await _vm.ConfirmCloseAsync())
            {
                _forceClose = true;
                FinishOrClose();
            }
        }
        finally
        {
            _confirmandoFecho = false;
        }
    }

    /// <summary>O resultado da execução — o hospedeiro lê-o depois do fecho.</summary>
    public RecipeRunResult? Result => _vm.Result;

    /// <summary>O ViewModel — o UiShots e os testes de integração conduzem a janela por aqui.</summary>
    public RecipeRunViewModel ViewModel => _vm;

    /// <summary>Verdade quando a execução terminada foi totalmente desfeita na janela.</summary>
    public bool WasReverted => _vm.WasReverted;

    private void ApplyStrings()
    {
        Title = _vm.Title;
        if (_corujaWizard) { ApplyCorujaStrings(); SetCorujaPhase(_corujaPhase); }
        LogBtn.Content = L10n.Btn("recipe.viewlog");
        CancelBtn.Content = L10n.Btn("recipe.confirm.no");
        ConfirmNoBtn.Content = L10n.Btn("recipe.confirm.no");
        UpdateButtons();
    }

    private void Vm_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RecipeRunViewModel.State)
            or nameof(RecipeRunViewModel.CanStart) or nameof(RecipeRunViewModel.CanRevert)
            or nameof(RecipeRunViewModel.CanRetryFailure) or nameof(RecipeRunViewModel.HasEndError)
            or nameof(RecipeRunViewModel.StopText))
            UpdateButtons();
        if (_corujaWizard && e.PropertyName == nameof(RecipeRunViewModel.FamilySetupCode)) UpdateCorujaButtons();
        if (_corujaWizard && e.PropertyName == nameof(RecipeRunViewModel.State))
        {
            if (_corujaClosePending && _vm.IsEnd) { FinishOrClose(); return; }
            if (_vm.State == RecipeRunViewState.ResumeOffer) SetCorujaPhase(4);
            UpdateCorujaVisibility();
        }
        if (e.PropertyName == nameof(RecipeRunViewModel.PendingConfirmation))
            UpdateConfirmOverlay();
    }

    /// <summary>Os botões certos para cada estado — o XAML não os esconde sozinho.</summary>
    private void UpdateButtons()
    {
        void Set(Button btn, bool visible, string? textKey = null, bool enabled = true)
        {
            btn.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible || textKey is null) return;
            btn.Content = L10n.Btn(textKey);
            btn.IsEnabled = enabled;
        }

        LogBtn.Visibility = _vm.IsEnd && _vm.ShowTechnicalDetails ? Visibility.Visible : Visibility.Collapsed;
        RetryBtn.Visibility = _vm.IsEnd && _vm.CanRetryFailure ? Visibility.Visible : Visibility.Collapsed;
        if (RetryBtn.Visibility == Visibility.Visible) RetryBtn.Content = L10n.Btn("recipe.retry");
        var showSupport = _vm.IsEnd && _vm.HasEndError && _supportSender is not null;
        SupportBtn.Visibility = showSupport ? Visibility.Visible : Visibility.Collapsed;
        if (showSupport) SupportBtn.Content = L10n.Btn("recipe.support");
        switch (_vm.State)
        {
            case RecipeRunViewState.Inputs:
                Set(PrimaryBtn, true, "recipe.continue");
                Set(SecondaryBtn, false);
                Set(CancelBtn, true, "recipe.confirm.no");
                break;
            case RecipeRunViewState.Plan:
                Set(PrimaryBtn, true, "recipe.start", _vm.CanStart);
                Set(SecondaryBtn, false);
                Set(CancelBtn, true, "recipe.confirm.no");
                break;
            case RecipeRunViewState.Running:
                PrimaryBtn.Visibility = Visibility.Visible;
                PrimaryBtn.Content = _vm.StopText;
                PrimaryBtn.IsEnabled = true;
                Set(SecondaryBtn, false);
                Set(CancelBtn, false);
                break;
            case RecipeRunViewState.End:
                Set(PrimaryBtn, true, "recipe.close");
                Set(SecondaryBtn, _vm.CanRevert, "recipe.revert");
                Set(CancelBtn, false);
                break;
            case RecipeRunViewState.ResumeOffer:
                Set(PrimaryBtn, true, "recipe.resume");
                Set(SecondaryBtn, true, "recipe.revert");
                Set(CancelBtn, true, "recipe.close");
                break;
        }
        UpdateCorujaButtons();
    }

    private void UpdateConfirmOverlay()
    {
        var pending = _vm.PendingConfirmation;
        ConfirmOverlay.Visibility = pending is null ? Visibility.Collapsed : Visibility.Visible;
        if (pending is null) return;
        // Destrutivo: o botão diz a ação («Desinstalar», nunca «OK»).
        ConfirmYesBtn.Content = pending.IsDestructive
            ? pending.Label
            : L10n.Btn("recipe.confirm.yes.destructive");
    }

    // ── botões ──────────────────────────────────────────────────────────

    private async void Primary_Click(object sender, RoutedEventArgs e)
    {
        if (_embeddedTargetValid is not null && !_embeddedTargetValid() && _vm.State != RecipeRunViewState.Running)
        {
            FinishOrClose();
            return;
        }
        try
        {
            if (await AdvanceCorujaAsync()) return;
            if (_corujaWizard && _vm.State == RecipeRunViewState.Plan && !_corujaPlanReady) return;
            PrimaryBtn.IsEnabled = false;
            try
            {
                switch (_vm.State)
                {
                    case RecipeRunViewState.Inputs:
                        await _vm.ContinueFromInputsAsync();
                        break;
                    case RecipeRunViewState.Plan:
                        await _vm.StartAsync();
                        break;
                    case RecipeRunViewState.Running:
                        _vm.Stop();
                        break;
                    case RecipeRunViewState.ResumeOffer:
                        await _vm.ResumeAsync();
                        break;
                    case RecipeRunViewState.End:
                        _forceClose = true;
                        FinishOrClose();
                        break;
                }
            }
            finally
            {
                UpdateButtons();
            }
        }
        catch (Exception ex) when (_embeddedCompletion is not null)
        {
            FailEmbedded(ex);
        }
    }

    private async void Secondary_Click(object sender, RoutedEventArgs e)
    {
        SecondaryBtn.IsEnabled = false;
        try
        {
            if (_vm.State is RecipeRunViewState.End or RecipeRunViewState.ResumeOffer)
                await _vm.RevertAsync();
        }
        finally
        {
            UpdateButtons();
        }
    }

    private async void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_corujaWizard && (!_corujaReady || _corujaAdvancing)) { _corujaClosePending = true; return; }
        // Em Inputs/Plano cancelar fecha direto; na retoma o «Fechar» também.
        if (await _vm.ConfirmCloseAsync())
        {
            _forceClose = true;
            FinishOrClose();
        }
    }

    private void ConfirmYes_Click(object sender, RoutedEventArgs e) => _vm.ResolveConfirmation(true);
    private void ConfirmNo_Click(object sender, RoutedEventArgs e) => _vm.ResolveConfirmation(false);

    private void SensitivePassword_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox { Tag: RecipeInputRow row } box && box.Password != row.TextValue)
            box.Password = row.TextValue;
    }

    private void SensitivePassword_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox { Tag: RecipeInputRow row } box)
            row.TextValue = box.Password;
    }

    private void MultiList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox list || list.Tag is not RecipeInputRow row) return;
        row.SelectedOptions.Clear();
        foreach (var item in list.SelectedItems.Cast<string>())
            row.SelectedOptions.Add(item);
    }

    private async void Log_Click(object sender, RoutedEventArgs e)
    {
        await ShowLogAsync();
    }

    private async Task ShowLogAsync()
    {
        var dialog = new RecipeLogDialog(_vm.BuildReadableLog(), _auditDir, _profile == UserProfile.Tecnico);
        if (_embeddedCompletion is not null && Application.Current.MainWindow is MainWindow main)
        {
            var previous = main.CorujaCloseRequest;
            try
            {
                var shown = dialog.ShowEmbeddedAsync(main.InstallScreen.ShowFlow, out var dismiss);
                main.CorujaCloseRequest = () =>
                {
                    dismiss();
                    return RequestEmbeddedCloseAsync();
                };
                await shown;
            }
            finally
            {
                if (!_embeddedCompletion.Task.IsCompleted)
                {
                    main.CorujaCloseRequest = previous;
                    RestoreEmbedded(main.InstallScreen.ShowFlow);
                }
            }
            return;
        }
        dialog.Owner = this;
        dialog.ShowDialog();
    }
    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        // A reserva da Cloud desta execução já não serve — quem hospeda a
        // janela lê RetryRequested depois do fecho e recomeça o fluxo inteiro.
        if (!_vm.CanRetryFailure) return;
        _vm.RequestRetry();
        _forceClose = true;
        FinishOrClose();
    }

    private async void Support_Click(object sender, RoutedEventArgs e)
    {
        if (_supportSender is null) return;
        SupportBtn.IsEnabled = false;
        SupportBtn.Content = L10n.T("recipe.support.sending");
        try
        {
            var context = _vm.Title + "\n" + string.Join("\n", _vm.BuildReadableLog());
            var sent = await _supportSender(context);
            SupportBtn.Content = L10n.T(sent ? "recipe.support.sent" :
                _vm.ShowTechnicalDetails ? "recipe.support.failed" : "coruja.run.supportFailed");
        }
        finally
        {
            UpdateButtons();
        }
    }

    // ── IRecipeRunUi ────────────────────────────────────────────────────

    public async Task<bool> ConfirmStopWhileRunningAsync(bool beforePointOfNoReturn)
    {
        var text = L10n.T("recipe.close.running");
        if (beforePointOfNoReturn)
            text += "\n" + L10n.T("recipe.end.cancelled");
        if (_embeddedCompletion is not null && Application.Current.MainWindow is MainWindow main)
        {
            try { return await main.ConfirmCorujaAsync(L10n.T("recipe.close.title"), text); }
            finally { RestoreEmbedded(main.InstallScreen.ShowFlow); }
        }
        var answer = MessageBox.Show(this, text, L10n.T("recipe.close.title"),
            MessageBoxButton.YesNo, MessageBoxImage.Warning);
        return answer == MessageBoxResult.Yes;
    }

    public async void OpenAuditLog()
    {
        // O «Ver registo» abre o registo legível dentro da app; a pasta só se
        // oferece ao Técnico, no próprio diálogo.
        await ShowLogAsync();
    }
}
