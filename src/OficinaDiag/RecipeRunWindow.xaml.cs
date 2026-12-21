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
            L10n.Changed -= ApplyStrings;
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
                Close();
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

        LogBtn.Visibility = _vm.IsEnd ? Visibility.Visible : Visibility.Collapsed;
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
                    Close();
                    break;
            }
        }
        finally
        {
            UpdateButtons();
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
        // Em Inputs/Plano cancelar fecha direto; na retoma o «Fechar» também.
        if (await _vm.ConfirmCloseAsync())
        {
            _forceClose = true;
            Close();
        }
    }

    private void ConfirmYes_Click(object sender, RoutedEventArgs e) => _vm.ResolveConfirmation(true);
    private void ConfirmNo_Click(object sender, RoutedEventArgs e) => _vm.ResolveConfirmation(false);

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

    private void Log_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new RecipeLogDialog(_vm.BuildReadableLog(), _auditDir, _profile == UserProfile.Tecnico)
        { Owner = this };
        dialog.ShowDialog();
    }

    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        // A reserva da Cloud desta execução já não serve — quem hospeda a
        // janela lê RetryRequested depois do fecho e recomeça o fluxo inteiro.
        _vm.RequestRetry();
        _forceClose = true;
        Close();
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
            SupportBtn.Content = L10n.T(sent ? "recipe.support.sent" : "recipe.support.failed");
        }
        finally
        {
            UpdateButtons();
        }
    }

    // ── IRecipeRunUi ────────────────────────────────────────────────────

    public Task<bool> ConfirmStopWhileRunningAsync(bool beforePointOfNoReturn)
    {
        var text = L10n.T("recipe.close.running");
        if (beforePointOfNoReturn)
            text += "\n" + L10n.T("recipe.end.cancelled");
        var answer = MessageBox.Show(this, text, L10n.T("recipe.close.title"),
            MessageBoxButton.YesNo, MessageBoxImage.Warning);
        return Task.FromResult(answer == MessageBoxResult.Yes);
    }

    public void OpenAuditLog()
    {
        // O «Ver registo» abre o registo legível dentro da app; a pasta só se
        // oferece ao Técnico, no próprio diálogo.
        var dialog = new RecipeLogDialog(_vm.BuildReadableLog(), _auditDir, _profile == UserProfile.Tecnico)
        { Owner = this };
        dialog.ShowDialog();
    }
}
