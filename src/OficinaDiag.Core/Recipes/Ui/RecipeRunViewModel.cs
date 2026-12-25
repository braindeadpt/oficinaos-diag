using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Install;
using OficinaDiag.Maintenance;
using OficinaDiag.Profiles;
using OficinaDiag.Security;

namespace OficinaDiag.Recipes.Ui;

/// <summary>Estados da janela de execução de uma receita.</summary>
public enum RecipeRunViewState
{
    Inputs,
    Plan,
    Running,
    End,
    ResumeOffer,
}

/// <summary>Diálogos que só a janela pode mostrar — o ViewModel nunca conhece WPF.</summary>
public interface IRecipeRunUi
{
    /// <summary>Fechar a meio da execução: true = o utilizador confirma parar (e desfazer, se antes do ponto).</summary>
    Task<bool> ConfirmStopWhileRunningAsync(bool beforePointOfNoReturn);

    /// <summary>Abre a pasta do registo de auditoria.</summary>
    void OpenAuditLog();
}

/// <summary>Uma linha de input editável no estado «Inputs».</summary>
public sealed class RecipeInputRow : INotifyPropertyChanged
{
    private bool _boolValue;
    private string _textValue = "";
    private string? _error;

    public RecipeInputRow(RecipeInput input)
    {
        Input = input;
        _boolValue = input.DefaultValue == "true";
        _textValue = input.DefaultValue ?? "";
        Options = [];
    }

    /// <summary>Ids crus das escolhas, paralelos a <see cref="Options"/> — o motor compara ids, não textos.</summary>
    public List<string> ChoiceValues { get; } = [];

    public RecipeInput Input { get; }
    public string Id => Input.Id;
    public string Label => Input.LabelKey is null ? Input.Id : L10n.T(Input.LabelKey);

    public bool IsBoolean => Input.Type == RecipeInputType.Boolean;
    public bool IsSingleChoice => Input.Type == RecipeInputType.Choice && !Input.Multiple;
    public bool IsMultiChoice => Input.Type == RecipeInputType.Choice && Input.Multiple;
    public bool IsTextLike => Input.Type is RecipeInputType.Text or RecipeInputType.Number or RecipeInputType.File;
    public bool IsSensitive => Input.Sensitive;
    public bool IsNotSensitive => !Input.Sensitive;

    public bool BoolValue
    {
        get => _boolValue;
        set { _boolValue = value; OnChanged(); }
    }

    public string TextValue
    {
        get => _textValue;
        set { _textValue = value; OnChanged(); }
    }

    /// <summary>Opções de escolha — estáticas do manifesto ou lidas do aparelho (optionsFrom).</summary>
    public ObservableCollection<string> Options { get; }

    /// <summary>Seleções da escolha múltipla — a janela mantém sincronizado.</summary>
    public ObservableCollection<string> SelectedOptions { get; } = [];

    public string? Error
    {
        get => _error;
        set { _error = value; OnChanged(); }
    }

    /// <summary>Valor tipado para o pedido de execução; null quando ainda não há valor válido.</summary>
    public object? CurrentValue()
    {
        if (IsBoolean) return BoolValue;
        // Escolhas: o utilizador vê o texto localizado mas o motor compara o
        // id cru do manifesto («on», nunca «ligar»). Opções dinâmicas vêm já
        // cruas do aparelho, por isso o mapa cai no próprio texto.
        if (IsSingleChoice)
        {
            var index = Options.IndexOf(TextValue);
            if (index < 0) return null;
            return index < ChoiceValues.Count ? ChoiceValues[index] : TextValue;
        }
        if (IsMultiChoice)
            return SelectedOptions
                .Select(text => Options.IndexOf(text) is { } i && i >= 0 && i < ChoiceValues.Count
                    ? ChoiceValues[i] : text)
                .ToList();
        return string.IsNullOrWhiteSpace(TextValue) ? null : TextValue;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Uma linha de passo no plano/execução — risco, estado e se pode desfazer.</summary>
public sealed class RecipeStepRow : INotifyPropertyChanged
{
    private RecipeStepRunStatus _status = RecipeStepRunStatus.Pending;
    private string? _detail;

    public RecipeStepRow(int displayIndex, string label, string? item, DeviceRisk risk, bool canUndo,
        string? actionId = null, string? labelKey = null)
    {
        DisplayIndex = displayIndex;
        Label = label;
        Item = item;
        Risk = risk;
        CanUndo = canUndo;
        ActionId = actionId;
        LabelKey = labelKey;
    }

    public int DisplayIndex { get; }

    /// <summary>Número para pessoas: o primeiro passo é o 1.</summary>
    public int DisplayNumber => DisplayIndex + 1;

    public string Label { get; }
    public string? ActionId { get; }
    public string? LabelKey { get; }
    public string? Item { get; }
    public DeviceRisk Risk { get; }
    public bool CanUndo { get; }

    public bool IsDestructive => Risk == DeviceRisk.Destrutivo;

    /// <summary>Passos de leitura não escrevem — a linha de desfazer não faz sentido neles.</summary>
    public string UndoText => Risk == DeviceRisk.Leitura ? ""
        : L10n.T(CanUndo ? "recipe.undo.yes" : "recipe.undo.no");

    /// <summary>A faixa «ponto sem retorno» aparece imediatamente acima deste passo.</summary>
    public bool ShowPnrBand { get; set; }

    public string PnrBandText => L10n.T("recipe.pnr");

