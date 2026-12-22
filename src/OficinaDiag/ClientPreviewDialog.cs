using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using OficinaDiag.Reports;

namespace OficinaDiag;

/// <summary>
/// Pré-visualização nativa WPF do relatório do cliente — substitui o controlo
/// legado WebBrowser (IE/MSHTML) e oferece abertura no navegador predefinido
/// para inspeção final ou impressão em PDF.
/// </summary>
public sealed class ClientPreviewDialog : Window
{
    private readonly DeviceReport _report;
    private readonly DeliveryPlan? _comparison;
    private readonly StackPanel _previewContent = new();
    private readonly CheckBox _serial = new() { Content = L10n.T("share.serial") };
    private readonly CheckBox _notes = new() { Content = L10n.T("share.notes") };
    private readonly CheckBox _photos = new() { Content = L10n.T("share.photos") };
    private readonly CheckBox _restricted = new() { Content = L10n.T("share.restricted") };
    private readonly CheckBox _includeComparison = new() { Content = L10n.T("share.comparison"), IsChecked = true };
    private readonly TextBlock _openError = new()
    {
        FontSize = 12,
        Margin = new Thickness(0, 6, 0, 0),
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed,
    };
    private readonly List<string> _tempPreviewPaths = [];

    public string Html { get; private set; } = "";

    public ClientPreviewDialog(DeviceReport report, bool qr, DeliveryPlan? comparison = null)
    {
        _report = report;
        _comparison = comparison is { HasPrevious: true, Rows.Count: > 0 } ? comparison : null;
        Title = L10n.T("share.title");
        Width = 800;
        Height = 680;
        MaxWidth = SystemParameters.WorkArea.Width;
        MaxHeight = SystemParameters.WorkArea.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "BgBrush");
        SetResourceReference(ForegroundProperty, "FgBrush");

        var root = new DockPanel { Margin = new Thickness(16) };

        var options = new StackPanel();
        DockPanel.SetDock(options, Dock.Top);
        root.Children.Add(options);
        options.Children.Add(new TextBlock
        {
            Text = L10n.T("share.current"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
        });
        var hint = new TextBlock
        {
            Text = L10n.T("share.preview.hint"),
            FontSize = 12,
            Margin = new Thickness(0, 3, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
        options.Children.Add(hint);

        _openError.SetResourceReference(TextBlock.ForegroundProperty, "FailBrush");
        options.Children.Add(_openError);

        var checks = new WrapPanel { Margin = new Thickness(0, 10, 0, 10) };
        options.Children.Add(checks);
        var checkBoxes = _comparison is not null
            ? new[] { _serial, _notes, _photos, _restricted, _includeComparison }
            : new[] { _serial, _notes, _photos, _restricted };
        foreach (var check in checkBoxes)
        {
            check.SetResourceReference(ForegroundProperty, "FgBrush");
            check.Margin = new Thickness(0, 0, 14, 4);
            checks.Children.Add(check);
            check.Checked += (_, _) => Refresh();
            check.Unchecked += (_, _) => Refresh();
        }

        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        var openBrowser = new Button
        {
            Content = L10n.T("share.openbrowser"),
            MinWidth = 140,
        };
        openBrowser.SetResourceReference(StyleProperty, "TermButton");
        openBrowser.Click += (_, _) => OpenInBrowser();
        DockPanel.SetDock(openBrowser, Dock.Left);
        footer.Children.Add(openBrowser);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        footer.Children.Add(buttons);

        var cancel = new Button
        {
            Content = L10n.T("btn.cancel"),
            MinWidth = 90,
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true,
        };
        cancel.SetResourceReference(StyleProperty, "TermButton");
        cancel.Click += (_, _) => DialogResult = false;
        buttons.Children.Add(cancel);

        var accept = new Button
        {
            Content = L10n.T(qr ? "share.qr" : "share.save"),
            MinWidth = 110,
            IsDefault = true,
            Tag = "ativo",
        };
        accept.SetResourceReference(StyleProperty, "TermStageButton");
        accept.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(accept);

        var previewBorder = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(0),
        };
        previewBorder.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        previewBorder.SetResourceReference(Border.BorderBrushProperty, "LineBrush");

        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(18, 16, 18, 16),
            Content = _previewContent,
        };
        previewBorder.Child = scroller;
        root.Children.Add(previewBorder);

        Content = root;
        Loaded += (_, _) => Refresh();
        Closed += (_, _) => ScheduleTempCleanup();
    }

    private void Refresh()
    {
        var disclosure = new ReportBuilder.ClientDisclosure(
            _serial.IsChecked == true,
            _notes.IsChecked == true,
            _photos.IsChecked == true,
            _restricted.IsChecked == true);
        var activeComparison = _comparison is not null && _includeComparison.IsChecked == true
            ? _comparison
            : null;
        var lang = L10n.Current;
        Html = ReportBuilder.ToClientHtml(_report, disclosure, activeComparison, lang);
        var preview = ReportBuilder.BuildClientPreview(_report, disclosure, activeComparison, lang);
        RenderPreview(preview);
    }

