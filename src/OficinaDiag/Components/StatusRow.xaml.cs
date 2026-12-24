using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace OficinaDiag.Components;

/// <summary>
/// Linha expansível de estado — o utilizador vê o veredicto simples primeiro;
/// a explicação fica dentro da expansão. O número à esquerda é o mesmo do
/// marcador no PhoneMap; o estado tem sempre ícone e nome acessível; a palavra aparece quando há problema ou falta testar.
/// </summary>
public partial class StatusRow : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty StatusProperty =
        DependencyProperty.Register(nameof(Status), typeof(string), typeof(StatusRow),
            new PropertyMetadata("info", OnContentChanged));
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(StatusRow),
            new PropertyMetadata("", OnContentChanged));
    public static readonly DependencyProperty SummaryProperty =
        DependencyProperty.Register(nameof(Summary), typeof(string), typeof(StatusRow),
            new PropertyMetadata("", OnContentChanged));
    public static readonly DependencyProperty DetailProperty =
        DependencyProperty.Register(nameof(Detail), typeof(string), typeof(StatusRow),
            new PropertyMetadata("", OnContentChanged));
    public static readonly DependencyProperty ShowTestActionProperty =
        DependencyProperty.Register(nameof(ShowTestAction), typeof(bool), typeof(StatusRow),
            new PropertyMetadata(false, OnContentChanged));
    public static readonly DependencyProperty MarkerNumberProperty =
        DependencyProperty.Register(nameof(MarkerNumber), typeof(int?), typeof(StatusRow),
            new PropertyMetadata(null, OnContentChanged));
    public static readonly DependencyProperty OuterBorderProperty =
        DependencyProperty.Register(nameof(OuterBorder), typeof(bool), typeof(StatusRow),
            new PropertyMetadata(true, OnContentChanged));
    public static readonly DependencyProperty IsExpandedProperty =
        DependencyProperty.Register(nameof(IsExpanded), typeof(bool), typeof(StatusRow),
            new PropertyMetadata(false, OnContentChanged));

    /// <summary>Menos espaço por linha, para o resumo caber em ecrãs baixos.</summary>
    public bool Low
    {
        set => Words.Margin = new Thickness(0, value ? 4 : 7, 0, value ? 4 : 7);
    }

    public StatusRow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            L10n.Changed -= UpdateContent;
            L10n.Changed += UpdateContent;
            UpdateContent();
        };
        Unloaded += (_, _) => L10n.Changed -= UpdateContent;
    }

    public event EventHandler? TestRequested;

    public string Status
    {
        get => (string)GetValue(StatusProperty);
        set => SetValue(StatusProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Summary
    {
        get => (string)GetValue(SummaryProperty);
        set => SetValue(SummaryProperty, value);
    }

    public string Detail
    {
        get => (string)GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    public bool ShowTestAction
    {
        get => (bool)GetValue(ShowTestActionProperty);
        set => SetValue(ShowTestActionProperty, value);
    }

    public int? MarkerNumber
    {
        get => (int?)GetValue(MarkerNumberProperty);
        set => SetValue(MarkerNumberProperty, value);
    }

    /// <summary>Guarda o espaço do número mesmo quando esta linha não tem um.</summary>
    public bool ReserveMarker { get; init; }

    public bool OuterBorder
    {
        get => (bool)GetValue(OuterBorderProperty);
        set => SetValue(OuterBorderProperty, value);
    }

    public bool IsExpanded
    {
        get => (bool)GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((StatusRow)d).UpdateContent();

    private void UpdateContent()
    {
        TitleText.Text = Title;
        SummaryText.Text = Devices.DeviceValueText.Sentence(Summary);
        DetailText.Text = Detail;
        Row.BorderThickness = new Thickness(OuterBorder ? 1 : 0);
        DetailPanel.Visibility = IsExpanded && !string.IsNullOrWhiteSpace(Detail) ? Visibility.Visible : Visibility.Collapsed;
        TestButton.Visibility = ShowTestAction ? Visibility.Visible : Visibility.Collapsed;
        TestButton.Content = L10n.T("status.testnow");
        // Sem número, mas com números nas linhas vizinhas: o texto continua alinhado.
        MarkerBadge.Visibility = MarkerNumber is not null ? Visibility.Visible
            : ReserveMarker ? Visibility.Hidden : Visibility.Collapsed;
        MarkerNumberText.Text = MarkerNumber?.ToString() ?? "";

        var (brushKey, labelKey) = Status switch
        {
            "pass" => ("SuccessTextBrush", "status.pass"),
            "warn" => ("WarningTextBrush", "status.warn"),
            "fail" => ("FailBrush", "status.fail"),
            "skipped" => ("DimBrush", "status.skipped"),
            _ => ("DimBrush", "status.info"),
        };
        StatusWord.Text = L10n.T(labelKey);
        // Sem problema basta o sinal; a palavra continua no nome acessível.
        StatusWord.Visibility = Status is "warn" or "fail" or "skipped" ? Visibility.Visible : Visibility.Collapsed;
        RenderStatusIcon();
        StatusWord.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        AutomationProperties.SetName(TestButton, L10n.T("status.testnow"));
        AutomationProperties.SetName(HeaderButton, $"{Title}: {L10n.T(labelKey)}. {Summary}");
        AutomationProperties.SetName(this, $"{Title}: {L10n.T(labelKey)}. {Summary}");
    }


    /// <summary>
    /// Os ícones são vetoriais e partilhados com os outros ecrãs
    /// (Themes/Base.xaml): não dependem do tipo de letra do PC da loja.
    /// </summary>
    private void RenderStatusIcon()
    {
        StatusIconHost.Children.Clear();
        StatusIconHost.Children.Add(Status switch
        {
            "pass" => StatusIcon("IconPass", "SuccessTextBrush"),
            "warn" => StatusIcon("IconWarn", "WarningTextBrush"),
            "fail" => StatusIcon("IconFail", "FailBrush"),
            "skipped" => StatusIcon("IconSkip", "DimBrush"),
            _ => StatusIcon(Geometry.Parse("M8,7.5 L8,12.5 M8,3.8 L8,3.9"), "DimBrush"),
        });
    }

    internal static Path StatusIcon(string geometryKey, string brushKey)
    {
        var icon = StatusIcon((Geometry?)null, brushKey);
        icon.SetResourceReference(Path.DataProperty, geometryKey);
        return icon;
    }

    private static Path StatusIcon(Geometry? data, string brushKey)
    {
        var icon = new Path
        {
            Width = 16,
            Height = 16,
            Data = data,
            StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
        };
        icon.SetResourceReference(Shape.StrokeProperty, brushKey);
        return icon;
    }

    private void Header_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(Detail)) IsExpanded = !IsExpanded;
    }

    private void Test_Click(object sender, RoutedEventArgs e) =>
        TestRequested?.Invoke(this, EventArgs.Empty);
}
