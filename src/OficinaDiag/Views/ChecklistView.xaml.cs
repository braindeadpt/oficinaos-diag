using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using OficinaDiag.Components;
using OficinaDiag.Devices;
using OficinaDiag.Grading;

namespace OficinaDiag.Views;

/// <summary>
/// Checklist físico por zonas do DG-UX3. A escrita no relatório fica no Core;
/// este controlo só mantém seleção, marcas, notas por defeito e o aspeto vivo.
/// </summary>
public sealed partial class ChecklistView : UserControl
{
    private sealed class Row
    {
        public required ZoneChecklistItem Item { get; init; }
        public required Border Root { get; init; }
        public required Button Good { get; init; }
        public required Button Defect { get; init; }
        public required Button NotSeen { get; init; }
        public required Button NotApplicable { get; init; }
    }

    private readonly List<Row> _rows = [];
    private readonly Dictionary<string, int> _state = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _notes = new(StringComparer.OrdinalIgnoreCase);
    private DeviceReport? _report;
    private int _selectedIndex;
    private bool _loadingNote;

    public event EventHandler? Saved;

    public ChecklistView()
    {
        InitializeComponent();
        BuildRows();
        ApplyTexts();
        Loaded += (_, _) =>
        {
            L10n.Changed -= ApplyTexts;
            L10n.Changed += ApplyTexts;
        };
        Unloaded += (_, _) => L10n.Changed -= ApplyTexts;
    }

    public void SetReport(DeviceReport report, string deviceFamily)
    {
        _report = report;
        _state.Clear();
        _notes.Clear();
        foreach (var kv in report.ChecklistNotes) _notes[kv.Key] = kv.Value;
        foreach (var row in _rows)
        {
            if (report.Results.TryGetValue(row.Item.Key, out var check))
                _state[row.Item.Key] = ZoneChecklist.StateFrom(check);
            else
                _state[row.Item.Key] = 0;
        }
        FrontMap.DeviceFamily = deviceFamily;
        BackMap.DeviceFamily = deviceFamily;
        SaleBox.IsChecked = report.Purpose == "sale";
        var firstDefect = FirstDefectIndex();
        _selectedIndex = firstDefect >= 0 ? firstDefect : 0;
        RefreshAll();
    }

    private void ApplyTexts()
    {
        TitleText.Text = L10n.T("chk.title");
        DescText.Text = L10n.T("chk.zone.desc");
        FrontLabel.Text = L10n.T("chk.zone.front");
        BackLabel.Text = L10n.T("chk.zone.backside");
        MarkRestButton.Content = L10n.T("chk.zone.restgood");
        PhotoButton.Content = L10n.T("chk.zone.photo");
        SaveButton.Content = L10n.T("chk.zone.save");
        ShortcutsText.Text = L10n.T("chk.zone.shortcuts");
        SaleBox.Content = new TextBlock
        {
            Text = L10n.T("chk.zone.sale"),
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("TextBrush"),
        };
        AutomationProperties.SetName(MarkRestButton, L10n.T("chk.zone.restgood"));
        AutomationProperties.SetName(PhotoButton, L10n.T("chk.zone.photo"));
        AutomationProperties.SetName(SaveButton, L10n.T("chk.zone.save"));
        AutomationProperties.SetName(DefectNoteBox, L10n.T("chk.zone.note"));
        foreach (var row in _rows) UpdateRowText(row);
        RefreshAll();
    }

    private void BuildRows()
    {
        ZonesPanel.Children.Clear();
        _rows.Clear();
        foreach (var item in ZoneChecklist.Items)
        {
            var row = BuildRow(item, ZonesPanel.Children.Count > 0);
            ZonesPanel.Children.Add(row.Root);
            _rows.Add(row);
        }
    }

    private Row BuildRow(ZoneChecklistItem item, bool separator)
    {
        var root = new Border
        {
            Padding = new Thickness(14, 10, 14, 10),
            BorderThickness = new Thickness(0, separator ? 1 : 0, 0, 0),
            Cursor = Cursors.Hand,
        };
        root.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        // Etiquetas na largura natural, botões na que sobra: numa coluna Auto
        // o WrapPanel media-se com largura infinita — nunca quebrava e à
        // largura mínima comia as etiquetas todas e cortava o «Não se aplica».
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "FgBrush");
        var hint = new TextBlock { FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
        labels.Children.Add(title);
        labels.Children.Add(hint);
        grid.Children.Add(labels);

        var buttons = new WrapPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var good = MarkButton("chk.ok");
        var defect = MarkButton("chk.fail");
        var notSeen = MarkButton("chk.na");
        var notApplicable = MarkButton("chk.notapp");
        buttons.Children.Add(good);
        buttons.Children.Add(defect);
        buttons.Children.Add(notSeen);
        buttons.Children.Add(notApplicable);
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(buttons);
        root.Child = grid;

        var row = new Row
        {
            Item = item,
            Root = root,
            Good = good,
            Defect = defect,
            NotSeen = notSeen,
            NotApplicable = notApplicable,
        };
        root.MouseLeftButtonDown += (_, _) => SelectRow(IndexOf(row));
        good.Click += (_, _) => Mark(row, ChecklistMarks.Good);
        defect.Click += (_, _) => Mark(row, ChecklistMarks.Defect);
        notSeen.Click += (_, _) => Mark(row, ChecklistMarks.NotSeen);
        notApplicable.Click += (_, _) => Mark(row, ChecklistMarks.NotApplicable);
        UpdateRowText(row);
        return row;
    }

