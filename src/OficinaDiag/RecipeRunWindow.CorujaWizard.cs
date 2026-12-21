using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using OficinaDiag.Profiles;
using OficinaDiag.Recipes;
using OficinaDiag.Recipes.Ui;

namespace OficinaDiag;

public sealed partial class RecipeRunWindow
{
    private bool _isCoruja;
    private bool _corujaWizard;
    private bool _corujaReady;
    private bool _corujaAdvancing;
    private bool _corujaPlanReady;
    private bool _corujaClosePending;
    private int _corujaPhase = 1;
    private ListCollectionView? _corujaInputs;
    internal bool FamilyConnectionSucceeded => HasValidatedCorujaFamilyCode &&
        _vm.StepRows.Any(row => row.LabelKey == "coruja.step.cloud" && row.Status == RecipeStepRunStatus.Ok);

    private void FamilyCode_Changed(object sender, RoutedEventArgs e)
    {
        if (_vm is not null) _vm.FamilySetupCode = FamilyCodeBox.Password;
    }
    internal bool HasValidatedCorujaFamilyCode => _vm.UsesFamilySetupCode
        && _vm.InputRows.Any(r => r.Input.LabelKey == "coruja.input.cloud.enabled" && r.BoolValue)
        && OficinaDiag.Install.CorujaFamilySetupCode.TryParse(_vm.FamilySetupCode, out _);

    private void ApplyCorujaStrings()
    {
        CorujaIntroTitle.Text = L10n.T("ux6.intro.title");
        CorujaIntroBody.Text = L10n.T("ux6.intro.body");
        CorujaIntroHint.Text = L10n.T("ux6.intro.hint");
        CorujaOffline.Text = L10n.T("ux6.offline");
        CorujaPlan.Text = L10n.T("ux6.plan");
        FamilyCodeValidation.Text = L10n.T("coruja.input.cloud.setupcode.invalid");
    }

    private static bool IsFamilyInput(RecipeInputRow row) =>
        row.Input.LabelKey?.StartsWith("coruja.input.cloud.", StringComparison.Ordinal) == true;

    private void InitializeCorujaWizard()
    {
        if (!_isCoruja || _corujaWizard) return;
        _corujaWizard = true;
        ApplyCorujaStrings();
        RecipeTitle.FontSize = 23;
        RecipeTitle.FontWeight = FontWeights.Bold;
        RecipeDevice.Text = _vm.DeviceLine.Replace(" — ", "   ");
        RecipeDevice.FontSize = 13;
        RecipeSummary.FontSize = EstimatedLineText.FontSize = 14;
        BindingOperations.ClearBinding(InputsPanel, VisibilityProperty);
        _corujaInputs = new ListCollectionView(_vm.InputRows);
        _corujaInputs.Filter = item => item is RecipeInputRow row
            && (_corujaPhase == 2 ? !IsFamilyInput(row) : _corujaPhase == 3 && IsFamilyInput(row)
                && (row.Input.LabelKey == "coruja.input.cloud.enabled"
                    || _vm.InputRows.FirstOrDefault(r => r.Input.LabelKey == "coruja.input.cloud.enabled")?.BoolValue == true));
        RecipeInputs.ItemsSource = _corujaInputs;
        foreach (var row in _vm.InputRows.Where(IsFamilyInput))
            row.PropertyChanged += FamilyInputChanged;
        _vm.StepRows.CollectionChanged += CorujaStepsChanged;
        foreach (var row in _vm.StepRows) row.PropertyChanged += CorujaStepChanged;
        SetCorujaPhase(1);
    }