    public RecipeStepRunStatus Status
    {
        get => _status;
        set { _status = value; OnChanged(); OnChanged(nameof(IsRunning)); OnChanged(nameof(StatusText)); }
    }

    public bool IsRunning => Status == RecipeStepRunStatus.Running;

    public string StatusText => Status switch
    {
        RecipeStepRunStatus.Pending => L10n.T("recipe.step.pending"),
        RecipeStepRunStatus.Running => L10n.T("recipe.step.running"),
        RecipeStepRunStatus.Ok => L10n.T("status.pass"),
        RecipeStepRunStatus.Warning => L10n.T("status.warn"),
        RecipeStepRunStatus.Failed => L10n.T("status.fail"),
        RecipeStepRunStatus.Skipped => L10n.T("status.skipped"),
        RecipeStepRunStatus.Interrupted => L10n.T("recipe.step.interrupted"),
        _ => L10n.T("recipe.step.reverted"),
    };

    public string? Detail
    {
        get => _detail;
        set { _detail = value; OnChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Confirmação pendente apresentada na própria janela (nunca um «OK» genérico).</summary>
public sealed class RecipeConfirmationRow
{
    public RecipeConfirmationRow(RecipeConfirmationRequest request)
    {
        Text = request.CustomText ?? L10n.T(request.ConfirmationKey);
        // A confirmação diz o alvo concreto: ação + item («Desinstalar com.exemplo.app»),
        // nunca a ação sozinha — a decisão é sobre ESTE passo neste aparelho.
        Label = L10n.T(request.LabelKey) + (request.Item is null ? "" : " " + request.Item);
        Explain = request.ExplainKey is null ? null : L10n.T(request.ExplainKey);
        IsDestructive = request.Risk == DeviceRisk.Destrutivo;
        CanUndo = request.CanUndo;
    }

    public string Text { get; }
    public string Label { get; }
    public string? Explain { get; }
    public bool IsDestructive { get; }
    public bool CanUndo { get; }

    /// <summary>Só quando pode desfazer-se — quando não pode, o texto da
    /// confirmação já o diz e repetir era ruído na decisão.</summary>
    public string? CanUndoText => CanUndo ? L10n.T("recipe.undo.yes") : null;
}

/// <summary>
/// ViewModel da janela de execução de receitas — a primeira peça MVVM da app.
/// Não conhece WPF: a janela liga-se por binding e implementa <see cref="IRecipeRunUi"/>.
/// O motor corre em background; os eventos chegam ao contexto de sincronização
/// capturado na construção (o Dispatcher da janela em produção, inline nos testes).
/// </summary>
public sealed class RecipeRunViewModel : INotifyPropertyChanged
{
    private readonly Recipe _recipe;
    private readonly RecipeEngine _engine;
    private readonly RecipeRunJournal _journal;
    private readonly RecipeRunRequest _baseRequest;
    private readonly IReadOnlyDictionary<string, object?> _presetInputs;
    private readonly IRecipeRunUi _ui;
    private readonly Func<DeviceExec> _execFactory;
    private readonly MaintenanceReport? _previousMaintenance;
    private readonly UserProfile _profile;
    private readonly List<RecipeInputRow> _familyManualRows = [];
    private readonly SynchronizationContext? _sync;
    private CancellationTokenSource? _runCts;

    private RecipeRunViewState _state;
    private string? _errorText;
    private string? _endSummary;
    private string? _endErrorSimple;
    private string? _endErrorDetail;
    private bool _canRetryFailure;
    private string? _resumeText;
    private int? _pointOfNoReturnIndex;
    private bool _canRevert;
    private RecipeConfirmationRow? _pendingConfirmation;
    private TaskCompletionSource<bool>? _confirmationTcs;
    private RecipeIncompleteRun? _incomplete;
    private RecipeInputRow? _cloudEnabledRow;
    private string _familySetupCode = "";
    private string? _familySetupCodeError;

    public RecipeRunViewModel(
        Recipe recipe,
        RecipeEngine engine,
        RecipeRunJournal journal,
        RecipeRunRequest baseRequest,
        IRecipeRunUi ui,
        IReadOnlyDictionary<string, object?>? presetInputs = null,
        Func<DeviceExec>? execFactory = null,
        MaintenanceReport? previousMaintenance = null,
        UserProfile profile = UserProfile.Balcao)
    {
        _recipe = recipe;
        _engine = engine;
        _journal = journal;
        _baseRequest = baseRequest;
        _ui = ui;
        _previousMaintenance = previousMaintenance;
        _profile = profile;
        _execFactory = execFactory ?? (() => new DeviceExec(FindAdbPath()));
        _presetInputs = presetInputs ?? new Dictionary<string, object?>(StringComparer.Ordinal);
        _sync = SynchronizationContext.Current;

        Title = L10n.T(recipe.TitleKey);
        Summary = L10n.T(recipe.SummaryKey);
        DeviceLine = baseRequest.Model + ", " + Redactor.MaskValue(baseRequest.TargetSerial);
        EstimatedLine = recipe.Product == "coruja" ? CorujaEstimate(recipe.EstimatedSeconds)
            : L10n.F("recipe.estimated", recipe.EstimatedSeconds);
        foreach (var input in recipe.Inputs.Where(i => !i.Hidden))
        {
            var row = new RecipeInputRow(input);
            if (input.Type == RecipeInputType.Choice && input.Choices.Count > 0)
                foreach (var choice in input.Choices)
                {
                    row.Options.Add(ChoiceText(input, choice));
                    row.ChoiceValues.Add(choice);
                }
            InputRows.Add(row);
        }

        _cloudEnabledRow = InputRows.FirstOrDefault(r => r.Input.LabelKey == "coruja.input.cloud.enabled");
        var familyRows = InputRows
            .Where(r => r.Input.LabelKey is "coruja.input.cloud.url" or "coruja.input.cloud.key" or "coruja.input.cloud.elder")
            .ToList();
        if (_profile != UserProfile.Tecnico && familyRows.Count == 3)
        {
            foreach (var row in familyRows)
            {
                _familyManualRows.Add(row);
                InputRows.Remove(row);
            }
            UsesFamilySetupCode = true;
        }
    }

    public string Title { get; }
    public string Summary { get; }
    public string DeviceLine { get; }
    public string EstimatedLine { get; }
    public bool IsCoruja => _recipe.Product == "coruja";
    public bool ShowTechnicalDetails => !IsCoruja || _profile == UserProfile.Tecnico;

    internal static string CorujaEstimate(int seconds) => seconds switch
    {
        <= 0 => "",
        < 60 => L10n.T("coruja.run.short"),
        _ => L10n.F("coruja.run.minutes", 1 + (seconds - 1) / 60)
    };

    public ObservableCollection<RecipeInputRow> InputRows { get; } = [];
    public ObservableCollection<RecipeStepRow> StepRows { get; } = [];
    public ObservableCollection<string> PrecheckRows { get; } = [];

    /// <summary>Linhas «antes → depois (delta)» no fim de uma manutenção —
    /// o mesmo formato que a janela antiga mostrava, a partir das capturas do journal.</summary>
    public ObservableCollection<string> EndDeltaLines { get; } = [];

    /// <summary>Verdade quando há medições antes/depois para mostrar no fim.</summary>
    public bool HasEndDeltas => EndDeltaLines.Count > 0;

    public RecipeRunViewState State
    {
        get => _state;
        private set { _state = value; OnChanged(); OnChanged(nameof(IsInputs)); OnChanged(nameof(IsPlan));
            OnChanged(nameof(IsRunning)); OnChanged(nameof(IsEnd)); OnChanged(nameof(IsResumeOffer));
            OnChanged(nameof(ShowSteps)); }
    }

    public string InputsHint => L10n.T("recipe.inputs.hint");

    /// <summary>Plano, execução, fim e retoma partilham a lista de passos.</summary>
    public bool ShowSteps => State is RecipeRunViewState.Plan or RecipeRunViewState.Running
        or RecipeRunViewState.End or RecipeRunViewState.ResumeOffer;

    public bool IsInputs => State == RecipeRunViewState.Inputs;
    public bool IsPlan => State == RecipeRunViewState.Plan;
    public bool IsRunning => State == RecipeRunViewState.Running;
    public bool IsEnd => State == RecipeRunViewState.End;
    public bool IsResumeOffer => State == RecipeRunViewState.ResumeOffer;

    public string? ErrorText
    {
        get => _errorText;
        private set { _errorText = value; OnChanged(); OnChanged(nameof(HasError)); }
    }

    public bool HasError => ErrorText is not null;

    /// <summary>Modo simples da Coruja: URL/chave/identificador ficam dentro de um único código.</summary>
    public bool UsesFamilySetupCode { get; }

    public string FamilySetupCodeLabel => L10n.T("coruja.input.cloud.setupcode");
    public string FamilySetupCodeHint => L10n.T("coruja.input.cloud.setupcode.hint");

    public string FamilySetupCode
    {
        get => _familySetupCode;
        set
        {
            _familySetupCode = value;
            FamilySetupCodeError = null;
            OnChanged();
        }
    }

    public string? FamilySetupCodeError
    {
        get => _familySetupCodeError;
        private set
        {
            _familySetupCodeError = value;
            OnChanged();
            OnChanged(nameof(HasFamilySetupCodeError));
        }
    }

    public bool HasFamilySetupCodeError => FamilySetupCodeError is not null;

    public string? EndSummary
    {
        get => _endSummary;
        private set { _endSummary = value; OnChanged(); }
    }

    /// <summary>Frase simples da falha — o texto técnico nunca aparece aqui.</summary>
    public string? EndErrorSimple
    {
        get => _endErrorSimple;
        private set { _endErrorSimple = value; OnChanged(); OnChanged(nameof(HasEndError)); }
    }

    /// <summary>Detalhe técnico completo, só atrás do expansor «Ver detalhes».</summary>
    public string? EndErrorDetail
    {
        get => _endErrorDetail;
        private set { _endErrorDetail = value; OnChanged(); OnChanged(nameof(HasEndError)); }
    }

    public bool HasEndError => EndErrorSimple is not null || EndErrorDetail is not null;

    public bool CanRetryFailure
    {
        get => _canRetryFailure;
        private set { _canRetryFailure = value; OnChanged(); }
    }

    public string DetailsText => L10n.T("recipe.details");
    public string RetryText => L10n.T("recipe.retry");
    public string SupportText => L10n.T("recipe.support");

    /// <summary>
    /// O operador pediu «Tentar outra vez» no fim de uma falha. A repetição
    /// real é do hospedeiro — a reserva da Cloud desta execução já não serve,
    /// por isso a janela fecha e quem a abriu recomeça o fluxo inteiro.
    /// </summary>
    public bool RetryRequested { get; private set; }

    public void RequestRetry()
    {
        if (!CanRetryFailure) return;
        RetryRequested = true;
        OnChanged(nameof(RetryRequested));
    }

    public string? ResumeText
    {
        get => _resumeText;
        private set { _resumeText = value; OnChanged(); }
    }

    public int? PointOfNoReturnIndex
    {
        get => _pointOfNoReturnIndex;
        private set { _pointOfNoReturnIndex = value; OnChanged(); }
    }

    private bool _canStart = true;

    /// <summary>Falso quando uma pré-verificação bloqueia — o Começar fica desligado.</summary>
    public bool CanStart
    {
        get => _canStart;
        private set { _canStart = value; OnChanged(); }
    }

    public bool CanRevert
    {
        get => _canRevert;
        private set { _canRevert = value; OnChanged(); }
    }

    private string _stopText = L10n.T("recipe.stop");

    /// <summary>«Parar e desfazer» antes do ponto sem retorno; «Parar» depois.</summary>
    public string StopText
    {
        get => _stopText;
        private set { _stopText = value; OnChanged(); }
    }

    public RecipeConfirmationRow? PendingConfirmation
    {
        get => _pendingConfirmation;
        private set { _pendingConfirmation = value; OnChanged(); OnChanged(nameof(HasPendingConfirmation)); }
    }

    public bool HasPendingConfirmation => PendingConfirmation is not null;

    /// <summary>Resultado da última execução — o hospedeiro usa-o para o relatório.</summary>
    public RecipeRunResult? Result { get; private set; }

    /// <summary>Verdade depois de um Desfazer completo — o relatório já não representa o aparelho.</summary>
    public bool WasReverted { get; private set; }

    /// <summary>Texto localizado de uma opção — as choices da manutenção têm chave própria (maint.saver.*).</summary>
    private static string ChoiceText(RecipeInput input, string choice)
    {
        var key = $"{input.LabelKey}.{choice}";
        var text = L10n.T(key);
        return text == key ? choice : text;
    }

    /// <summary>Eventos de progresso — fire-and-forget, a UI atualiza quando puder.</summary>
    private void Post(Action action)
    {
        if (_sync is null) action();
        else _sync.Post(_ => action(), null);
    }

    /// <summary>
    /// Transições de estado — awaited: quem chama <c>InitializeAsync</c>/<c>StartAsync</c>
    /// tem de ver o estado final quando o await retoma. Em testes o xunit tem o seu
    /// próprio contexto e um Post solto corria depois da asserção — corrida pura.
    /// </summary>
    private Task PostAsync(Action action)
    {
        if (_sync is null)
        {
            action();
            return Task.CompletedTask;
        }
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _sync.Post(_ =>
        {
            try { action(); tcs.SetResult(); }
            catch (Exception ex) { tcs.SetException(ex); }
        }, null);
        return tcs.Task;
    }

    // ── fluxo ─────────────────────────────────────────────────────────

    /// <summary>Entrada da janela: retoma pendente, inputs ou direto ao plano.</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        var deviceKey = RecipeDeviceKey.Compute(_recipe.Product ?? _recipe.Id,
            _baseRequest.TargetSerial, _baseRequest.Model);
        _incomplete = _journal.FindIncomplete(_recipe.Id, deviceKey);
        if (_incomplete is not null)
        {
            var resumeText = L10n.F("recipe.resume.info",
                _incomplete.StartedAt.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture),
                _incomplete.CompletedSteps) + "\n" + L10n.T("recipe.resume.keeps");
            await BuildResumeRowsAsync(_incomplete, ct).ConfigureAwait(false);
            // Transição no contexto da UI como as outras: atribuída diretamente
            // aqui corria na threadpool (o await anterior tem ConfigureAwait(false))
            // e os eventos perdiam-se antes de chegar à janela.
            await PostAsync(() =>
            {
                ResumeText = resumeText;
                State = RecipeRunViewState.ResumeOffer;
            }).ConfigureAwait(false);
            return;
        }

        if (InputRows.Count > 0)
        {
            State = RecipeRunViewState.Inputs;
            await LoadDynamicOptionsAsync(ct).ConfigureAwait(false);
            return;
        }

        await BuildPlanAsync(ct).ConfigureAwait(false);
    }

