using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace OficinaDiag.Components;

/// <summary>Resumo e notas de funcionamento e aspeto.</summary>
public partial class VerdictHeader : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty FunctionalGradeProperty =
        DependencyProperty.Register(nameof(FunctionalGrade), typeof(string), typeof(VerdictHeader),
            new PropertyMetadata("?", OnContentChanged));
    public static readonly DependencyProperty AspectGradeProperty =
        DependencyProperty.Register(nameof(AspectGrade), typeof(string), typeof(VerdictHeader),
            new PropertyMetadata("?", OnContentChanged));
    public static readonly DependencyProperty FunctionalProvisionalProperty =
        DependencyProperty.Register(nameof(FunctionalProvisional), typeof(bool), typeof(VerdictHeader),
            new PropertyMetadata(false, OnContentChanged));
    public static readonly DependencyProperty AspectProvisionalProperty =
        DependencyProperty.Register(nameof(AspectProvisional), typeof(bool), typeof(VerdictHeader),
            new PropertyMetadata(false, OnContentChanged));
    public static readonly DependencyProperty HeadlineProperty =
        DependencyProperty.Register(nameof(Headline), typeof(string), typeof(VerdictHeader),
            new PropertyMetadata("", OnContentChanged));
    public static readonly DependencyProperty SubtitleProperty =
        DependencyProperty.Register(nameof(Subtitle), typeof(string), typeof(VerdictHeader),
            new PropertyMetadata("", OnContentChanged));
    public static readonly DependencyProperty ShowAspectActionProperty =
        DependencyProperty.Register(nameof(ShowAspectAction), typeof(bool), typeof(VerdictHeader),
            new PropertyMetadata(false, OnContentChanged));

    public VerdictHeader()
    {
        InitializeComponent();
        SizeChanged += (_, _) => PlaceGrades();
        Loaded += (_, _) =>
        {
            L10n.Changed -= UpdateText;
            L10n.Changed += UpdateText;
            UpdateText();
        };
        Unloaded += (_, _) => L10n.Changed -= UpdateText;
    }

    private void PlaceGrades()
    {
        // Em ecrãs baixos as notas são mais estreitas e cabem ao lado durante mais tempo.
        var stacked = ActualWidth < (_low ? 440 : 480);
        Grid.SetColumnSpan(Words, stacked ? 2 : 1);
        Words.Margin = new Thickness(0, 0, stacked ? 0 : 16, 0);
        Grid.SetRow(Grades, stacked ? 1 : 0);
        Grid.SetColumn(Grades, stacked ? 0 : 1);
        Grades.Margin = new Thickness(0, stacked ? 12 : 0, 0, 0);
    }

    private bool _low;

    /// <summary>Letras mais pequenas, para o resumo caber em ecrãs baixos.</summary>
    public bool Low
    {
        set
        {
            _low = value;
            PlaceGrades();
            HeadlineText.FontSize = value ? 25 : 30;
            SubtitleText.FontSize = value ? 14 : 15;
            SubtitleText.Margin = new Thickness(0, value ? 4 : 8, 0, 0);
            FunctionGradeText.FontSize = AspectGradeText.FontSize = value ? 32 : 44;
            FunctionWords.Margin = AspectWords.Margin = value ? new Thickness(7, 6, 7, 6) : new Thickness(10, 8, 10, 8);
            FunctionBox.MinWidth = value ? 90 : 116;
        }
    }

    public string FunctionalGrade
    {
        get => (string)GetValue(FunctionalGradeProperty);
        set => SetValue(FunctionalGradeProperty, value);
    }

    public string AspectGrade
    {
        get => (string)GetValue(AspectGradeProperty);
        set => SetValue(AspectGradeProperty, value);
    }

    public bool FunctionalProvisional
    {
        get => (bool)GetValue(FunctionalProvisionalProperty);
        set => SetValue(FunctionalProvisionalProperty, value);
    }

    public bool AspectProvisional
    {
        get => (bool)GetValue(AspectProvisionalProperty);
        set => SetValue(AspectProvisionalProperty, value);
    }

    public string Headline
    {
        get => (string)GetValue(HeadlineProperty);
        set => SetValue(HeadlineProperty, value);
    }

    public string Subtitle
    {
        get => (string)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    /// <summary>Mostra a continuação inline do subtítulo com a ligação do checklist.</summary>
    public bool ShowAspectAction
    {
        get => (bool)GetValue(ShowAspectActionProperty);
        set => SetValue(ShowAspectActionProperty, value);
    }

    /// <summary>A ligação «fazer o checklist físico» dentro do subtítulo foi seguida.</summary>
    public event EventHandler? AspectActionRequested;

    private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((VerdictHeader)d).UpdateText();

    private void UpdateText()
    {
        FunctionLabel.Text = L10n.T("verdict.function");
        AspectLabel.Text = L10n.T("verdict.aspect");
        var missingAspect = string.IsNullOrWhiteSpace(AspectGrade) || AspectGrade is "—" or "?";
        var missingFunction = string.IsNullOrWhiteSpace(FunctionalGrade) || FunctionalGrade is "—" or "?";
        FunctionOutline.StrokeDashArray = FunctionalProvisional || missingFunction
            ? new System.Windows.Media.DoubleCollection { 4, 3 } : null;
        AspectOutline.StrokeDashArray = AspectProvisional || missingAspect
            ? new System.Windows.Media.DoubleCollection { 4, 3 } : null;
        FunctionGradeText.Text = missingFunction ? "?" : FunctionalGrade;
        AspectGradeText.Text = missingAspect ? "?" : AspectGrade;
        FunctionHint.Text = FunctionalProvisional ? L10n.T("verdict.provisional.short") : "";
        AspectHint.Text = missingAspect ? L10n.T("verdict.aspect.missing") : AspectProvisional ? L10n.T("verdict.provisional.short") : "";
        HeadlineText.Text = Headline;
        // O aspeto pendente continua o subtítulo com a ligação viva da
        // maqueta — «… avaliado: fazer o checklist físico (2 min).» — em vez
        // de um botão solto por baixo das notas.
        SubtitleText.Inlines.Clear();
        SubtitleText.Inlines.Add(new System.Windows.Documents.Run(Subtitle));
        if (ShowAspectAction)
        {
            SubtitleText.Inlines.Add(new System.Windows.Documents.Run(
                " " + L10n.T("state.subtitle.aspect") + " "));
            var link = new System.Windows.Documents.Hyperlink(
                new System.Windows.Documents.Run(L10n.T("state.action.checklist")));
            // Referência viva: a cor muda com o tema sem voltar a escrever o texto.
            link.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "AccentTextBrush");
            link.Click += (_, _) => AspectActionRequested?.Invoke(this, EventArgs.Empty);
            SubtitleText.Inlines.Add(link);
            SubtitleText.Inlines.Add(new System.Windows.Documents.Run(L10n.T("state.subtitle.aspecttail")));
        }
        AutomationProperties.SetName(this,
            $"{Headline}. {L10n.T("verdict.function")} {FunctionGradeText.Text} {FunctionHint.Text}. {L10n.T("verdict.aspect")} {AspectGradeText.Text} {AspectHint.Text}. {Subtitle}");
    }
}