    private void FamilyInputChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RecipeInputRow.BoolValue))
        {
            if (sender is RecipeInputRow { BoolValue: false } row && row.Input.LabelKey == "coruja.input.cloud.enabled")
                FamilyCodeBox.Clear();
            _corujaInputs?.Refresh();
            UpdateCorujaVisibility();
            UpdateCorujaButtons();
        }
    }

    private void CorujaStepsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
            foreach (RecipeStepRow row in e.OldItems) row.PropertyChanged -= CorujaStepChanged;
        if (e.NewItems is not null)
            foreach (RecipeStepRow row in e.NewItems) row.PropertyChanged += CorujaStepChanged;
        UpdateCorujaProgress();
    }

    private void CorujaStepChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RecipeStepRow.Status)) UpdateCorujaProgress();
    }

    private void UpdateCorujaProgress()
    {
        if (!_corujaWizard) return;
        CorujaProgress.Text = _vm.StepRows.FirstOrDefault(row => row.IsRunning)?.Label ?? "";
    }

    /// <summary>Altera apenas a apresentação da fase. A receita mantém as suas verificações.</summary>
    internal void SetCorujaPhase(int phase)
    {
        if (phase is < 1 or > 4) throw new ArgumentOutOfRangeException(nameof(phase));
        if (!_corujaWizard)
        {
            InitializeCorujaWizard();
            if (!_corujaWizard) return;
        }
        _corujaPhase = phase;
        _corujaInputs?.Refresh();
        CorujaSteps.Children.Clear();
        for (var index = 1; index <= 4; index++)
        {
            var active = index == phase;
            var done = index < phase;
            var circle = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13),
                Child = new TextBlock
                {
                    Text = done ? "✓" : index.ToString(), FontSize = 13, FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0)
                }
            };
            circle.SetResourceReference(Border.BackgroundProperty, active ? "AccentBrush" : "PanelBrush");
            ((TextBlock)circle.Child).SetResourceReference(TextBlock.ForegroundProperty, active ? "OnAccentBrush" : "FgBrush");
            var label = new TextBlock
            {
                Text = L10n.T(index switch { 1 => "ux6.phase1", 2 => "ux6.phase2", 3 => "ux6.phase3", _ => "ux6.phase4" }), FontSize = 13, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(7, 0, 3, 0)
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, active ? "FgBrush" : "DimBrush");
            var item = new DockPanel { Margin = new Thickness(0, 4, 4, 4) };
            item.Children.Add(circle);
            item.Children.Add(label);
            CorujaSteps.Children.Add(item);
        }
        UpdateCorujaVisibility();
        UpdateButtons();
    }

    private void UpdateCorujaVisibility()
    {
        if (!_corujaWizard) return;
        static Visibility V(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
        var state = _vm.State;
        var editing = _corujaPhase < 4 && state is RecipeRunViewState.Inputs or RecipeRunViewState.Plan;
        var family = _vm.InputRows.FirstOrDefault(r => r.Input.LabelKey == "coruja.input.cloud.enabled");
        var connected = family?.BoolValue == true;
        InputsPanel.Visibility = V(editing);
        CorujaSteps.Visibility = V(state is not (RecipeRunViewState.End or RecipeRunViewState.ResumeOffer));
        CorujaIntro.Visibility = V(editing && _corujaPhase == 1);
        RecipeInputs.Visibility = V(editing && _corujaPhase is 2 or 3);
        FamilyCodePanel.Visibility = V(editing && _corujaPhase == 3 && connected && _vm.UsesFamilySetupCode);
        CorujaOffline.Visibility = V(editing && _corujaPhase == 3 && !connected);
        InputsHintText.Visibility = Visibility.Collapsed;
        RecipeTitle.Text = _corujaPhase switch
        {
            2 => L10n.T("ux6.phase2"),
            3 => L10n.T("ux6.phase3"),
            _ => _vm.Title,
        };
        RecipeSummary.Visibility = V(_corujaPhase == 4);
        EstimatedLineText.Visibility = V(_corujaPhase == 4);
        CorujaPlan.Visibility = V(_corujaPhase == 4 && state == RecipeRunViewState.Plan);
        StepsDetail.Visibility = V(_corujaPhase == 4 && _profile == UserProfile.Tecnico && _vm.ShowSteps);
        CorujaProgress.Visibility = V(_corujaPhase == 4 && state == RecipeRunViewState.Running);
        UpdateCorujaProgress();
    }

    private void UpdateCorujaButtons()
    {
        if (!_corujaWizard) return;
        var editing = _vm.State is RecipeRunViewState.Inputs or RecipeRunViewState.Plan;
        CorujaBackBtn.Visibility = _corujaPhase is 2 or 3 or 4 && editing ? Visibility.Visible : Visibility.Collapsed;
        CorujaBackBtn.Content = L10n.Btn("ux6.back");
        CorujaBackBtn.IsEnabled = !_corujaAdvancing;
        if (editing) CancelBtn.IsEnabled = !_corujaAdvancing;
        if (!editing) return;
        PrimaryBtn.Content = L10n.Btn(_corujaPhase == 4 ? "ux6.install" : "ux6.next");
        var familyEnabled = _vm.InputRows.Any(r => r.Input.LabelKey == "coruja.input.cloud.enabled" && r.BoolValue);
        var familyReady = _corujaPhase != 3 || !familyEnabled || !_vm.UsesFamilySetupCode || HasValidatedCorujaFamilyCode;
        FamilyCodeValidation.Visibility = !familyReady && !_vm.HasFamilySetupCodeError &&
            !string.IsNullOrWhiteSpace(_vm.FamilySetupCode) ? Visibility.Visible : Visibility.Collapsed;
        PrimaryBtn.IsEnabled = !_corujaAdvancing && _corujaReady && familyReady && (_corujaPhase != 4 || (_corujaPlanReady && _vm.CanStart));
        SecondaryBtn.Visibility = Visibility.Collapsed;
    }

    private void CorujaBack_Click(object sender, RoutedEventArgs e)
    {
        if (!_corujaWizard || _corujaAdvancing || _corujaPhase <= 1) return;
        _corujaPlanReady = false;
        SetCorujaPhase(_corujaPhase - 1);
    }

    private async Task<bool> AdvanceCorujaAsync()
    {
        if (!_corujaWizard || _corujaPhase == 4 ||
            _vm.State is not (RecipeRunViewState.Inputs or RecipeRunViewState.Plan)) return false;
        if (_corujaAdvancing || !_corujaReady) return true;
        _corujaAdvancing = true;
        UpdateButtons();
        try
        {
            if (_corujaPhase < 3) SetCorujaPhase(_corujaPhase + 1);
            else
            {
                await _vm.ContinueFromInputsAsync();
                if (_vm.State == RecipeRunViewState.Plan && !_vm.HasFamilySetupCodeError
                    && (!_vm.HasError || _vm.ErrorText == L10n.T("recipe.blocked")))
                {
                    _corujaPlanReady = true;
                    SetCorujaPhase(4);
                }
                else if (_vm.HasError && _vm.ErrorText != L10n.T("recipe.blocked") && !_vm.HasFamilySetupCodeError)
                {
                    var invalidRow = _vm.InputRows.FirstOrDefault(row =>
                        _vm.ErrorText?.EndsWith(": " + row.Id, StringComparison.Ordinal) == true ||
                        _vm.ErrorText?.Contains("{input:" + row.Id + "}", StringComparison.Ordinal) == true);
                    SetCorujaPhase(invalidRow is not null && IsFamilyInput(invalidRow) ? 3 : 2);
                }
            }
            return true;
        }
        finally
        {
            _corujaAdvancing = false;
            if (_corujaClosePending) { FinishOrClose(); }
            UpdateCorujaVisibility();
            UpdateButtons();
        }
    }

    private void ReleaseCorujaWizard()
    {
        if (!_corujaWizard) return;
        foreach (var row in _vm.InputRows.Where(IsFamilyInput)) row.PropertyChanged -= FamilyInputChanged;
        _vm.StepRows.CollectionChanged -= CorujaStepsChanged;
        foreach (var row in _vm.StepRows) row.PropertyChanged -= CorujaStepChanged;
    }
}