    private async Task LoadDynamicOptionsAsync(CancellationToken ct)
    {
        foreach (var row in InputRows.Where(r => r.Input.OptionsFrom is not null))
        {
            try
            {
                var exec = _execFactory();
                var options = await Task.Run(() => RecipeOptionsLoader.LoadAsync(
                    row.Input.OptionsFrom!, exec, _baseRequest.TargetSerial, ct), ct).ConfigureAwait(false);
                Post(() =>
                {
                    row.Options.Clear();
                    foreach (var option in options) row.Options.Add(option);
                });
            }
            catch (OperationCanceledException) { }
        }
    }

    /// <summary>adb junto à app — o mesmo caminho que o MainWindow usa.</summary>
    internal static string FindAdbPath()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "tools", "platform-tools",
            OperatingSystem.IsWindows() ? "adb.exe" : "adb");
        return File.Exists(local) ? local : "adb";
    }

    /// <summary>
    /// As linhas da retoma: o plano reconstrói-se dos inputs gravados no journal
    /// (a expansão é determinística) e cada passo mostra o estado em que ficou —
    /// o operador vê o que já correu antes de decidir retomar ou desfazer.
    /// </summary>
    private async Task BuildResumeRowsAsync(RecipeIncompleteRun incomplete, CancellationToken ct)
    {
        var start = _journal.GetStart(incomplete.RunId);
        if (start is null) return;
        var request = _baseRequest with { Inputs = start.Inputs.ToDictionary(
            kv => kv.Key, kv => UnwrapJson(kv.Value), StringComparer.Ordinal) };
        RecipePlan plan;
        try
        {
            plan = await Task.Run(() => _engine.PlanAsync(_recipe, request, ct), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return; // sem plano a lista fica vazia — a retoma em si continua possível
        }
        var states = new Dictionary<int, string>();
        foreach (var step in _journal.GetSteps(incomplete.RunId))
            states[step.StepIndex] = step.Status; // a última linha de cada passo é a que conta
        await PostAsync(() =>
        {
            StepRows.Clear();
            foreach (var step in plan.Steps)
            {
                var label = L10n.T(step.LabelKey);
                if (step.Item is not null) label += ": " + step.Item;
                var row = new RecipeStepRow(step.DisplayIndex, label, step.Item, step.Risk, step.CanUndo,
                    step.ActionId, step.LabelKey);
                if (states.TryGetValue(step.DisplayIndex, out var status))
                    row.Status = status switch
                    {
                        "ok" => RecipeStepRunStatus.Ok,
                        "warning" => RecipeStepRunStatus.Warning,
                        "skipped" => RecipeStepRunStatus.Skipped,
                        "reverted" => RecipeStepRunStatus.Reverted,
                        // o passo que estava a meio quando a execução parou — mostrá-lo
                        // como «falhou» induziria o técnico em erro: não se sabe se terminou
                        "started" => RecipeStepRunStatus.Interrupted,
                        _ => RecipeStepRunStatus.Failed,
                    };
                StepRows.Add(row);
            }
        }).ConfigureAwait(false);
    }

    /// <summary>Os inputs gravados no journal são JsonElement — de volta a CLR para o plano.</summary>
    private static object? UnwrapJson(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => value.TryGetInt64(out var l) ? l : value.GetDouble(),
        JsonValueKind.Array => value.EnumerateArray().Select(UnwrapJson).ToList(),
        _ => null,
    };

    /// <summary>Continuar do estado de inputs: valida, expande e mostra o plano.</summary>
    public async Task ContinueFromInputsAsync(CancellationToken ct = default)
    {
        ErrorText = null;
        foreach (var row in InputRows) row.Error = null;
        if (!ValidateFamilySetupCode()) return;
        try
        {
            await BuildPlanAsync(ct).ConfigureAwait(false);
        }
        catch (RecipeValidationException ex)
        {
            ErrorText = ex.Message;
        }
    }

    private bool ValidateFamilySetupCode()
    {
        if (!UsesFamilySetupCode) return true;
        FamilySetupCodeError = null;
        var empty = string.IsNullOrWhiteSpace(FamilySetupCode);
        var enabled = _cloudEnabledRow?.BoolValue == true;
        if (empty)
        {
            if (!enabled) return true;
            FamilySetupCodeError = L10n.T("coruja.input.cloud.setupcode.missing");
            return false;
        }
        if (CorujaFamilySetupCode.TryParse(FamilySetupCode, out _)) return true;
        FamilySetupCodeError = L10n.T("coruja.input.cloud.setupcode.invalid");
        return false;
    }

    private RecipeInputRow? FamilyRow(string labelKey) =>
        _familyManualRows.FirstOrDefault(r => r.Input.LabelKey == labelKey);

    private IReadOnlyDictionary<string, object?> CollectInputs()
    {
        var inputs = new Dictionary<string, object?>(_presetInputs, StringComparer.Ordinal);
        foreach (var row in InputRows)
        {
            var value = row.CurrentValue();
            if (value is not null) inputs[row.Id] = value;
        }
        if (UsesFamilySetupCode)
        {
            foreach (var row in _familyManualRows)
            {
                var value = row.CurrentValue();
                if (value is not null) inputs[row.Id] = value;
            }
            if (CorujaFamilySetupCode.TryParse(FamilySetupCode, out var setup) && setup is not null)
            {
                if (FamilyRow("coruja.input.cloud.url") is { } urlRow) inputs[urlRow.Id] = setup.CloudUrl;
                if (FamilyRow("coruja.input.cloud.key") is { } keyRow) inputs[keyRow.Id] = setup.CloudKey;
                if (FamilyRow("coruja.input.cloud.elder") is { } elderRow) inputs[elderRow.Id] = setup.ElderId;
            }
        }
        return inputs;
    }

    private async Task BuildPlanAsync(CancellationToken ct)
    {
        var request = _baseRequest with { Inputs = CollectInputs() };
        RecipePlan plan;
        try
        {
            plan = await Task.Run(() => _engine.PlanAsync(_recipe, request, ct), ct).ConfigureAwait(false);
        }
        catch (RecipeValidationException)
        {
            throw;
        }
        await PostAsync(() =>
        {
            StepRows.Clear();
            foreach (var step in plan.Steps)
            {
                var label = L10n.T(step.LabelKey);
                if (step.Item is not null) label += ": " + step.Item;
                StepRows.Add(new RecipeStepRow(step.DisplayIndex, label, step.Item, step.Risk, step.CanUndo,
                    step.ActionId, step.LabelKey));
            }
            PrecheckRows.Clear();
            foreach (var precheck in plan.Prechecks)
            {
                var status = precheck.Status switch
                {
                    RecipePrecheckStatus.Ok => "OK",
                    RecipePrecheckStatus.Warning => L10n.T("status.warn"),
                    _ => L10n.T("status.fail"),
                };
                PrecheckRows.Add($"{status}: {L10n.T(precheck.LabelKey)}");
            }
            PointOfNoReturnIndex = plan.PointOfNoReturnDisplayIndex;
            if (plan.PointOfNoReturnDisplayIndex is { } pnr)
                foreach (var row in StepRows.Where(r => r.DisplayIndex == pnr))
                    row.ShowPnrBand = true;
            UpdateStopText();
            CanStart = !plan.Blocked;
            ErrorText = plan.Blocked ? L10n.T("recipe.blocked") : null;
            State = RecipeRunViewState.Plan;
        }).ConfigureAwait(false);
    }

    /// <summary>Começar a execução a partir do plano confirmado.</summary>
    public Task StartAsync(CancellationToken ct = default) => RunCoreAsync(null, ct);

    /// <summary>Retomar a execução incompleta que a janela ofereceu.</summary>
    public Task ResumeAsync(CancellationToken ct = default) =>
        RunCoreAsync(_incomplete?.RunId, ct);

    private async Task RunCoreAsync(string? resumeRunId, CancellationToken ct)
    {
        ErrorText = null;
        State = RecipeRunViewState.Running;
        UpdateStopText();
        _runCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var request = _baseRequest with { Inputs = CollectInputs(), ResumeRunId = resumeRunId };
        var progress = new OrderedProgress(this);

        RecipeRunResult result;
        try
        {
            result = await Task.Run(
                () => _engine.RunAsync(_recipe, request, new ViewModelConfirmer(this), progress, _runCts.Token),
                _runCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            await PostAsync(() => ApplyUnexpectedFailure(ex)).ConfigureAwait(false);
            return;
        }

        await PostAsync(() => ApplyResult(result)).ConfigureAwait(false);
    }

    private void ApplyUnexpectedFailure(Exception ex)
    {
        if (_recipe.Product == "coruja")
        {
            EndSummary = L10n.T("recipe.end.failed.simple");
            EndErrorSimple = CorujaReason(CorujaSimpleErrorKey(ex.Message));
            EndErrorDetail = ex.ToString();
            CanRetryFailure = false;
        }
        else
        {
            ErrorText = ex.Message;
        }
        State = RecipeRunViewState.End;
    }

    private void ApplyResult(RecipeRunResult result)
    {
        Result = result;
        EndErrorSimple = null;
        EndErrorDetail = null;
        CanRetryFailure = false;
        foreach (var step in result.Steps)
        {
            var row = StepRows.FirstOrDefault(r => r.DisplayIndex == step.DisplayIndex);
            if (row is null) continue;
            row.Status = step.Status;
            row.Detail = step.Detail;
        }

        if (result.Status == RecipeRunStatus.RequiresResumeDecision && result.IncompleteRun is { } incomplete)
        {
            _incomplete = incomplete;
            ResumeText = L10n.F("recipe.resume.info",
                incomplete.StartedAt.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture),
                incomplete.CompletedSteps) + "\n" + L10n.T("recipe.resume.keeps");
            State = RecipeRunViewState.ResumeOffer;
            return;
        }

        CanRevert = result.Steps.Any(s => s.Status == RecipeStepRunStatus.Ok && s.CanUndo);
        if (result.Status == RecipeRunStatus.Failed && _recipe.Product == "coruja")
        {
            var technical = FailureTechnicalText(result);
            var simpleKey = CorujaSimpleErrorKey(technical);
            EndSummary = L10n.T("recipe.end.failed.simple");
            // O registo pode conter avisos anteriores sem relação com a falha.
            var failed = result.Steps.FirstOrDefault(s => s.Status == RecipeStepRunStatus.Failed);
            EndErrorSimple = CorujaReason(CorujaSimpleErrorKey($"{result.Error}\n{failed?.Detail}"),
                StepRows.FirstOrDefault(row => row.DisplayIndex == failed?.DisplayIndex)?.LabelKey);
            EndErrorDetail = technical;
            CanRetryFailure = CanOfferRetry(result, simpleKey);
        }
        else
        {
            EndSummary = result.Status switch
            {
                RecipeRunStatus.Completed => L10n.F("recipe.end.done", Count(result, RecipeStepRunStatus.Ok)),
                RecipeRunStatus.CompletedWithWarnings => L10n.F("recipe.end.warnings",
                    Count(result, RecipeStepRunStatus.Ok), Count(result, RecipeStepRunStatus.Warning)),
                RecipeRunStatus.Cancelled => L10n.T("recipe.end.cancelled"),
                RecipeRunStatus.Interrupted => L10n.T("recipe.end.interrupted"),
                _ => L10n.F("recipe.end.failed", result.Error ?? ""),
            };
        }
        if (result.ManualRevertKey is not null)
            EndSummary += "\n" + L10n.T(result.ManualRevertKey);
        if (result.Error is not null && result.Status != RecipeRunStatus.Failed)
            EndSummary += "\n" + result.Error;
        BuildEndDeltas(result);
        State = RecipeRunViewState.End;
    }

    /// <summary>
    /// O antes→depois do fim da manutenção — a mesma leitura das capturas do
    /// journal que o hospedeiro grava no relatório, no formato que a janela
    /// antiga mostrava: «rótulo: antes X, agora Y (delta)». Receitas sem capturas
    /// de medição não produzem linhas — nada é inventado.
    /// </summary>
    private void BuildEndDeltas(RecipeRunResult result)
    {
        EndDeltaLines.Clear();
        if (result.Status is not (RecipeRunStatus.Completed or RecipeRunStatus.CompletedWithWarnings))
            return;
        if (!MaintenanceRecipeReport.HasActions(result.Steps)) return;

        var report = MaintenanceRecipeReport.Build(
            _recipe, _journal, result.RunId, result.Steps, _previousMaintenance);
        foreach (var d in report.Deltas)
        {
            var none = L10n.T("common.nodata");
            // O relatório guarda «ligado/desligado» em português.
            string? Shown(string? value) => value switch
            {
                "ligado" => L10n.T("maint.delta.on"),
                "desligado" => L10n.T("maint.delta.off"),
                _ => DeviceValueText.ForScreen(value),
            };
            var values = L10n.F("recipe.end.delta", Shown(d.Before) ?? none, Shown(d.After) ?? none);
            EndDeltaLines.Add($"{L10n.T("maint.delta." + d.Key)}: {values}" +
                (d.Delta is null ? "" : $" ({DeviceValueText.ForScreen(d.Delta)}{DirectionSuffix(d)})"));
        }
        OnChanged(nameof(HasEndDeltas));
    }

    /// <summary>
    /// A direção interna («up-good»/«down-good») nunca aparece no ecrã — traduz-se
    /// para a palavra que o técnico entende, e só quando a variação medida mexeu
    /// mesmo nesse sentido. A mesma regra de sinal do relatório HTML.
    /// </summary>
    private static string DirectionSuffix(MetricDelta d)
    {
        if (d.Delta is null || d.Direction == "neutral") return "";
        var decreased = d.Delta.StartsWith('-');
        var num = d.Delta.TrimStart('+', '-');
        var space = num.IndexOf(' ');
        if (space >= 0) num = num[..space];
        if (!double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v == 0)
            return "";
        var improved = d.Direction == "up-good" ? !decreased : decreased;
        return ", " + L10n.T(improved ? "recipe.end.improved" : "recipe.end.worsened");
    }

    private static int Count(RecipeRunResult result, RecipeStepRunStatus status) =>
        result.Steps.Count(s => s.Status == status);

    private static string CorujaReason(string category, string? stepKey = null) => category switch
    {
        "recipe.error.catalog" => L10n.T("coruja.run.catalog"),
        "recipe.error.device" => L10n.T("coruja.run.device"),
        "recipe.error.network" => L10n.T("coruja.run.network"),
        _ when stepKey is not null && L10n.T(stepKey) != stepKey =>
            L10n.F("coruja.run.failedStep", L10n.T(stepKey)),
        _ => L10n.T("coruja.run.unknown")
    };

    private static string FailureTechnicalText(RecipeRunResult result)
    {
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(result.Error)) lines.Add(result.Error);
        foreach (var step in result.Steps.Where(s =>
                     s.Status is RecipeStepRunStatus.Failed or RecipeStepRunStatus.Warning
                     && !string.IsNullOrWhiteSpace(s.Detail)))
            lines.Add($"passo {step.DisplayIndex + 1} ({step.ActionId}): {step.Detail}");
        return string.Join("\n", lines);
    }

