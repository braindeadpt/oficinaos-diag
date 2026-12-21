using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OficinaDiag;

public partial class MainWindow
{
    internal Func<Task<bool>>? CorujaCloseRequest { get => _corujaCloseRequest; set => _corujaCloseRequest = value; }
    private async Task<bool> ConfirmCorujaResetAsync(string message)
    {
        _corujaDismissOnTargetChange = true;
        try { return await ConfirmCorujaAsync(L10n.T("coruja.reset.title"), message, dismissOnClose: true); }
        finally { _corujaDismissOnTargetChange = false; }
    }
    internal async Task<bool> ConfirmCorujaAsync(string title, string message, bool dismissOnClose = false)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var panel = new StackPanel { MaxWidth = 560, Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock
        {
            Text = title, FontSize = 24, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        });
        panel.Children.Add(new TextBlock { Text = message, FontSize = 14, TextWrapping = TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 20, 0, 0) };
        var no = new Button { Content = L10n.Btn("recipe.confirm.no"), Style = (Style)FindResource("TermButton") };
        var yes = new Button { Content = L10n.Btn("recipe.confirm.yes.destructive"), Tag = "ativo",
            Style = (Style)FindResource("TermStageButton"), Margin = new Thickness(8, 0, 0, 0) };
        var previousClose = _corujaCloseRequest;
        _corujaCloseRequest = !dismissOnClose
            ? () => Task.FromResult(false)
            : () => { completion.TrySetResult(false); return Task.FromResult(true); };
        no.Click += (_, _) => completion.TrySetResult(false);
        yes.Click += (_, _) => completion.TrySetResult(true);
        buttons.Children.Add(no);
        buttons.Children.Add(yes);
        panel.Children.Add(buttons);
        var host = new Border { Background = (Brush)FindResource("PanelBrush"), CornerRadius = new CornerRadius(8),
            Child = panel, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        try
        {
            InstallScreen.ShowFlow(host);
            no.Focus();
            return await completion.Task;
        }
        finally { _corujaCloseRequest = previousClose; InstallScreen.HideFlow(); }
    }
}
