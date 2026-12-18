using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace OficinaDiag.Components;

/// <summary>
/// Linha expansível de estado — o utilizador vê o veredicto simples primeiro;
/// a explicação fica dentro da expansão. O número à esquerda é o mesmo do
/// marcador no PhoneMap; o estado continua sempre com ícone e palavra.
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
        SummaryText.Text = Summary;
        DetailText.Text = Detail;
        Row.BorderThickness = new Thickness(OuterBorder ? 1 : 0);
        DetailPanel.Visibility = IsExpanded && !string.IsNullOrWhiteSpace(Detail) ? Visibility.Visible : Visibility.Collapsed;
        TestButton.Visibility = ShowTestAction ? Visibility.Visible : Visibility.Collapsed;
        TestButton.Content = L10n.T("status.testnow");
        MarkerBadge.Visibility = MarkerNumber is null ? Visibility.Collapsed : Visibility.Visible;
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
        RenderStatusIcon();
        StatusWord.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        AutomationProperties.SetName(TestButton, L10n.T("status.testnow"));
        AutomationProperties.SetName(HeaderButton, $"{Title}: {L10n.T(labelKey)}. {Summary}");
        AutomationProperties.SetName(this, $"{Title}: {L10n.T(labelKey)}. {Summary}");
    }


    /// <summary>
    /// Os ícones são vetoriais: o triângulo cheio, o visto e a cruz não podem
    /// depender do tipo de letra symbol instalado no PC da loja.
    /// </summary>
    private void RenderStatusIcon()
    {
        StatusIconHost.Children.Clear();
        switch (Status)
        {
            case "pass":
            {
                var check = new Path
                {
                    Data = Geometry.Parse("M 4.2,8.4 L 7,11.2 L 12,4.8"),
                    StrokeThickness = 1.8,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                };
                check.SetResourceReference(Shape.StrokeProperty, "OnAccentBrush");
                var circle = new Border
                {
                    Width = 16,
                    Height = 16,
                    CornerRadius = new CornerRadius(8),
                    Child = check,
                };
                circle.SetResourceReference(Border.BackgroundProperty, "PassBrush");
                StatusIconHost.Children.Add(circle);
                break;
            }
            case "warn":
            {
                var canvas = new Canvas { Width = 16, Height = 16 };
                var triangle = new Path { Data = Geometry.Parse("M 8,1.5 L 15,14.5 H 1 Z") };
                triangle.SetResourceReference(Shape.FillProperty, "WarningTextBrush");
                var mark = new Path
                {
                    Data = Geometry.Parse("M 8,6 V 9.6"),
                    StrokeThickness = 1.6,
                    StrokeStartLineCap = PenLineCap.Round,
                };
                mark.SetResourceReference(Shape.StrokeProperty, "PanelBrush");
                var dot = new Ellipse { Width = 1.8, Height = 1.8 };
                dot.SetResourceReference(Shape.FillProperty, "PanelBrush");
                Canvas.SetLeft(dot, 7.1);
                Canvas.SetTop(dot, 11.4);
                canvas.Children.Add(triangle);
                canvas.Children.Add(mark);
                canvas.Children.Add(dot);
                StatusIconHost.Children.Add(canvas);
                break;
            }
            case "fail":
            {
                var cross = new Path
                {
                    Data = Geometry.Parse("M 4.5,4.5 L 11.5,11.5 M 11.5,4.5 L 4.5,11.5"),
                    StrokeThickness = 2.2,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                };
                cross.SetResourceReference(Shape.StrokeProperty, "FailBrush");
                StatusIconHost.Children.Add(cross);
                break;
            }
            case "skipped":
            {
                var dotted = new Grid { Width = 16, Height = 16 };
                var ellipse = new Ellipse
                {
                    StrokeThickness = 1.3,
                    StrokeDashArray = new DoubleCollection { 1.4, 1.4 },
                };
                ellipse.SetResourceReference(Shape.StrokeProperty, "DimBrush");
                dotted.Children.Add(ellipse);
                StatusIconHost.Children.Add(dotted);
                break;
            }
            default:
            {
                var info = new TextBlock
                {
                    Text = "i",
                    FontSize = 12,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                info.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
                StatusIconHost.Children.Add(info);
                break;
            }
        }
    }

    private void Header_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(Detail)) IsExpanded = !IsExpanded;
    }

    private void Test_Click(object sender, RoutedEventArgs e) =>
        TestRequested?.Invoke(this, EventArgs.Empty);
}
