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
        public required TextBlock Title { get; init; }
        public required TextBlock Hint { get; init; }
        public required bool FirstInSection { get; init; }
        public required Button Good { get; init; }
        public required Button Defect { get; init; }
        public required Button NotSeen { get; init; }
        public required Button NotApplicable { get; init; }
    }

    private readonly List<Row> _rows = [];
    private TextBlock? _exteriorHeader;
    private TextBlock? _interiorHeader;
    private readonly Dictionary<string, int> _state = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _notes = new(StringComparer.OrdinalIgnoreCase);
    private DeviceReport? _report;
    private int _selectedIndex;
    private bool _loadingNote;
    private string _savedState = "";
    private List<string> _draftPhotos = [];
    private List<string> _restMarked = [];
    private string _deviceFamily = "";

    private string StateSnapshot() => System.Text.Json.JsonSerializer.Serialize(new
    {
        State = _state.OrderBy(p => p.Key).ToArray(),
        Notes = _notes.OrderBy(p => p.Key).ToArray(),
        Sale = SaleBox.IsChecked == true,
        Photos = _draftPhotos.ToArray()
    });

    public bool IsDirty => _report is not null && StateSnapshot() != _savedState;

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
        _deviceFamily = deviceFamily;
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
        _restMarked.Clear();
        var firstDefect = FirstDefectIndex();
        _selectedIndex = firstDefect >= 0 ? firstDefect : 0;
        _draftPhotos = report.PhotoPaths.ToList();
        MarkRestButton.Content = L10n.T("chk.zone.restgood");
        RefreshAll();
        _savedState = StateSnapshot();
    }

    public void DiscardDraft()
    {
        if (_report is null) return;
        var family = _deviceFamily;
        SetReport(_report, family);
    }

    private void Layout_Changed(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 850;
        SideColumn.Width = new GridLength(narrow ? 0 : 250);
        GapColumn.Width = new GridLength(narrow ? 0 : 28);
        LayoutGrid.RowDefinitions[1].Height = narrow ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        LayoutGrid.RowDefinitions[2].Height = narrow ? GridLength.Auto : new GridLength(0);
        LayoutGrid.RowDefinitions[3].Height = narrow ? GridLength.Auto : new GridLength(0);
        Grid.SetRow(ProgressPanel, narrow ? 1 : 0);
        Grid.SetColumn(ProgressPanel, 2);
        Grid.SetColumn(HeaderPanel, narrow ? 2 : 0);
        Grid.SetRow(MapPanel, narrow ? 3 : 1);
        Grid.SetColumn(MapPanel, narrow ? 2 : 0);
        Grid.SetRow(ChecksPanel, narrow ? 2 : 1);
    }

    private void ApplyTexts()
    {
        TitleText.Text = L10n.T("chk.title");
        DescText.Text = L10n.T("chk.zone.desc");
        FrontLabel.Text = L10n.T("chk.zone.front");
        BackLabel.Text = L10n.T("chk.zone.backside");
        MarkRestButton.Content = L10n.T(_restMarked.Count > 0 ? "chk.undoRest" : "chk.zone.restgood");
        PhotoButton.Content = L10n.T("chk.zone.photo");
        SaveButton.Content = L10n.T("chk.zone.save");
        ShortcutsText.Text = L10n.T("chk.zone.shortcuts");
        if (_exteriorHeader is not null) _exteriorHeader.Text = L10n.T("chk.zone.sec.exterior");
        if (_interiorHeader is not null) _interiorHeader.Text = L10n.T("chk.zone.sec.interior");
        var sale = new TextBlock { Text = L10n.T("chk.zone.sale"), TextWrapping = TextWrapping.Wrap };
        sale.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        SaleBox.Content = sale;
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
        _exteriorHeader = AddSectionHeader(first: true);
        AddSectionRows(ZoneChecklist.ExteriorItems);
        _interiorHeader = AddSectionHeader(first: false);
        AddSectionRows(ZoneChecklist.InteriorItems);
    }

    private TextBlock AddSectionHeader(bool first)
    {
        var label = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
        var header = new Border
        {
            Padding = new Thickness(14, 8, 14, 8),
            BorderThickness = new Thickness(0, first ? 0 : 1, 0, 1),
            CornerRadius = first ? new CornerRadius(7, 7, 0, 0) : new CornerRadius(0),
            Child = label,
        };
        header.SetResourceReference(Border.BackgroundProperty, "SubtleBrush");
        header.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        ZonesPanel.Children.Add(header);
        return label;
    }

    private void AddSectionRows(ZoneChecklistItem[] items)
    {
        for (var i = 0; i < items.Length; i++)
        {
            var row = BuildRow(items[i], firstInSection: i == 0);
            ZonesPanel.Children.Add(row.Root);
            _rows.Add(row);
        }
    }

    private Row BuildRow(ZoneChecklistItem item, bool firstInSection)
    {
        var root = new Border
        {
            Padding = new Thickness(14, 10, 14, 10),
            BorderThickness = new Thickness(0, firstInSection ? 0 : 1, 0, 0),
            Cursor = Cursors.Hand,
        };
        root.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        // Etiquetas na largura natural, botões na que sobra: numa coluna Auto
        // o WrapPanel media-se com largura infinita — nunca quebrava e à
        // largura mínima comia as etiquetas todas e cortava o «Não se aplica».
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "FgBrush");
        var hint = new TextBlock { FontSize = 13, Margin = new Thickness(0, 2, 0, 0) };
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
        grid.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 620;
            Grid.SetColumnSpan(labels, narrow ? 2 : 1);
            Grid.SetRow(buttons, narrow ? 1 : 0);
            Grid.SetColumn(buttons, narrow ? 0 : 1);
            Grid.SetColumnSpan(buttons, narrow ? 2 : 1);
            buttons.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            buttons.Margin = narrow ? new Thickness(-5, 6, 0, 0) : default;
        };
        root.Child = grid;

        var row = new Row
        {
            Item = item,
            Root = root,
            Title = title,
            Hint = hint,
            FirstInSection = firstInSection,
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
        Style = (Style)Application.Current.FindResource("TermButton"),
        Content = L10n.T(key),
        MinWidth = key == "chk.notapp" ? 98 : 76,
        MinHeight = 34,
        Margin = new Thickness(5, 2, 0, 2),
        Padding = new Thickness(9, 5, 9, 5),
        FontSize = 13,
        FontWeight = FontWeights.SemiBold,
    };

    private void UpdateRowText(Row row)
    {
        row.Title.Text = L10n.T(row.Item.TitleKey);
        row.Hint.Text = L10n.T(row.Item.HintKey);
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
        _restMarked.Clear();
        MarkRestButton.Content = L10n.T("chk.zone.restgood");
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
        var criticalDefect = row.Item.Weight >= 2 && state == ChecklistMarks.Defect;
        PaintMark(row.Good, state == ChecklistMarks.Good, "PassBrush");
        PaintMark(row.Defect, state == ChecklistMarks.Defect,
            row.Item.Weight >= 2 ? "FailBrush" : "WarnBrush");
        PaintNeutral(row.NotSeen, state == ChecklistMarks.NotSeen);
        PaintNeutral(row.NotApplicable, state == ChecklistMarks.NotApplicable);
        row.Hint.SetResourceReference(TextBlock.ForegroundProperty,
            criticalDefect ? "FailBrush" : "DimBrush");

        var selected = _rows.IndexOf(row) == _selectedIndex;
        row.Root.BorderThickness = new Thickness(selected ? 3 : 0,
            row.FirstInSection ? 0 : 1, 0, 0);
        // A marca lateral ocupa parte da margem: o texto não se desloca.
        row.Root.Padding = new Thickness(selected ? 11 : 14, 10, 14, 10);
        row.Root.SetResourceReference(Border.BorderBrushProperty, selected ? "AccentTextBrush" : "LineBrush");
        if (state == ChecklistMarks.Defect) row.Root.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
        else row.Root.Background = Brushes.Transparent;
    }

    private void PaintMark(Button button, bool active, string brushKey)
    {
        if (active)
        {
            button.SetResourceReference(Control.BackgroundProperty, brushKey);
            button.SetResourceReference(Control.BorderBrushProperty, brushKey);
            button.SetResourceReference(Control.ForegroundProperty, "OnAccentBrush");
        }
        else
        {
            button.SetResourceReference(Control.BackgroundProperty, "PanelBrush");
            button.SetResourceReference(Control.BorderBrushProperty, "FaintBrush");
            button.SetResourceReference(Control.ForegroundProperty, "BodyDimBrush");
        }
    }

    private void PaintNeutral(Button button, bool active)
    {
        button.SetResourceReference(Control.BackgroundProperty, active ? "AccentSoftBrush" : "PanelBrush");
        button.SetResourceReference(Control.BorderBrushProperty, active ? "AccentTextBrush" : "FaintBrush");
        button.SetResourceReference(Control.ForegroundProperty, active ? "AccentTextBrush" : "BodyDimBrush");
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
        AspectGradeText.Text = L10n.F("chk.zone.aspect", grade.Letter == "—" ? "?" : grade.Letter);
        var missing = ZoneChecklist.ExteriorItems.Length - ZoneChecklist.EvaluatedExteriorCount(_state);
        var note = _rows.Select(r => r.Item.Key)
            .Where(k => _state.GetValueOrDefault(k) == ChecklistMarks.Defect)
            .Select(k => _notes.TryGetValue(k, out var n) ? n.Trim() : "")
            .FirstOrDefault(n => n.Length > 0);
        AspectDetailText.Text = note ?? (missing > 0
            ? L10n.F("chk.zone.aspect.missing", missing)
            : L10n.T("chk.zone.aspect.done"));
        var hasCriticalDefect = _rows.Any(r =>
            r.Item.Weight >= 2 && _state.GetValueOrDefault(r.Item.Key) == ChecklistMarks.Defect);
        CriticalAlertText.Text = hasCriticalDefect ? L10n.T("chk.zone.liquid.alert") : "";
        CriticalAlertText.Visibility = hasCriticalDefect ? Visibility.Visible : Visibility.Collapsed;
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
        if (_restMarked.Count > 0)
        {
            foreach (var key in _restMarked) _state[key] = 0;
            _restMarked.Clear();
            MarkRestButton.Content = L10n.T("chk.zone.restgood");
            RefreshAll();
            return;
        }
        foreach (var row in _rows)
            if (_state.GetValueOrDefault(row.Item.Key) == 0)
            {
                _state[row.Item.Key] = ChecklistMarks.Good;
                _restMarked.Add(row.Item.Key);
            }
        MarkRestButton.Content = L10n.T(_restMarked.Count > 0 ? "chk.undoRest" : "chk.zone.restgood");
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
            if (!_draftPhotos.Contains(file))
                _draftPhotos.Add(file);
        RefreshPhotoCount();
    }

    private void RefreshPhotoCount() =>
        PhotoCount.Text = _report is null || _draftPhotos.Count == 0
            ? "" : L10n.F("chk.photos", _draftPhotos.Count);

    private void Save_Click(object sender, RoutedEventArgs e)
        => SaveDraft();

    public void SaveDraft()
    {
        if (_report is null) return;
        ChecklistMarks.ApplyZones(_report, _state, _notes, item => L10n.T(item.TitleKey));
        _report.Purpose = SaleBox.IsChecked == true ? "sale" : null;
        _report.PhotoPaths.Clear();
        _report.PhotoPaths.AddRange(_draftPhotos);
        _savedState = StateSnapshot();
        Saved?.Invoke(this, EventArgs.Empty);
    }

    private int FirstDefectIndex()
    {
        for (var i = 0; i < _rows.Count; i++)
            if (_state.GetValueOrDefault(_rows[i].Item.Key) == ChecklistMarks.Defect) return i;
        return -1;
    }
}