    private static Button MarkButton(string key) => new()
    {
        Content = L10n.T(key),
        MinWidth = key == "chk.notapp" ? 98 : 76,
        MinHeight = 34,
        Margin = new Thickness(5, 2, 0, 2),
        Padding = new Thickness(9, 5, 9, 5),
        FontSize = 12.5,
        FontWeight = FontWeights.SemiBold,
    };

    private void UpdateRowText(Row row)
    {
        if (row.Root.Child is not Grid grid || grid.Children[0] is not StackPanel labels) return;
        ((TextBlock)labels.Children[0]).Text = L10n.T(row.Item.TitleKey);
        ((TextBlock)labels.Children[1]).Text = L10n.T(row.Item.HintKey);
        row.Good.Content = L10n.T("chk.ok");
        row.Defect.Content = L10n.T("chk.fail");
        row.NotSeen.Content = L10n.T("chk.na");
        row.NotApplicable.Content = L10n.T("chk.notapp");
        AutomationProperties.SetName(row.Root, L10n.T(row.Item.TitleKey));
    }

    private int IndexOf(Row row) => _rows.IndexOf(row);

    private void SelectRow(int index)
    {
        _selectedIndex = Math.Clamp(index, 0, _rows.Count - 1);
        RefreshAll();
    }

    private void Mark(Row row, int value)
    {
        var index = IndexOf(row);
        _selectedIndex = index;
        ChecklistMarks.Toggle(_state, row.Item.Key, value);
        RefreshAll();
    }

    /// <summary>Atalhos B/D/N/A e ↑↓. Devolve true quando consumiu a tecla.</summary>
    public bool HandleKey(Key key)
    {
        if (_rows.Count == 0) return false;
        switch (key)
        {
            case Key.Up:
                SelectRow(_selectedIndex - 1);
                return true;
            case Key.Down:
                SelectRow(_selectedIndex + 1);
                return true;
            case Key.B:
                Mark(_rows[_selectedIndex], ChecklistMarks.Good);
                return true;
            case Key.D:
                Mark(_rows[_selectedIndex], ChecklistMarks.Defect);
                return true;
            case Key.N:
                Mark(_rows[_selectedIndex], ChecklistMarks.NotSeen);
                return true;
            case Key.A:
                Mark(_rows[_selectedIndex], ChecklistMarks.NotApplicable);
                return true;
            default:
                return false;
        }
    }

    private void RefreshAll()
    {
        foreach (var row in _rows) PaintRow(row);
        RefreshProgress();
        RefreshAspect();
        RefreshMarkers();
        RefreshNoteCard();
        RefreshPhotoCount();
    }

    private void PaintRow(Row row)
    {
        var state = _state.GetValueOrDefault(row.Item.Key);
        PaintMark(row.Good, state == ChecklistMarks.Good, "PassBrush");
        PaintMark(row.Defect, state == ChecklistMarks.Defect, "WarnBrush");
        PaintNeutral(row.NotSeen, state == ChecklistMarks.NotSeen);
        PaintNeutral(row.NotApplicable, state == ChecklistMarks.NotApplicable);

        var selected = _rows.IndexOf(row) == _selectedIndex;
        row.Root.BorderThickness = new Thickness(selected ? 3 : 0,
            _rows.IndexOf(row) == 0 ? 0 : 1, 0, 0);
        row.Root.BorderBrush = selected
            ? (Brush)FindResource("AccentTextBrush")
            : (Brush)FindResource("LineBrush");
        row.Root.Background = state == ChecklistMarks.Defect
            ? (Brush)FindResource("HoverBrush")
            : Brushes.Transparent;
    }

    private void PaintMark(Button button, bool active, string brushKey)
    {
        if (active)
        {
            button.Background = (Brush)FindResource(brushKey);
            button.BorderBrush = (Brush)FindResource(brushKey);
            button.Foreground = (Brush)FindResource("OnAccentBrush");
        }
        else
        {
            button.Background = (Brush)FindResource("PanelBrush");
            button.BorderBrush = (Brush)FindResource("FaintBrush");
            button.Foreground = (Brush)FindResource("BodyDimBrush");
        }
    }

