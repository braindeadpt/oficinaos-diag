using System.Windows;
using System.Windows.Controls;

namespace OficinaDiag;

public sealed partial class RecipeLogDialog
{
    internal Task ShowEmbeddedAsync(Action<FrameworkElement> show, out Action dismiss)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        CloseBtn.Click -= Close_Click;
        CloseBtn.Click += (_, _) => { if (completion.TrySetResult(true)) Close(); };
        dismiss = () => { if (completion.TrySetResult(false)) Close(); };
        var content = Content as FrameworkElement ?? throw new InvalidOperationException();
        Content = null;
        var host = new ContentControl { Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch };
        foreach (System.Collections.DictionaryEntry entry in Resources)
            host.Resources[entry.Key] = entry.Value;
        try { show(host); }
        catch { Close(); throw; }
        return completion.Task;
    }
}
