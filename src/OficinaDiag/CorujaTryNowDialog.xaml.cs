using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using OficinaDiag.Install;

namespace OficinaDiag;

/// <summary>
/// «Experimente agora» — recolhe as quatro provas físicas da Coruja antes do
/// complete da licença. O resultado por omissão é «Não testei»: fechar a janela
/// nunca inventa sucesso nem impede a liquidação da instalação.
/// </summary>
public sealed partial class CorujaTryNowDialog : Window
{
    private readonly List<ProofRow> _rows = [];

    public CorujaTryNowDialog()
    {
        InitializeComponent();
        DialogFit.Attach(this);
        Title = L10n.T("coruja.try.title");
        TitleText.Text = L10n.T("coruja.try.title");
        IntroText.Text = L10n.T("coruja.try.intro");
        DoneButton.Content = L10n.Btn("coruja.try.done");

        foreach (var proof in CorujaCompat.ProofIds)
        {
            var row = new ProofRow(proof);
            row.PropertyChanged += (_, _) => RefreshDoneState();
            _rows.Add(row);
        }
        ProofItems.ItemsSource = _rows;
        RefreshDoneState();
    }

    private void RefreshDoneState()
    {
        var state = new Dictionary<string, CorujaProofAnswer?>(StringComparer.Ordinal);
        foreach (var row in _rows)
            state[row.ProofId] = row.CurrentAnswer();
        DoneButton.IsEnabled = CorujaCompat.ProvasCompletas(state);
    }

    public IReadOnlyDictionary<string, CorujaProofAnswer> Answers()
    {
        var result = new Dictionary<string, CorujaProofAnswer>(StringComparer.Ordinal);
        foreach (var row in _rows)
            // Fechar a janela sem responder nunca inventa sucesso nem falha:
            // o que ficou por escolher vai como «não testei».
            result[row.ProofId] = row.CurrentAnswer()
                ?? new CorujaProofAnswer(CorujaProofOutcome.NaoTestei, null);
        return result;
    }

    private TaskCompletionSource<bool>? _embeddedCompletion;
    internal void DismissEmbedded()
    {
        if (_embeddedCompletion?.TrySetResult(false) == true) Close();
    }

    internal Task<bool> ShowEmbeddedAsync(Action<FrameworkElement> show)
    {
        _embeddedCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var content = Content as FrameworkElement ?? throw new InvalidOperationException();
        Content = null;
        var host = new System.Windows.Controls.ContentControl { Content = content };
        foreach (System.Collections.DictionaryEntry entry in Resources)
            host.Resources[entry.Key] = entry.Value;
        try { show(host); }
        catch { Close(); throw; }
        return _embeddedCompletion.Task;
    }

    private void Done_Click(object sender, RoutedEventArgs e)
    {
        if (_embeddedCompletion is not null) { if (_embeddedCompletion.TrySetResult(true)) Close(); return; }
        DialogResult = true;
        Close();
    }

    private sealed class ProofRow : INotifyPropertyChanged
    {
        private bool _worked;
        private bool _failed;
        private bool _untested;
        private int _motiveIndex = -1;

        public ProofRow(string proofId)
        {
            ProofId = proofId;
            GroupName = "prova_" + proofId;
            Title = L10n.T("coruja.try.proof." + proofId + ".title");
            Instructions = L10n.T("coruja.try.proof." + proofId + ".how");
            WorkedText = L10n.T("coruja.try.worked");
            FailedText = L10n.T("coruja.try.failed");
            UntestedText = L10n.T("coruja.try.untested");
            MotiveLabel = L10n.T("coruja.try.motive");
            MotiveTexts = CorujaCompat.Motivos.Select(m => L10n.T("coruja.try.motive." + m)).ToList();
            // Nada vem pré-marcado: a resposta tem de ser uma escolha explícita,
            // e «Não testei» só conta quando a pessoa o escolhe.
        }

        /// <summary>A resposta atual da linha, ou null enquanto nenhuma opção foi escolhida.</summary>
        public CorujaProofAnswer? CurrentAnswer()
        {
            if (!Worked && !Failed && !Untested) return null;
            var outcome = Failed ? CorujaProofOutcome.NaoFuncionou
                : Worked ? CorujaProofOutcome.Funcionou
                : CorujaProofOutcome.NaoTestei;
            var motive = outcome == CorujaProofOutcome.NaoFuncionou && MotiveIndex >= 0
                ? CorujaCompat.Motivos[Math.Min(MotiveIndex, CorujaCompat.Motivos.Count - 1)]
                : null;
            return new CorujaProofAnswer(outcome, motive);
        }

        public string ProofId { get; }
        public string GroupName { get; }
        public string Title { get; }
        public string Instructions { get; }
        public string WorkedText { get; }
        public string FailedText { get; }
        public string UntestedText { get; }
        public string MotiveLabel { get; }
        public List<string> MotiveTexts { get; }

        public bool Worked
        {
            get => _worked;
            set { _worked = value; OnChanged(); }
        }

        public bool Failed
        {
            get => _failed;
            set { _failed = value; OnChanged(); }
        }

        public bool Untested
        {
            get => _untested;
            set { _untested = value; OnChanged(); }
        }

        public int MotiveIndex
        {
            get => _motiveIndex;
            set { _motiveIndex = value; OnChanged(); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