    private void PaintNeutral(Button button, bool active)
    {
        button.Background = (Brush)FindResource(active ? "AccentSoftBrush" : "PanelBrush");
        button.BorderBrush = (Brush)FindResource(active ? "AccentTextBrush" : "FaintBrush");
        button.Foreground = (Brush)FindResource(active ? "AccentTextBrush" : "BodyDimBrush");
    }

    private void RefreshProgress()
    {
        var done = ZoneChecklist.EvaluatedCount(_state);
        ProgressText.Text = L10n.F("chk.zone.progress", done, ZoneChecklist.Items.Length);
        ProgressBar.Maximum = ZoneChecklist.Items.Length;
        ProgressBar.Value = done;
    }

    private void RefreshAspect()
    {
        var marks = new List<AspectMark>();
        foreach (var row in _rows)
        {
            var state = _state.GetValueOrDefault(row.Item.Key);
            var inspection = state switch
            {
                ChecklistMarks.Good => AspectInspectionState.Good,
                ChecklistMarks.Defect => AspectInspectionState.Defect,
                ChecklistMarks.NotApplicable => AspectInspectionState.NotApplicable,
                _ => (AspectInspectionState?)null,
            };
            if (inspection is { } value)
                marks.Add(new AspectMark(row.Item.Zone, value,
                    (AspectDefectSeverity)row.Item.Weight));
        }
        var grade = GradeCalculator.Aspect(marks);
        AspectGradeText.Text = L10n.F("chk.zone.aspect", grade.Letter);
        var missing = ZoneChecklist.Items.Length - ZoneChecklist.EvaluatedCount(_state);
        var note = _rows.Select(r => r.Item.Key)
            .Where(k => _state.GetValueOrDefault(k) == ChecklistMarks.Defect)
            .Select(k => _notes.TryGetValue(k, out var n) ? n.Trim() : "")
            .FirstOrDefault(n => n.Length > 0);
        AspectDetailText.Text = note ?? (missing > 0
            ? L10n.F("chk.zone.aspect.missing", missing)
            : L10n.T("chk.zone.aspect.done"));
    }

    private void RefreshMarkers()
    {
        List<PhoneMapMarker> front = [];
        List<PhoneMapMarker> back = [];
        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            if (_state.GetValueOrDefault(row.Item.Key) != ChecklistMarks.Defect) continue;
            var marker = new PhoneMapMarker(row.Item.Zone, i + 1, L10n.T(row.Item.TitleKey));
            (row.Item.ShowBack ? back : front).Add(marker);
        }
        FrontMap.Markers = front;
        BackMap.Markers = back;
    }

    private void RefreshNoteCard()
    {
        if (_rows.Count == 0) return;
        var row = _rows[_selectedIndex];
        var isDefect = _state.GetValueOrDefault(row.Item.Key) == ChecklistMarks.Defect;
        NoteCard.Visibility = isDefect ? Visibility.Visible : Visibility.Collapsed;
        if (!isDefect) return;
        NoteLabel.Text = L10n.F("chk.zone.note", L10n.T(row.Item.TitleKey).ToLowerInvariant());
        _loadingNote = true;
        DefectNoteBox.Text = _notes.TryGetValue(row.Item.Key, out var note) ? note : "";
        _loadingNote = false;
    }

    private void DefectNote_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loadingNote || _rows.Count == 0) return;
        var key = _rows[_selectedIndex].Item.Key;
        var text = DefectNoteBox.Text.Trim();
        if (text.Length == 0) _notes.Remove(key);
        else _notes[key] = text;
        RefreshAspect();
    }

    private void MarkRest_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _rows)
            if (_state.GetValueOrDefault(row.Item.Key) == 0)
                _state[row.Item.Key] = ChecklistMarks.Good;
        RefreshAll();
    }

    private void Photo_Click(object sender, RoutedEventArgs e)
    {
        if (_report is null) return;
        var dlg = new OpenFileDialog
        {
            Filter = "Fotos|*.jpg;*.jpeg;*.png;*.webp",
            Multiselect = true,
        };
        if (dlg.ShowDialog() != true) return;
        foreach (var file in dlg.FileNames)
            if (!_report.PhotoPaths.Contains(file))
                _report.PhotoPaths.Add(file);
        RefreshPhotoCount();
    }

    private void RefreshPhotoCount() =>
        PhotoCount.Text = _report is null || _report.PhotoPaths.Count == 0
            ? "" : L10n.F("chk.photos", _report.PhotoPaths.Count);

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_report is null) return;
        ChecklistMarks.ApplyZones(_report, _state, _notes, item => L10n.T(item.TitleKey));
        _report.Purpose = SaleBox.IsChecked == true ? "sale" : null;
        Saved?.Invoke(this, EventArgs.Empty);
    }

    private int FirstDefectIndex()
    {
        for (var i = 0; i < _rows.Count; i++)
            if (_state.GetValueOrDefault(_rows[i].Item.Key) == ChecklistMarks.Defect) return i;
        return -1;
    }
}