    /// <summary>Classifica sem expor o detalhe: cada ramo já diz o próximo passo útil.</summary>
    internal static string CorujaSimpleErrorKey(string? technical)
    {
        var text = technical ?? "";
        bool Has(params string[] needles) => needles.Any(n =>
            text.Contains(n, StringComparison.OrdinalIgnoreCase));

        if (Has("sha-256", "sha256", "certificado", "certificate", "signing-block",
                "url-not-https", "artifact-invalid", "artefacto falhou", "artifactId inválido",
                "recipe_signature", "assinatura"))
            return "recipe.error.catalog";
        if (Has("device not found", "unauthorized", "aparelho mudou", "aparelho ligado não",
                "desapareceu", "no devices", "device offline"))
            return "recipe.error.device";
        if (Has("httprequest", "timeout", "network", "connection", "ligação", "rede",
                "download", "statuscode", "servidor", "offline"))
            return "recipe.error.network";
        return "recipe.error.generic";
    }

    /// <summary>
    /// Repetir só quando não há evidência de escrita no aparelho — ou quando a
    /// falha aconteceu na preparação do comando, antes de qualquer byte dessa
    /// ação sair. Um passo de escrita falhado a meio é incerto e nunca ganha
    /// botão de repetição automática.
    /// </summary>
    internal static bool CanOfferRetry(RecipeRunResult result, string simpleKey)
    {
        if (simpleKey == "recipe.error.catalog") return false;
        // Um passo de escrita concluído é evidência de aparelho alterado —
        // a repetição nunca se oferece por cima dele, nem quando o erro foi
        // de validação «antes de escrever»: esse passo não escreveu, mas os
        // passos ANTERIORES podem ter escrito, e repetir a receita inteira
        // por cima deles era exactamente o cenário proibido.
        var anyWriteCompleted = result.Steps.Any(s => s.Risk != DeviceRisk.Leitura
            && s.Status is RecipeStepRunStatus.Ok or RecipeStepRunStatus.Warning or RecipeStepRunStatus.Reverted);
        if (anyWriteCompleted) return false;
        if (result.Error?.StartsWith("passo inválido antes de escrever", StringComparison.Ordinal) == true)
            return true;
        return result.Steps.All(s => s.Risk == DeviceRisk.Leitura
            || s.Status is RecipeStepRunStatus.Pending or RecipeStepRunStatus.Skipped);
    }