    private void OpenInBrowser()
    {
        if (string.IsNullOrEmpty(Html)) Refresh();
        _openError.Visibility = Visibility.Collapsed;
        _openError.Text = "";
        try
        {
            var path = Path.Combine(Path.GetTempPath(), $"oficinadiag-preview-{Guid.NewGuid():N}.html");
            File.WriteAllText(path, Html);
            DeleteOldPreviews();
            _tempPreviewPaths.Add(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.AppLog.Write($"ClientPreviewDialog.OpenInBrowser: {ex.Message}");
            _openError.Text = L10n.F("log.err", ex.Message);
            _openError.Visibility = Visibility.Visible;
        }
    }

    private void DeleteOldPreviews()
    {
        for (var i = _tempPreviewPaths.Count - 1; i >= 0; i--)
        {
            try
            {
                if (File.Exists(_tempPreviewPaths[i])) File.Delete(_tempPreviewPaths[i]);
                _tempPreviewPaths.RemoveAt(i);
            }
            catch { /* navegador ainda a ler o ficheiro — tenta novamente ao fechar */ }
        }
    }

    private void ScheduleTempCleanup()
    {
        if (_tempPreviewPaths.Count == 0) return;
        var toDelete = _tempPreviewPaths.ToArray();
        _tempPreviewPaths.Clear();
        _ = Task.Run(async () =>
        {
            // Margem curta para o navegador acabar de carregar o ficheiro local antes de remover do %TEMP%.
            await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            foreach (var p in toDelete)
            {
                try { if (File.Exists(p)) File.Delete(p); } catch { }
            }
        });
    }

    private void RenderPreview(ReportBuilder.ClientPreviewData data)
    {
        _previewContent.Children.Clear();

        _previewContent.Children.Add(new TextBlock
        {
            Text = data.Title,
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap,
        });
        var meta = new TextBlock
        {
            Text = data.MetaLine,
            FontSize = 12.5,
            Margin = new Thickness(0, 4, 0, 14),
            TextWrapping = TextWrapping.Wrap,
        };
        meta.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
        _previewContent.Children.Add(meta);

        if (data.GradeLetter is not null)
        {
            var gradeBrush = data.GradeLetter switch
            {
                "A" => "SuccessTextBrush",
                "D" => "FailBrush",
                _ => "WarningTextBrush",
            };
            var gradeCard = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1.5),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 12),
            };
            gradeCard.SetResourceReference(Border.BackgroundProperty, "SubtleBrush");
            gradeCard.SetResourceReference(Border.BorderBrushProperty, gradeBrush);
            var stack = new StackPanel();
            var letter = new TextBlock
            {
                Text = data.GradeLabel ?? data.GradeLetter,
                FontSize = 18,
                FontWeight = FontWeights.Bold,
            };
            letter.SetResourceReference(TextBlock.ForegroundProperty, gradeBrush);
            stack.Children.Add(letter);
            if (!string.IsNullOrWhiteSpace(data.GradeVerdict))
            {
                var verdict = new TextBlock
                {
                    Text = data.GradeVerdict,
                    FontSize = 13,
                    Margin = new Thickness(0, 4, 0, 0),
                    TextWrapping = TextWrapping.Wrap,
                };
                verdict.SetResourceReference(TextBlock.ForegroundProperty, "FgBrush");
                stack.Children.Add(verdict);
            }
            gradeCard.Child = stack;
            _previewContent.Children.Add(gradeCard);
        }

        if (data.PartsValue is not null)
            AddKeyValueLine(data.PartsLabel ?? "", data.PartsValue);
        if (data.HealthValue is not null)
            AddKeyValueLine(data.HealthLabel ?? "", data.HealthValue);

        if (data.ComparisonRows.Count > 0 && data.ComparisonTitle is not null)
        {
            AddSectionHeading(data.ComparisonTitle, data.ComparisonSubtitle);
            foreach (var row in data.ComparisonRows)
                AddComparisonRow(row);
        }

        AddSectionHeading(data.ChecksTitle, null);
        if (data.Checks.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = L10n.T("share.preview.empty"),
                FontSize = 13,
                Margin = new Thickness(0, 4, 0, 8),
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
            _previewContent.Children.Add(empty);
        }
        else
        {
            foreach (var check in data.Checks)
                AddCheckRow(check);
        }

        if (data.MaintenanceTitle is not null
            && (data.MaintenanceActions.Count > 0 || data.MaintenanceDeltas.Count > 0))
        {
            AddSectionHeading(data.MaintenanceTitle, null);
            foreach (var action in data.MaintenanceActions)
                AddCheckRow(new ReportBuilder.ClientPreviewCheck(action.Label, action.StatusLabel, action.StatusKind, ""));
            foreach (var delta in data.MaintenanceDeltas)
                AddComparisonRow(new ReportBuilder.ClientPreviewComparisonRow(
                    delta.Label, delta.Before, delta.After, delta.Delta, delta.StatusKind));
        }

        if (data.NotesTitle is not null && !string.IsNullOrWhiteSpace(data.Notes))
        {
            AddSectionHeading(data.NotesTitle, null);
            _previewContent.Children.Add(new TextBlock
            {
                Text = data.Notes,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 10),
            });
        }

        if (data.ReadablePhotos > 0 || data.UnreadablePhotos > 0)
        {
            var summary = data.ReadablePhotos > 0
                ? L10n.F("chk.photos", data.ReadablePhotos)
                : "";
            if (!string.IsNullOrWhiteSpace(summary))
            {
                var p = new TextBlock
                {
                    Text = summary,
                    FontSize = 12.5,
                    Margin = new Thickness(0, 8, 0, 0),
                };
                p.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
                _previewContent.Children.Add(p);
            }
            if (!string.IsNullOrWhiteSpace(data.UnreadablePhotosMessage))
            {
                var warn = new TextBlock
                {
                    Text = data.UnreadablePhotosMessage,
                    FontSize = 12.5,
                    Margin = new Thickness(0, 4, 0, 0),
                    TextWrapping = TextWrapping.Wrap,
                };
                warn.SetResourceReference(TextBlock.ForegroundProperty, "WarningTextBrush");
                _previewContent.Children.Add(warn);
            }
        }

        var foot = new TextBlock
        {
            Text = data.Footer,
            FontSize = 11.5,
            Margin = new Thickness(0, 16, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        foot.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
        _previewContent.Children.Add(foot);
    }

    private void AddKeyValueLine(string label, string value)
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        panel.Children.Add(new TextBlock
        {
            Text = label + " ",
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
        });
        panel.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
        });
        _previewContent.Children.Add(panel);
    }

    private void AddSectionHeading(string title, string? subtitle)
    {
        var heading = new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 14, 0, subtitle is null ? 6 : 2),
        };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");
        _previewContent.Children.Add(heading);
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            var sub = new TextBlock
            {
                Text = subtitle,
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 6),
                TextWrapping = TextWrapping.Wrap,
            };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
            _previewContent.Children.Add(sub);
        }
    }

    private void AddCheckRow(ReportBuilder.ClientPreviewCheck row)
    {
        var grid = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });

        var label = new TextBlock { Text = row.Label, FontSize = 13, TextWrapping = TextWrapping.Wrap };
        var status = new TextBlock
        {
            Text = row.StatusLabel,
            FontSize = 13,
            FontWeight = row.StatusKind == "problem" ? FontWeights.Bold : FontWeights.SemiBold,
            Margin = new Thickness(8, 0, 8, 0),
        };
        status.SetResourceReference(TextBlock.ForegroundProperty, StatusBrushKey(row.StatusKind));
        var obs = new TextBlock { Text = row.Observation, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
        obs.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");

        Grid.SetColumn(status, 1);
        Grid.SetColumn(obs, 2);
        grid.Children.Add(label);
        grid.Children.Add(status);
        grid.Children.Add(obs);

        var border = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = grid };
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        _previewContent.Children.Add(border);
    }

    private void AddComparisonRow(ReportBuilder.ClientPreviewComparisonRow row)
    {
        var grid = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });

        var label = new TextBlock { Text = row.Label, FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        var before = new TextBlock { Text = row.Before, FontSize = 12.5, Margin = new Thickness(6, 0, 6, 0), TextWrapping = TextWrapping.Wrap };
        before.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
        var now = new TextBlock { Text = row.Now, FontSize = 12.5, Margin = new Thickness(6, 0, 6, 0), TextWrapping = TextWrapping.Wrap };
        var verdict = new TextBlock
        {
            Text = row.VerdictLabel,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        };
        verdict.SetResourceReference(TextBlock.ForegroundProperty, StatusBrushKey(row.StatusKind));

        Grid.SetColumn(before, 1);
        Grid.SetColumn(now, 2);
        Grid.SetColumn(verdict, 3);
        grid.Children.Add(label);
        grid.Children.Add(before);
        grid.Children.Add(now);
        grid.Children.Add(verdict);

        var border = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = grid };
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        _previewContent.Children.Add(border);
    }

    private static string StatusBrushKey(string kind) => kind switch
    {
        "ok" => "SuccessTextBrush",
        "attention" => "WarningTextBrush",
        "problem" => "FailBrush",
        _ => "DimBrush",
    };
}
