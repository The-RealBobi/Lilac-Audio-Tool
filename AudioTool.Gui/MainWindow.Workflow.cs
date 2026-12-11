using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Level5.AudioTool.Gui;

public sealed partial class MainWindow
{
    private string? _lastExportFolder;
    private bool _busy;
    private bool _closeConfirmed;
    private bool _confirmingClose;
    private bool _loadingReplacement;
    private bool _restoringLoop;

    private static string Local(string english, string spanish) => UiText.LanguageCode == "es" ? spanish : english;
    private bool HasSpecialChange => _newEntryRequest is not null || _redirectEntryRequest is not null;
    private bool HasPendingChanges => _replacementQueue.Count > 0 || _pendingCueActions.Count > 0 || HasSpecialChange;

    private void ShowStatus(string text)
    {
        StatusText.Text = text;
        StatusBar.IsVisible = !string.IsNullOrWhiteSpace(text);
    }

    private void OnOpenExportFolderClick(object? sender, RoutedEventArgs e)
    {
        if (_lastExportFolder is { } folder && Directory.Exists(folder))
            OpenWithSystemPlayer(folder);
    }

    private void ClearPendingChanges()
    {
        if (_loopEditorItem is not null)
            ClearPreview();
        _replacementQueue.Clear();
        _newEntryRequest = null;
        _redirectEntryRequest = null;
        _pendingCueActions.Clear();
        ReplacementQueueGrid.SelectedItem = null;
        UpdateCommandPreview();
    }

    private bool CanQueueSpecialChange()
    {
        if (!HasSpecialChange)
            return true;

        ShowStatus(Local("Save or remove the pending addition or redirect first.",
            "Guarda o quita el alta o la redirección pendiente primero."));
        return false;
    }

    private void ClearPreview()
    {
        StopPlayback();
        ReleaseStreamingPreview();
        _previewEntryId = null;
        _loopEditorItem = null;
        _playerSourcePath = null;
        ApplyWavInfo(null);
        UpdateSourceLabel();
    }

    private void UpdateSourceLabel()
    {
        if (_previewEntryId is not int id || _awbEntries.FirstOrDefault(entry => entry.Id == id) is not { } entry)
        {
            SourceText.Text = Local("No audio loaded", "No hay audio cargado");
            return;
        }
        var pending = _loopEditorItem is null ? Local("Original", "Original") : Local("Replacement", "Sustitución");
        SourceText.Text = $"{entry.PrimaryCue} ({pending})";
    }

    private void UpdateLoopTimeFields()
    {
        LoopStartBox.IsVisible = LoopEndBox.IsVisible = !_useTimeUnits;
        LoopStartTime.IsVisible = LoopEndTime.IsVisible = _useTimeUnits;
        LoopStartTime.Text = PlaybackTimeline.FormatClock(_wavSampleRate > 0 ? (double)(LoopStartBox.Value ?? 0) / _wavSampleRate : 0);
        LoopEndTime.Text = PlaybackTimeline.FormatClock(_wavSampleRate > 0 ? (double)(LoopEndBox.Value ?? 0) / _wavSampleRate : 0);
    }