    /// <summary>Registo legível da execução atual, mostrado dentro da app.</summary>
    public IReadOnlyList<string> BuildReadableLog()
    {
        var lines = new List<string>
        {
            Title,
            DeviceLine,
            "",
        };
        foreach (var row in StepRows.OrderBy(r => r.DisplayIndex))
        {
            lines.Add($"{row.DisplayIndex + 1:00}. {row.Label}: {row.StatusText}");
            if (!string.IsNullOrWhiteSpace(row.Detail)) lines.Add("    " + row.Detail);
        }
        if (!string.IsNullOrWhiteSpace(EndSummary))
        {
            lines.Add("");
            lines.Add(EndSummary);
        }
        if (!string.IsNullOrWhiteSpace(EndErrorSimple))
        {
            lines.Add(EndErrorSimple);
            if (!string.IsNullOrWhiteSpace(EndErrorDetail))
            {
                lines.Add("");
                lines.Add(L10n.T("recipe.details") + ":");
                lines.Add(EndErrorDetail);
            }
        }
        return lines;
    }

    private bool IsBeforePointOfNoReturn() =>
        PointOfNoReturnIndex is null ||
        StepRows.All(r => r.DisplayIndex < PointOfNoReturnIndex || r.Status != RecipeStepRunStatus.Ok);

