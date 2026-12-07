using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Level5.AudioTool.Gui;

public sealed partial class MainWindow
{
    private const string EntryDragFormat = "application/x-lilac-awb-entry";
    private string _paletteColor = UiPalette.DefaultSeed;
    private Dictionary<string, int[]> _rowOrders = new(StringComparer.Ordinal);
    private int[] _savedColumnOrder = [];
    private (AwbEntryViewModel Entry, Point Point)? _rowDrag;
    private AwbEntryViewModel? _draggedEntry;
    private bool _restoringEntrySelection;
    private DataGridLength[] _defaultEntryWidths = [];
    private DataGridLength[] _defaultQueueWidths = [];

    private static bool TryReadPaletteColor(string? text, out Color color)
    {
        color = default;
        var hex = text?.Trim();
        return hex is { Length: 7 } && hex[0] == '#' && Color.TryParse(hex, out color);
    }

    private void AttachEntryDragging()
    {
        _defaultEntryWidths = AwbEntriesGrid.Columns.Select(column => column.Width).ToArray();
        _defaultQueueWidths = ReplacementQueueGrid.Columns.Select(column => column.Width).ToArray();
        AwbEntriesGrid.AddHandler(PointerPressedEvent, OnEntryDragPressed, RoutingStrategies.Tunnel);
        AwbEntriesGrid.AddHandler(PointerMovedEvent, OnEntryDragMoved, RoutingStrategies.Tunnel);
        AwbEntriesGrid.AddHandler(PointerReleasedEvent, (_, _) => _rowDrag = null, RoutingStrategies.Tunnel);
        AwbEntriesGrid.ColumnReordered += (_, _) => SavePreferences();
    }

    private static DataGridRow? EntryDragRow(object? source) =>
        source as DataGridRow ?? (source as Visual)?.FindAncestorOfType<DataGridRow>();

    private void OnEntryDragPressed(object? sender, PointerPressedEventArgs e)
    {
        _rowDrag = null;
        if (!_busy && !_publishing && e.GetCurrentPoint(AwbEntriesGrid).Properties.IsLeftButtonPressed &&
            EntryDragRow(e.Source)?.DataContext is AwbEntryViewModel entry)
            _rowDrag = (entry, e.GetPosition(AwbEntriesGrid));
    }

    private async void OnEntryDragMoved(object? sender, PointerEventArgs e)
    {
        if (_rowDrag is not { } drag || !e.GetCurrentPoint(AwbEntriesGrid).Properties.IsLeftButtonPressed)
            return;
        var delta = e.GetPosition(AwbEntriesGrid) - drag.Point;
        if (Math.Abs(delta.Y) < 7)
            return;

        _rowDrag = null;
        var data = new DataObject();
        data.Set(EntryDragFormat, drag.Entry.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        _draggedEntry = drag.Entry;
        try { await DragDrop.DoDragDrop(e, data, DragDropEffects.Move); }
        finally { _draggedEntry = null; }
    }

    private string RowOrderKey => _sourceAwbPath;

    private void ApplySavedRowOrder()
    {
        if (!_rowOrders.TryGetValue(RowOrderKey, out var saved))
            return;

        var positions = new Dictionary<int, int>(saved.Length);
        for (var index = 0; index < saved.Length; index++) positions.TryAdd(saved[index], index);
        _awbEntries.Sort((left, right) =>
        {
            var order = positions.GetValueOrDefault(left.Id, int.MaxValue)
                .CompareTo(positions.GetValueOrDefault(right.Id, int.MaxValue));
            return order != 0 ? order : left.Index.CompareTo(right.Index);
        });
    }

    private void MoveEntry(AwbEntryViewModel source, AwbEntryViewModel target, bool after)
    {
        if (source == target || !_awbEntries.Contains(source) || !_awbEntries.Contains(target))
            return;
        var displayed = AwbEntriesGrid.CollectionView?.OfType<AwbEntryViewModel>().ToList();
        if (displayed is null || !displayed.Remove(source) || !displayed.Contains(target))
            return;

        displayed.Insert(displayed.IndexOf(target) + (after ? 1 : 0), source);
        var visible = displayed.ToHashSet();
        var next = 0;
        for (var index = 0; index < _awbEntries.Count; index++)
            if (visible.Contains(_awbEntries[index])) _awbEntries[index] = displayed[next++];
        _rowOrders[RowOrderKey] = _awbEntries.Select(entry => entry.Id).ToArray();
        FilterEntries();
        SavePreferences();
    }

    private void RestoreDisplayOrder()
    {
        if (_savedColumnOrder.Length != AwbEntriesGrid.Columns.Count ||
            !_savedColumnOrder.Order().SequenceEqual(Enumerable.Range(0, AwbEntriesGrid.Columns.Count)))
            return;

        foreach (var index in Enumerable.Range(0, _savedColumnOrder.Length).OrderBy(i => _savedColumnOrder[i]))
            AwbEntriesGrid.Columns[index].DisplayIndex = _savedColumnOrder[index];
    }

    private void ResetDisplayPreferences()
    {
        _loadingPreferences = true;
        try
        {
            var defaults = new UserPreferences();
            _paletteColor = UiPalette.DefaultSeed;
            UiPalette.Apply(Color.Parse(_paletteColor));
            _rowOrders.Clear();
            _awbEntries.Sort((left, right) => left.Index.CompareTo(right.Index));
            _selectorModeIndex = defaults.SelectorModeIndex;
            _entryColumns = [true, true, false, true, true];
            _useTimeUnits = defaults.UseTimeUnits;
            _showAudioMetadata = defaults.ShowAudioMetadata;
            _keepHca = defaults.KeepHca;
            _keepReports = defaults.KeepReports;
            _useModSuffix = defaults.UseModSuffix;
            _lastSourceDirectory = "";
            _lastEntryExportDirectory = "";
            OutputDirectoryTextBox.Text = System.IO.Path.Combine(_dataRoot, "work");
            UiText.LanguageCode = defaults.Language;
            _savedColumnOrder = Enumerable.Range(0, AwbEntriesGrid.Columns.Count).ToArray();
            RestoreDisplayOrder();
            for (var i = 0; i < _defaultEntryWidths.Length; i++)
                AwbEntriesGrid.Columns[i].Width = _defaultEntryWidths[i];
            for (var i = 0; i < _defaultQueueWidths.Length; i++)
                ReplacementQueueGrid.Columns[i].Width = _defaultQueueWidths[i];

            EntrySearchBox.Text = "";
            FilterEntries();
            ApplyLocalization();
            UpdateLoopVisuals();
            LoopTimeline.InvalidateVisual();
            foreach (var item in _replacementQueue) item.RefreshLanguage();
            UpdateCommandPreview();
        }
        finally { _loadingPreferences = false; }
        SavePreferences();
    }
}
