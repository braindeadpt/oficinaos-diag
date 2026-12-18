using System.Windows;
using System.Windows.Automation;

namespace OficinaDiag.Components;

/// <summary>Carimbo do veredicto com os dois graus separados: funcionamento e aspeto.</summary>
public partial class VerdictHeader : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty FunctionalGradeProperty =
        DependencyProperty.Register(nameof(FunctionalGrade), typeof(string), typeof(VerdictHeader),
            new PropertyMetadata("—", OnContentChanged));
    public static readonly DependencyProperty AspectGradeProperty =
        DependencyProperty.Register(nameof(AspectGrade), typeof(string), typeof(VerdictHeader),
            new PropertyMetadata("—", OnContentChanged));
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

    public VerdictHeader()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            L10n.Changed -= UpdateText;
            L10n.Changed += UpdateText;
            UpdateText();
        };
        Unloaded += (_, _) => L10n.Changed -= UpdateText;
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

    private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((VerdictHeader)d).UpdateText();

    private void UpdateText()
    {
        FunctionLabel.Text = L10n.T("verdict.function");
        AspectLabel.Text = L10n.T("verdict.aspect");
        FunctionGradeText.Text = FunctionalGrade;
        AspectGradeText.Text = AspectGrade == "—" ? "?" : AspectGrade;
        FunctionHint.Text = FunctionalProvisional ? L10n.T("verdict.provisional.short") : "";
        AspectHint.Text = AspectProvisional ? L10n.T("verdict.aspect.missing") : "";
        HeadlineText.Text = Headline;
        SubtitleText.Text = Subtitle;
        AutomationProperties.SetName(this,
            $"{Headline}. {L10n.T("verdict.function")} {FunctionalGrade}; {L10n.T("verdict.aspect")} {AspectGrade}. {Subtitle}");
    }
}