    private void OnLoopTimeLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox field) CommitLoopTime(field);
    }

    private void OnLoopTimeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox field)
        {
            CommitLoopTime(field);
            e.Handled = true;
        }
    }

    private void CommitLoopTime(TextBox field)
    {
        if (!_useTimeUnits || _wavSampleRate <= 0 || !field.IsEnabled)
            return;
        var counter = field == LoopStartTime ? LoopStartBox : LoopEndBox;
        if (field.Text == PlaybackTimeline.FormatClock((double)(counter.Value ?? 0) / _wavSampleRate))
            return;

        var parts = field.Text?.Trim().Replace(',', '.').Split(':') ?? [];
        if (parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) &&
            decimal.TryParse(parts[1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds) &&
            seconds is >= 0 and < 60 && Math.Round((minutes * 60m + seconds) * _wavSampleRate) <= _wavSamples)
            counter.Value = Math.Round((minutes * 60m + seconds) * _wavSampleRate);
        else
            ShowStatus(Local("Enter a time within the audio range using m:ss.mmm.", "Introduce un tiempo dentro del audio en formato m:ss.mmm."));
        UpdateLoopTimeFields();
    }

    private async Task ShowLogAsync(Window owner)
    {
        var close = new Button { Content = Local("Close", "Cerrar"), IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right };
        var body = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(close, Dock.Bottom);
        body.Children.Add(close);
        body.Children.Add(new TextBox { Text = _log.ToString(), IsReadOnly = true, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        var dialog = new Window { Title = UiText.Current.Operation, Width = 690, Height = 440,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = body };
        close.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(owner);
    }

    private async Task<bool> ConfirmLeaveBankAsync()
    {
        if (!HasPendingChanges)
            return true;

        var cancel = new Button { Content = UiText.Current.Cancel, IsCancel = true };
        var discard = new Button { Content = Local("Discard", "Descartar") };
        var save = new Button { Content = UiText.Current.Save, IsDefault = true };
        var dialog = new Window
        {
            Title = Local("Pending changes", "Cambios pendientes"),
            Width = 460, CanResize = false, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(18), Spacing = 14,
                Children =
                {
                    new TextBlock { Text = Local("Save the changes to this bank?", "¿Guardar los cambios de este banco?") },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                        HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, discard, save } }
                }
            }
        };
        cancel.Click += (_, _) => dialog.Close("cancel");
        discard.Click += (_, _) => dialog.Close("discard");
        save.Click += (_, _) => dialog.Close("save");
        var decision = await dialog.ShowDialog<string?>(this);
        if (decision == "discard")
        {
            ClearPendingChanges();
            return true;
        }
        return decision == "save" && await SaveBankAsync();
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _closeConfirmed || (!_busy && !_publishing && !HasPendingChanges))
            return;

        e.Cancel = true;
        if (_busy || _publishing || _confirmingClose)
            return;

        _confirmingClose = true;
        try
        {
            if (await ConfirmLeaveBankAsync())
            {
                _closeConfirmed = true;
                Close();
            }
        }
        finally
        {
            _confirmingClose = false;
        }
    }

    private void OnEntrySearchChanged(object? sender, TextChangedEventArgs e) => FilterEntries();

    private void FilterEntries()
    {
        if (!_uiReady)
            return;

        var selected = AwbEntriesGrid.SelectedItem as AwbEntryViewModel;
        var query = EntrySearchBox.Text?.Trim() ?? "";
        var filtered = query.Length == 0 ? _awbEntries.AsEnumerable() : _awbEntries.Where(entry =>
            entry.Id.ToString().Contains(query, StringComparison.Ordinal) ||
            entry.Index.ToString().Contains(query, StringComparison.Ordinal) ||
            entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            entry.CueNames.Any(name => name.Contains(query, StringComparison.OrdinalIgnoreCase)));
        var entries = filtered.ToArray();
        _restoringEntrySelection = true;
        try
        {
            AwbEntriesGrid.ItemsSource = entries;
            if (selected is not null && entries.Contains(selected))
                AwbEntriesGrid.SelectedItem = selected;
            else if (selected is not null)
                ClearPreview();
        }
        finally { _restoringEntrySelection = false; }

        FilterMessage.IsVisible = _awbEntries.Count > 0 && entries.Length == 0;
        FilterMessage.Text = Local("No matching entries", "No hay entradas que coincidan");
        UpdateCommandPreview();
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || AwbEntriesGrid.ItemsSource?.OfType<AwbEntryViewModel>().FirstOrDefault() is not { } entry)
            return;
        AwbEntriesGrid.SelectedItem = entry;
        AwbEntriesGrid.ScrollIntoView(entry, null);
        AwbEntriesGrid.Focus();
        e.Handled = true;
    }

    private async void OnOriginalClick(object? sender, RoutedEventArgs e)
    {
        var entry = AwbEntriesGrid.SelectedItem as AwbEntryViewModel
            ?? _awbEntries.FirstOrDefault(candidate => candidate.Id == _previewEntryId);
        if (!_busy && entry is not null)
            await PreviewAwbEntryAsync(entry, autoPlay: true);
    }

    private async void OnReplacementClick(object? sender, RoutedEventArgs e)
    {
        var id = (AwbEntriesGrid.SelectedItem as AwbEntryViewModel)?.Id;
        if (!_busy && _replacementQueue.FirstOrDefault(item => item.Entry == id) is { } item)
            await PreviewReplacementAsync(item, autoPlay: true);
    }

    private bool HasCueChange(int id)
    {
        if (!_pendingCueActions.Any(action => action.AwbId == id))
            return false;
        ShowStatus(Local("Remove the pending name change for this entry first.",
            "Quita primero el cambio de nombre pendiente de esta entrada."));
        return true;
    }

    private bool CanQueueBankEdit()
    {
        if (_redirectEntryRequest is null)
            return true;

        ShowStatus(Local("Save or remove the pending redirect before editing the bank.",
            "Guarda o quita la redirección pendiente antes de editar el banco."));
        return false;
    }

    private async Task<bool> ConfirmActionAsync(string title, string message, string action)
    {
        var accept = new Button { Content = action };
        var content = new StackPanel { Spacing = 10,
            Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap } } };
        var dialog = CreateOptionsDialog(title, content, accept, UiText.Current.Cancel);
        accept.Click += (_, _) => dialog.Close(true);
        return await dialog.ShowDialog<bool>(this);
    }

    private Task<bool> ConfirmRedirectAsync(string name) => ConfirmActionAsync(
        Local("Redirect cue", "Redirigir referencia"),
        Local($"“{name}” already exists. Link it to the new audio?", $"«{name}» ya existe. ¿Vincularlo al audio nuevo?"),
        Local("Redirect", "Redirigir"));

    private Task<bool> ConfirmClearChangesAsync() => ConfirmActionAsync(
        Local("Discard changes", "Descartar cambios"),
        Local("Discard all pending changes in this bank?", "¿Descartar todos los cambios pendientes de este banco?"),
        Local("Discard", "Descartar"));

    private async Task<string?> PickCueNameAsync(AwbEntryViewModel entry)
    {
        var names = entry.CueNames.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().ToArray();
        if (names.Length <= 1)
            return names.FirstOrDefault() ?? entry.Name;

        var choice = new ComboBox { ItemsSource = names, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var accept = new Button { Content = UiText.Current.Accept, IsDefault = true };
        var content = new StackPanel { Spacing = 8, Children =
        {
            new TextBlock { Text = Local("Choose which name to edit", "Elige qué nombre editar") }, choice
        }};
        var dialog = CreateOptionsDialog(Local("Cue name", "Nombre asociado"), content, accept, UiText.Current.Cancel);
        accept.Click += (_, _) => dialog.Close(true);
        return await dialog.ShowDialog<bool>(this) ? choice.SelectedItem as string : null;
    }

    private async Task QueueReplacementAsync(AwbEntryViewModel entry, string path)
    {
        if (_busy || _publishing || !CanQueueBankEdit() || !_awbEntries.Contains(entry))
            return;

        if (_pendingCueActions.Any(action => action.AwbId == entry.Id && action.Kind == "delete"))
        {
            ShowStatus(Local("Remove the pending deletion before replacing this audio.",
                "Quita la eliminación pendiente antes de reemplazar este audio."));
            return;
        }

        var existing = _replacementQueue.FirstOrDefault(item => item.Entry == entry.Id);
        if (existing is not null && !await ConfirmActionAsync(UiText.Current.Replace,
            Local($"Replace the pending audio for {entry.PrimaryCue} (ID {entry.Id})?",
                $"¿Sustituir el audio pendiente de {entry.PrimaryCue} (ID {entry.Id})?"), UiText.Current.Replace))
            return;

        await RunBusyAsync(async () =>
        {
            ClearPreview();
            await LoadWavInfoAsync(path);
            if (_wavSamples <= 0)
            {
                ShowStatus(Local("Could not read the replacement audio.", "No se pudo leer el audio de reemplazo."));
                return;
            }
            var loop = CurrentLoopSnapshot();
            var item = new ReplacementQueueItem(entry.Id, entry.PrimaryCue, path, loop.Mode, loop.Start, loop.End);
            if (existing is not null)
                _replacementQueue[_replacementQueue.IndexOf(existing)] = item;
            else
                _replacementQueue.Add(item);

            UpdatePendingRows();
            ReplacementQueueGrid.SelectedItem = item;
            ClearPreview();
            ShowStatus("");
        });
    }

    private async Task PreviewReplacementAsync(ReplacementQueueItem item, bool autoPlay)
    {
        if (!File.Exists(item.AudioPath))
        {
            ShowStatus(UiText.Current.AudioMissing(item.AudioPath));
            return;
        }
        await RunBusyAsync(async () =>
        {
            ClearPreview();
            await LoadWavInfoAsync(item.AudioPath);
            if (_wavSamples <= 0)
            {
                ShowStatus(Local("Could not read the replacement audio.", "No se pudo leer el audio de reemplazo."));
                return;
            }
            _restoringLoop = true;
            try
            {
                LoopModeComboBox.SelectedIndex = item.LoopMode;
                _updatingLoopControls = true;
                LoopStartBox.Value = item.LoopStart;
                LoopEndBox.Value = item.LoopEnd;
                _updatingLoopControls = false;
                NormalizeLoopNumbers();
                UpdateLoopVisuals();
            }
            finally { _restoringLoop = false; }

            SetReplacementSource(item);
            if (autoPlay) await StartPlaybackAsync();
        });
    }

    private void SetReplacementSource(ReplacementQueueItem item)
    {
        _loadingReplacement = true;
        try
        {
            var entry = _awbEntries.FirstOrDefault(candidate => candidate.Id == item.Entry);
            if (entry is not null && AwbEntriesGrid.ItemsSource?.Cast<object>().Contains(entry) == true)
                AwbEntriesGrid.SelectedItem = entry;
            ReplacementQueueGrid.SelectedItem = item;
            _loopEditorItem = item;
            _previewEntryId = item.Entry;
            SetPlayerSource(item.AudioPath);
            UpdateSourceLabel();
        }
        finally { _loadingReplacement = false; }
    }

    private void UpdatePendingLoop()
    {
        if (_restoringLoop || _loopEditorItem is not { } item)
            return;
        var (mode, start, end) = CurrentLoopSnapshot();
        item.SetLoop(mode, start, end);
    }

    private async Task AssignDroppedAudioAsync(IReadOnlyList<string> files, AwbEntryViewModel? target)
    {
        var entries = _awbEntries.ToArray();
        var labels = entries.Select(entry => $"{entry.PrimaryCue} (ID {entry.Id})").ToArray();
        var choices = new List<ComboBox>();
        var rows = new StackPanel { Spacing = 8 };
        foreach (var file in files)
        {
            var choice = new ComboBox { ItemsSource = labels, HorizontalAlignment = HorizontalAlignment.Stretch };
            if (choices.Count == 0 && target is not null)
                choice.SelectedIndex = Array.IndexOf(entries, target);
            choices.Add(choice);
            rows.Children.Add(new TextBlock { Text = Path.GetFileName(file), TextTrimming = TextTrimming.CharacterEllipsis });
            rows.Children.Add(choice);
        }
        var accept = new Button { Content = Local("Add changes", "Añadir cambios"), IsDefault = true, IsEnabled = false };
        var content = new StackPanel { Spacing = 8, Children =
        {
            new ScrollViewer { Content = rows, MaxHeight = 390 }
        }};
        foreach (var choice in choices)
            choice.SelectionChanged += (_, _) => accept.IsEnabled = choices.All(c => c.SelectedIndex >= 0)
                && choices.Select(c => c.SelectedIndex).Distinct().Count() == choices.Count;
        accept.IsEnabled = choices.Count == 1 && choices[0].SelectedIndex >= 0;
        var dialog = CreateOptionsDialog(Local("Assign audio to entries", "Asignar audio a entradas"), content, accept, UiText.Current.Cancel);
        accept.Click += (_, _) => dialog.Close(true);
        if (!await dialog.ShowDialog<bool>(this))
            return;
        for (var i = 0; i < files.Count; i++)
            await QueueReplacementAsync(entries[choices[i].SelectedIndex], files[i]);
    }

    private async void OnPendingEntryClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _publishing || sender is not Control control)
            return;
        var id = control.DataContext switch
        {
            ReplacementQueueItem item => (int?)item.Entry,
            PendingOperationRow row => row.AwbId,
            _ => null
        };
        if (id is int value && _awbEntries.FirstOrDefault(entry => entry.Id == value) is { } entry)
        {
            if (AwbEntriesGrid.ItemsSource?.Cast<object>().Contains(entry) == true)
                AwbEntriesGrid.SelectedItem = entry;
            await PreviewAwbEntryAsync(entry, autoPlay: true);
        }
        else if (control.DataContext is PendingOperationRow { AudioPath.Length: > 0 } add)
            OpenPendingFile(add.AudioPath);
    }

    private async void OnPendingFileClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _publishing || sender is not Control control)
            return;
        if (control.DataContext is ReplacementQueueItem item)
            await PreviewReplacementAsync(item, autoPlay: true);
        else if (control.DataContext is PendingOperationRow row)
        {
            if (row.AudioPath.Length > 0) OpenPendingFile(row.AudioPath);
            else OnPendingEntryClick(sender, e);
        }
    }

    private void OpenPendingFile(string path)
    {
        if (File.Exists(path)) OpenWithSystemPlayer(path);
        else ShowStatus(UiText.Current.AudioMissing(path));
    }

    private FileStream? TryLockExportDirectory(string outputDirectory)
    {
        string directory = ResolveDirectoryPath(new DirectoryInfo(outputDirectory));
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            directory = directory.ToUpperInvariant();
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory)));
        string locks = Directory.CreateDirectory(Path.Combine(_dataRoot, "save-locks")).FullName;
        try
        {
            return File.Open(Path.Combine(locks, key), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception)
        {
            ShowStatus(Local("Could not lock the export folder for saving.",
                "No se pudo reservar la carpeta para guardar el banco."));
            AppendLog(exception.Message);
            return null;
        }
    }

    private static void PublishExport(DirectoryInfo stage, string outputDirectory)
    {
        var files = stage.GetFiles();
        var backup = stage.CreateSubdirectory("previous");
        var moved = new List<string>();
        var originals = new List<(string Backup, string Target)>();
        try
        {
            foreach (var file in files)
            {
                var target = Path.Combine(outputDirectory, file.Name);
                if (File.Exists(target))
                {
                    var previous = Path.Combine(backup.FullName, file.Name);
                    File.Move(target, previous);
                    originals.Add((previous, target));
                }
                File.Move(file.FullName, target);
                moved.Add(target);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                foreach (var target in moved) File.Delete(target);
                foreach (var (previous, target) in originals) File.Move(previous, target);
            }
            catch (Exception restoreError) when (restoreError is IOException or UnauthorizedAccessException)
            {
                throw new BankPublicationException($"Previous files: {backup.FullName}{Environment.NewLine}{ex.Message}{Environment.NewLine}{restoreError.Message}");
            }
            backup.Delete();
            throw;
        }

    }

    private sealed class BankPublicationException(string message) : IOException(message);
    private sealed record PendingOperationRow(string Mode, int? AwbId, string EntryName, string AudioName, string AudioPath, CueAction? Cue)
    {
        public string DetailTooltip => string.IsNullOrEmpty(AudioPath) ? AudioName : AudioPath;
    }
}