    private void UpdateStopText() =>
        StopText = L10n.T(IsBeforePointOfNoReturn() ? "recipe.stop.undo" : "recipe.stop");

    private void OnEngineEvent(RecipeEvent ev)
    {
        if (ev.DisplayIndex is { } index)
        {
            var row = StepRows.FirstOrDefault(r => r.DisplayIndex == index);
            if (row is not null)
            {
                row.Status = ev.Kind switch
                {
                    RecipeEventKind.StepStarted => RecipeStepRunStatus.Running,
                    RecipeEventKind.StepOk => RecipeStepRunStatus.Ok,
                    RecipeEventKind.StepWarning => RecipeStepRunStatus.Warning,
                    RecipeEventKind.StepFailed => RecipeStepRunStatus.Failed,
                    RecipeEventKind.StepReverted => RecipeStepRunStatus.Reverted,
                    _ => row.Status,
                };
                if (ev.Detail is not null) row.Detail = ev.Detail;
            }
        }
        // depois da linha — o texto do Parar lê o estado atualizado do passo,
        // não o do evento anterior
        UpdateStopText();
    }

    /// <summary>Parar a execução — antes do ponto sem retorno o motor desfaz sozinho.</summary>
    public void Stop() => _runCts?.Cancel();

    /// <summary>Desfazer o que a execução terminada escreveu, em ordem inversa.</summary>
    public async Task RevertAsync(CancellationToken ct = default)
    {
        var runId = Result?.RunId ?? _incomplete?.RunId;
        if (runId is null) return;
        ErrorText = null;
        try
        {
            var revert = await Task.Run(() => _engine.RevertAsync(
                runId, _baseRequest.TargetSerial, _baseRequest.Model,
                artifactResolver: _baseRequest.ArtifactResolver, ct: ct), ct).ConfigureAwait(false);
            await PostAsync(() =>
            {
                if (revert.Error is null)
                {
                    foreach (var row in StepRows)
                        if (row.Status == RecipeStepRunStatus.Ok && row.CanUndo)
                            row.Status = RecipeStepRunStatus.Reverted;
                    CanRevert = false;
                    WasReverted = true;
                    EndSummary = L10n.T("recipe.end.reverted");
                    State = RecipeRunViewState.End;
                }
                else ErrorText = revert.Error;
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Ver o registo — abre a pasta do audit log.</summary>
    public void OpenLog() => _ui.OpenAuditLog();

    /// <summary>
    /// Pedido de fecho da janela. A meio da execução vale como Parar, com
    /// confirmação — o utilizador escolhe, nunca se fecha sem resposta.
    /// </summary>
    public async Task<bool> ConfirmCloseAsync()
    {
        if (State != RecipeRunViewState.Running) return true;
        if (!await _ui.ConfirmStopWhileRunningAsync(IsBeforePointOfNoReturn()).ConfigureAwait(false))
            return false;
        Stop();
        return true;
    }

    /// <summary>
    /// Entrega os eventos do motor pela ordem em que saíram. O <c>Progress&lt;T&gt;</c>
    /// sem contexto de sincronização atira cada um para a ThreadPool: um «começou»
    /// que chegasse depois do «acabou» deixava o passo a correr e o botão em
    /// «Parar e desfazer» já passado o ponto sem retorno.
    /// </summary>
    private sealed class OrderedProgress(RecipeRunViewModel vm) : IProgress<RecipeEvent>
    {
        public void Report(RecipeEvent value) => vm.Post(() => vm.OnEngineEvent(value));
    }

    // ── confirmação de passos ─────────────────────────────────────────

    private sealed class ViewModelConfirmer(RecipeRunViewModel vm) : IRecipeConfirmer
    {
        public async Task<bool> ConfirmAsync(RecipeConfirmationRequest request, CancellationToken ct = default)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            vm._confirmationTcs = tcs;
            var row = new RecipeConfirmationRow(request);
            vm.Post(() => vm.PendingConfirmation = row);
            await using (ct.Register(() => tcs.TrySetResult(false)).ConfigureAwait(false))
            {
                var answer = await tcs.Task.ConfigureAwait(false);
                vm.Post(() => vm.PendingConfirmation = null);
                return answer;
            }
        }
    }

    /// <summary>Resposta da janela à confirmação pendente.</summary>
    public void ResolveConfirmation(bool confirmed) =>
        _confirmationTcs?.TrySetResult(confirmed);

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
