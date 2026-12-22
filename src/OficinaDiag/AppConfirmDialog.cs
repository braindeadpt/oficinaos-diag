using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace OficinaDiag;

/// <summary>
/// Diálogo de confirmação e aviso temático único (Claro/Escuro) — substitui
/// <see cref="MessageBox.Show"/> nativo na app mantendo acessibilidade por
/// teclado, contraste e enquadramento no monitor atual.
/// Nota: os 5 avisos nativos intercetados por hooks Win32 (#32770) no harness
/// UiShots/mutation-check (updater, falha repetida, token vazio, fecho da
/// bancada e paragem de receita em curso) mantêm-se em MessageBox até migração
/// dedicada do harness.
/// </summary>
public sealed class AppConfirmDialog : Window
{
    private MessageBoxResult _result = MessageBoxResult.Cancel;

    private AppConfirmDialog(Window? owner, string message, string title, MessageBoxButton buttons, bool warning)
    {
        Title = string.IsNullOrWhiteSpace(title) ? "OficinaOS Diag" : title;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 460;
        MinWidth = 340;
        ShowInTaskbar = false;

        if (owner is not null && owner.IsLoaded && owner.IsVisible)
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
        }

        SetResourceReference(BackgroundProperty, "BgBrush");
        SetResourceReference(ForegroundProperty, "FgBrush");

        var root = new DockPanel { Margin = new Thickness(20) };

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 12),
        };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var badge = new Border
        {
            Width = 8,
            Height = 22,
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        badge.SetResourceReference(Border.BackgroundProperty, warning ? "WarnBrush" : "AccentBrush");
        header.Children.Add(badge);

        var heading = new TextBlock
        {
            Text = Title,
            FontSize = 15.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "FgBrush");
        header.Children.Add(heading);

        var buttonBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0),
        };
        DockPanel.SetDock(buttonBar, Dock.Bottom);
        root.Children.Add(buttonBar);

        Button defaultButton;
        if (buttons == MessageBoxButton.OK)
        {
            _result = MessageBoxResult.OK;
            var close = MakeButton(L10n.T("btn.close"), MessageBoxResult.OK, primary: true, isDefault: true, isCancel: true);
            buttonBar.Children.Add(close);
            defaultButton = close;
        }
        else if (buttons == MessageBoxButton.YesNo)
        {
            _result = MessageBoxResult.No;
            var defaultNo = warning;
            var no = MakeButton(L10n.T("btn.no"), MessageBoxResult.No, primary: defaultNo, isDefault: defaultNo, isCancel: true);
            no.Margin = new Thickness(0, 0, 8, 0);
            var yes = MakeButton(L10n.T("btn.yes"), MessageBoxResult.Yes, primary: !defaultNo, isDefault: !defaultNo, isCancel: false);
            buttonBar.Children.Add(no);
            buttonBar.Children.Add(yes);
            defaultButton = defaultNo ? no : yes;
        }
        else
        {
            _result = MessageBoxResult.Cancel;
            var cancel = MakeButton(L10n.T("btn.cancel"), MessageBoxResult.Cancel, primary: true, isDefault: true, isCancel: true);
            cancel.Margin = new Thickness(0, 0, 8, 0);
            var no = MakeButton(L10n.T("btn.no"), MessageBoxResult.No, primary: false, isDefault: false, isCancel: false);
            no.Margin = new Thickness(0, 0, 8, 0);
            var yes = MakeButton(L10n.T("btn.yes"), MessageBoxResult.Yes, primary: false, isDefault: false, isCancel: false);
            buttonBar.Children.Add(cancel);
            buttonBar.Children.Add(no);
            buttonBar.Children.Add(yes);
            defaultButton = cancel;
        }

        var bodyScroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 360,
        };
        var bodyText = new TextBlock
        {
            Text = message,
            FontSize = 13.5,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 20,
        };
        bodyText.SetResourceReference(TextBlock.ForegroundProperty, "BodyDimBrush");
        bodyScroller.Content = bodyText;
        root.Children.Add(bodyScroller);

        Content = root;
        Loaded += (_, _) => defaultButton.Focus();
        SourceInitialized += (_, _) =>
        {
            var (w, h) = WindowMonitorHelper.GetWorkAreaSize(this);
            MaxWidth = Math.Min(540, Math.Max(340, w - 40));
            MaxHeight = Math.Max(260, h - 80);
            bodyScroller.MaxHeight = Math.Max(140, MaxHeight - 160);
        };
    }

    private Button MakeButton(string label, MessageBoxResult value, bool primary, bool isDefault, bool isCancel)
    {
        var btn = new Button
        {
            Content = label,
            MinWidth = 92,
            Padding = new Thickness(14, 7, 14, 7),
            IsDefault = isDefault,
            IsCancel = isCancel,
        };
        if (primary)
        {
            btn.Tag = "ativo";
            btn.SetResourceReference(StyleProperty, "TermStageButton");
        }
        else
        {
            btn.SetResourceReference(StyleProperty, "TermButton");
        }
        AutomationProperties.SetName(btn, label);
        btn.Click += (_, _) =>
        {
            _result = value;
            DialogResult = value is MessageBoxResult.Yes or MessageBoxResult.OK;
        };
        return btn;
    }

    public static void Info(Window? owner, string message, string title, bool warning = false)
    {
        var dlg = new AppConfirmDialog(owner, message, title, MessageBoxButton.OK, warning);
        dlg.ShowDialog();
    }

    public static bool Confirm(Window? owner, string message, string title, bool warning = false)
    {
        var dlg = new AppConfirmDialog(owner, message, title, MessageBoxButton.YesNo, warning);
        dlg.ShowDialog();
        return dlg._result == MessageBoxResult.Yes;
    }

    public static MessageBoxResult YesNoCancel(Window? owner, string message, string title, bool warning = false)
    {
        var dlg = new AppConfirmDialog(owner, message, title, MessageBoxButton.YesNoCancel, warning);
        dlg.ShowDialog();
        return dlg._result;
    }
}
