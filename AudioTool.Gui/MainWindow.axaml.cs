using Level5.AudioTool.Core.Cri;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using AudioTool.Core.Playback;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Level5.AudioTool.Gui;

public sealed partial class MainWindow : Window
{
    private static string ExportProvenance => $"LAT_v{typeof(MainWindow).Assembly.GetName().Version!.ToString(3)}";
    private readonly List<AwbEntryViewModel> _awbEntries = [];
    private readonly List<ReplacementQueueItem> _replacementQueue = [];
    private readonly string _audioRoot;
    private readonly string _dataRoot;
    private readonly string _preferencesPath;
    private bool _uiReady;
    private bool _loadingPreferences;
    private bool _updatingLoopControls;
    private int? _restoredEntryNumber;
    private int? _previewEntryId;
    private long _playbackRequest;
    private readonly string _playbackSession = $"playback-{Guid.NewGuid():N}";
    private ReplacementQueueItem? _loopEditorItem;
    private bool _publishing;
    private string _lastSourceDirectory = "";
    private string _lastEntryExportDirectory = "";
    private int _wavSamples;
    private int _wavSampleRate;
    private int _wavChannels;
    private int? _wavLoopStart;
    private int? _wavLoopEnd;
    private string? _playerSourcePath;
    private Process? _playbackProcess;
    private readonly SoundFlowPreviewPlayer _soundFlowPlayer = new();
    private readonly DispatcherTimer _playbackTimer;
    private TimeSpan _playbackOffset;
    private DateTime _playbackStartedAt;
    private int _playbackBaseSample;
    private int _playbackEndSample;
    private int _playbackDurationSamples;
    private bool _playbackLoops;
    private int _selectorModeIndex;
    private bool _useTimeUnits;
    private bool _showAudioMetadata = true;
    private bool[] _entryColumns = [true, true, false, true, true];
    private readonly StringBuilder _log = new();
    private bool _keepHca;
    private bool _keepReports;
    private bool _useModSuffix;
    private string _acbPath = "";
    private string _awbPath = "";
    private string _sourceAcbPath = "";
    private string _sourceAwbPath = "";
    private bool _bankLoaded;
    private TimelineDragMode _timelineDragMode = TimelineDragMode.None;
    private NewEntryRequest? _newEntryRequest;
    private RedirectEntryRequest? _redirectEntryRequest;
    private readonly List<CueAction> _pendingCueActions = [];

    public MainWindow() : this(restorePreviousBank: true)
    {
    }

    internal MainWindow(bool restorePreviousBank)
    {
        InitializeComponent();
        ApplyLocalization();
        _playbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _playbackTimer.Tick += OnPlaybackTimerTick;
        _audioRoot = ResolveAudioRoot();
        _dataRoot = ResolveDataRoot();
        _preferencesPath = Path.Combine(_dataRoot, "config", "user_preferences.json");
        OutputDirectoryTextBox.Text = Path.Combine(_dataRoot, "work");
        AddHandler(KeyDownEvent, OnWindowShortcut, RoutingStrategies.Tunnel);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        LoadPreferences();
        UiPalette.Apply(Color.Parse(_paletteColor));
        AttachEntryDragging();
        RestoreColumnWidths();
        AttachColumnPreferenceHandlers();
        SetLoopEnabled(false);
        _uiReady = true;
        ApplyLocalization();
        UpdateLoopVisuals();
        UpdateCommandPreview();
        AppendLog(UiText.Current.AudioRoot(_audioRoot));
        AppendLog(UiText.Current.DataRoot(_dataRoot));
        AppendLog(UiText.Current.PreferencesPath(_preferencesPath));
        bankActivation = restorePreviousBank ? RestorePreviousSessionAsync() : Task.CompletedTask;
        associationRegistration = RegisterFileAssociationsAsync();
        _ = EnsurePluginsAsync();
    }

    private void ApplyLocalization()
    {
        var strings = UiText.Current;
        AddEntryMenuItem.Header = strings.AddEntry;
        SubstituteMenuItem.Header = strings.Replace;
        RenameEntryMenuItem.Header = strings.Rename;
        DeleteEntryMenuItem.Header = strings.Delete;
        ContextSubstituteItem.Header = strings.Replace;
        ContextRenameItem.Header = strings.Rename;
        ContextDeleteItem.Header = strings.Delete;
        RemoveReplacementMenuItem.Header = Local("Remove selected change", "Quitar cambio seleccionado");
        ClearReplacementsMenuItem.Header = Local("Discard all pending changes…", "Descartar todos los cambios…");
        UseWavLoopButton.Content = strings.UseSmpl;
        PreviewLoopButton.Content = strings.PreviewLoop;
        FileMenu.Header = strings.FileMenu;
        EditMenu.Header = strings.EditMenu;
        OpenBankMenuItem.Header = strings.Open;
        SettingsMenuItem.Header = strings.Settings;
        SettingsMenuItem.InputGesture = new KeyGesture(Key.OemComma,
            OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
        SaveBankMenuItem.Header = Local("Save bank…", "Guardar banco…");
        ExportEntriesMenuItem.Header = ContextExportEntriesItem.Header =
            Local("Export selection as WAV…", "Exportar selección como WAV…");
        EntrySearchBox.Watermark = Local("Search", "Buscar");
        AutomationProperties.SetName(EntrySearchBox, (string)EntrySearchBox.Watermark);
        AutomationProperties.SetName(PlaybackButton, Local("Play or stop audio", "Reproducir o detener audio"));
        OpenBankButton.Content = Local("Open ACB/AWB…", "Abrir ACB/AWB…");
        RemoveChangeButton.Content = Local("Remove", "Quitar");
        AutomationProperties.SetName(RemoveChangeButton, Local("Remove selected change", "Quitar cambio seleccionado"));
        OriginalButton.Content = Local("Original", "Original");
        ReplacementButton.Content = Local("Replacement", "Sustitución");
        OpenExportFolderButton.Content = Local("Open folder", "Abrir carpeta");
        LoopStartLabel.Text = Local("Start", "Inicio");
        LoopEndLabel.Text = Local("End", "Fin");
        UpdateSourceLabel();
        ReplacementQueueGrid.Columns[0].Header = Local("Action", "Acción");
        ReplacementQueueGrid.Columns[1].Header = Local("Entry", "Entrada");
        AutomationProperties.SetName(LoopTimeline, Local("Audio waveform", "Forma de onda"));
        ReplacementQueueGrid.Columns[2].Header = Local("File", "Archivo");
        var identifierColumn = (DataGridTextColumn)AwbEntriesGrid.Columns[0];
        identifierColumn.Header = _selectorModeIndex == 0 ? strings.Id : strings.Index;
        identifierColumn.SortMemberPath = _selectorModeIndex == 0 ? nameof(AwbEntryViewModel.Id) : nameof(AwbEntryViewModel.Index);
        identifierColumn.Binding = new Binding(_selectorModeIndex == 0 ? nameof(AwbEntryViewModel.Id) : nameof(AwbEntryViewModel.Index));
        AwbEntriesGrid.Columns[1].Header = strings.PrimaryCue;
        AwbEntriesGrid.Columns[2].Header = Local("Duration", "Duración");
        AwbEntriesGrid.Columns[3].Header = Local("Format", "Formato");
        AwbEntriesGrid.Columns[4].Header = strings.Size;
        for (var index = 0; index < _entryColumns.Length; index++)
            AwbEntriesGrid.Columns[index].IsVisible = _entryColumns[index];
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        OpenBankMenuItem.InputGesture = new KeyGesture(Key.O, modifier);
        SaveBankMenuItem.InputGesture = new KeyGesture(Key.S, modifier);

        var loopMode = Math.Max(0, LoopModeComboBox.SelectedIndex);
        _updatingLoopControls = true;
        LoopModeComboBox.ItemsSource = new[] { strings.AutoWavSmpl, strings.Manual, strings.NoLoop };
        LoopModeComboBox.SelectedIndex = loopMode;
        _updatingLoopControls = false;
    }

    private async void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        await ShowSettingsAsync();
    }

    private void OnWindowShortcut(object? sender, KeyEventArgs e)
    {
        if (_busy || _publishing)
            return;
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (e.KeyModifiers == modifier)
        {
            switch (e.Key)
            {
                case Key.OemComma: OnSettingsClick(sender, e); break;
                case Key.O: OnBrowseBankClick(sender, e); break;
                case Key.S when SaveBankMenuItem.IsEnabled:
                    if (e.Source == LoopStartTime || e.Source == LoopEndTime) CommitLoopTime((TextBox)e.Source);
                    OnExecuteClick(sender, e);
                    break;
                case Key.F: EntrySearchBox.Focus(); EntrySearchBox.SelectAll(); break;
                default: return;
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None &&
            (e.Source == AwbEntriesGrid || (e.Source as Visual)?.FindAncestorOfType<DataGrid>() == AwbEntriesGrid))
        {
            e.Handled = true;
            OnPlaybackToggleClick(sender, e);
        }
    }

    private async Task ShowSettingsAsync()
    {
        var strings = UiText.Current;
        var identifier = new ComboBox
        {
            ItemsSource = new[] { Local("AWB entry ID", "ID del banco AWB"), Local("Position in original bank", "Posición en el banco original") },
            SelectedIndex = _selectorModeIndex,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var language = new ComboBox
        {
            ItemsSource = new[] { "English", "Español" },
            SelectedIndex = UiText.LanguageCode == "es" ? 1 : 0,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var units = new ComboBox
        {
            ItemsSource = new[] { Local("Samples", "Muestras"),
                Local("Minutes, seconds, milliseconds", "Minutos, segundos, milisegundos") },
            SelectedIndex = _useTimeUnits ? 1 : 0, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var showMetadata = new CheckBox { Content = Local("Show additional metadata", "Mostrar metadatos adicionales"), IsChecked = _showAudioMetadata };
        var columns = new[] { strings.Id, strings.PrimaryCue, Local("Duration", "Duración"),
            Local("Format", "Formato"), strings.Size }
            .Select((label, index) => new CheckBox { Content = label, IsChecked = _entryColumns[index] }).ToArray();
        var columnOptions = new WrapPanel { ItemSpacing = 10 };
        foreach (var column in columns) columnOptions.Children.Add(column);
        var log = new Button { Content = Local("View log", "Ver registro") };
        var reset = new Button { Content = Local("Reset settings", "Restablecer ajustes") };
        var color = new ColorPicker { Color = Color.Parse(_paletteColor), IsAlphaEnabled = false };
        AutomationProperties.SetName(color, Local("Theme color", "Color del tema"));
        var keepHca = new CheckBox { Content = strings.KeepHca, IsChecked = _keepHca };
        var keepReports = new CheckBox { Content = strings.KeepReports, IsChecked = _keepReports };
        var modSuffix = new CheckBox { Content = strings.UseModSuffix, IsChecked = _useModSuffix };
        var content = new StackPanel { Spacing = 8, Children =
        {
            new TextBlock { Text = Local("Interface", "Interfaz"), FontWeight = Avalonia.Media.FontWeight.SemiBold },
            new TextBlock { Text = Local("Number shown in the entry list", "Número que muestra la lista") }, identifier,
            new TextBlock { Text = Local("Entry columns", "Columnas de entradas") }, columnOptions,
            new TextBlock { Text = Local("Time units", "Unidades de medida") }, units, showMetadata,
            new TextBlock { Text = strings.Language }, language,
            new TextBlock { Text = Local("Theme color", "Color del tema") }, color,
            new WrapPanel { ItemSpacing = 8, Children = { log, reset } },
            new TextBlock { Text = strings.ExportOptions, FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) },
            keepHca, keepReports, modSuffix
        }};
        var apply = new Button { Content = strings.Accept, IsDefault = true };
        var dialog = CreateOptionsDialog(strings.Settings, content, apply, strings.Cancel);
        AddAssociationSettings(content, dialog);
        foreach (var column in columns)
            column.IsCheckedChanged += (_, _) => apply.IsEnabled = columns.Any(item => item.IsChecked == true);
        apply.Click += (_, _) => dialog.Close(true);
        var resetConfirmed = false;
        reset.Click += (_, _) => { resetConfirmed = true; dialog.Close(true); };
        log.Click += async (_, _) => await ShowLogAsync(dialog);
        if (!await dialog.ShowDialog<bool>(this))
            return;

        if (resetConfirmed)
        {
            ResetDisplayPreferences();
            return;
        }

        var seed = color.Color;
        _paletteColor = $"#{seed.R:X2}{seed.G:X2}{seed.B:X2}";
        UiPalette.Apply(seed);
        LoopTimeline.InvalidateVisual();
        _selectorModeIndex = identifier.SelectedIndex;
        _entryColumns = columns.Select(column => column.IsChecked == true).ToArray();
        _useTimeUnits = units.SelectedIndex == 1;
        _showAudioMetadata = showMetadata.IsChecked == true;
        _keepHca = keepHca.IsChecked == true;
        _keepReports = keepReports.IsChecked == true;
        _useModSuffix = modSuffix.IsChecked == true;
        UiText.LanguageCode = language.SelectedIndex == 1 ? "es" : "en";
        ApplyLocalization();
        UpdateLoopVisuals();
        foreach (var item in _replacementQueue)
        {
            item.RefreshLanguage();
        }
        UpdateCommandPreview();
        SavePreferences();
    }

    private async void OnBrowseBankClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _publishing) return;
        var path = await PickFileAsync(UiText.Current.PickBankTitle, [new FilePickerFileType("CRI ACB/AWB") { Patterns = ["*.acb", "*.awb"] }]);
        if (!string.IsNullOrWhiteSpace(path))
        {
            await LoadBankPairAsync(path);
        }
    }

    private async Task EnsurePluginsAsync()
    {
        var result = await RunAudioCommandAsync(["ensure-plugins"]);
        if (result.ExitCode != 0)
        {
            AppendLog($"{UiText.Current.PluginCheckFailed}{Environment.NewLine}{result.CombinedOutput}");
            return;
        }

        var report = JsonSerializer.Deserialize<PluginReport>(result.Stdout, JsonOptions());
        foreach (var check in report?.Checks ?? [])
        {
            if (check.Available)
            {
                AppendLog(UiText.Current.PluginAvailable(check.Name ?? "", check.Source ?? "", check.Path ?? ""));
            }
            else
            {
                AppendLog(UiText.Current.PluginUnavailable(check.Name ?? "", check.Error ?? ""));
            }
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        isBankActivationClosed = true;
        SavePreferences();
        StopPlayback();
        ReleaseStreamingPreview();
        _soundFlowPlayer.Dispose();
        ClearSessionTemporaryFiles();
        base.OnClosed(e);
    }

    private void ClearSessionTemporaryFiles()
    {
        var workRoot = Path.Combine(_dataRoot, "work");
        var paths = new List<string> { Path.Combine(_dataRoot, ".cache", "previews"), Path.Combine(workRoot, _playbackSession) };
        try
        {
            if (Directory.Exists(workRoot))
            {
                paths.AddRange(Directory.EnumerateDirectories(workRoot)
                    .Where(path =>
                        Path.GetFileName(path).Equals("preview", StringComparison.OrdinalIgnoreCase) ||
                        Path.GetFileName(path).StartsWith("new-entry-", StringComparison.OrdinalIgnoreCase) ||
                        Path.GetFileName(path).StartsWith("redirect-entry-", StringComparison.OrdinalIgnoreCase)));
            }
        }
        catch { }

        foreach (var path in paths)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
        }
    }

    private async void OnExportEntriesClick(object? sender, RoutedEventArgs e)
    {
        var entries = AwbEntriesGrid.SelectedItems.OfType<AwbEntryViewModel>().OrderBy(entry => entry.Index).ToList();
        if (entries.Count == 0 || string.IsNullOrWhiteSpace(_awbPath) || !File.Exists(_awbPath))
        {
            ShowStatus(UiText.Current.SelectAwbBeforeExport);
            return;
        }

        if (entries.Any(entry => _replacementQueue.Any(item => item.Entry == entry.Id)) &&
            !await ConfirmActionAsync(Local("Export original audio", "Exportar audio original"),
                Local("The selection includes pending replacements. Export the original audio from the bank?",
                    "La selección incluye reemplazos pendientes. ¿Exportar el audio original del banco?"),
                Local("Export originals", "Exportar originales")))
            return;

        var outputDirectory = await PickEntryExportDirectoryAsync();
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            return;
        }

        var decodedFiles = new List<(string Source, string Target)>();
        await RunBusyAsync(async () =>
        {
            OpenExportFolderButton.IsVisible = false;
            Directory.CreateDirectory(outputDirectory);
            var previewDirectory = Path.Combine(_dataRoot, "work", "preview");
            foreach (var entry in entries)
            {
                ShowStatus(Local($"Exporting WAV {decodedFiles.Count + 1} of {entries.Count}…",
                    $"Exportando WAV {decodedFiles.Count + 1} de {entries.Count}…"));
                var target = Path.Combine(outputDirectory, EntryWavFileName(entry));
                var args = new List<string> { "preview-awb-entry", _awbPath, "--output", previewDirectory, "--id", entry.Id.ToString() };
                if (!string.IsNullOrWhiteSpace(_acbPath) && File.Exists(_acbPath))
                {
                    args.Add("--acb");
                    args.Add(_acbPath);
                }

                var result = await RunAudioCommandAsync(args);
                if (result.ExitCode != 0)
                {
                    AppendLog(result.CombinedOutput);
                    ShowStatus(result.MissingHcaKey ? HcaKeyRequiredMessage() :
                        Local($"Could not export {entry.PrimaryCue}. See the log.",
                            $"No se pudo exportar {entry.PrimaryCue}. Consulta el registro."));
                    return;
                }

                var preview = JsonSerializer.Deserialize<PreviewReport>(result.Stdout, JsonOptions());
                if (string.IsNullOrWhiteSpace(preview?.Wav) || !File.Exists(preview.Wav))
                {
                    ShowStatus(UiText.Current.PreviewFailed);
                    return;
                }

                decodedFiles.Add((preview.Wav, target));
            }

            var existing = decodedFiles.Select(file => file.Target).Where(File.Exists).ToList();
            if (existing.Count > 0 && !await ConfirmOverwriteAsync(existing))
            {
                AppendLog(UiText.Current.OverwriteCancelled);
                return;
            }
            foreach (var (source, target) in decodedFiles)
            {
                File.Copy(source, target, overwrite: true);
                AppendLog(UiText.Current.EntryWavExported(target));
            }
            _lastExportFolder = outputDirectory;
            OpenExportFolderButton.IsVisible = true;
            ShowStatus(Local($"{decodedFiles.Count} WAV files exported", $"{decodedFiles.Count} archivos WAV exportados"));
        });
    }

    private static string EntryWavFileName(AwbEntryViewModel entry)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var safeName = string.Concat(entry.PrimaryCue.Select(character => invalid.Contains(character) ? '_' : character)).Trim().TrimEnd('.');
        return $"{entry.Index:D4}_{entry.Id:D5}_{(string.IsNullOrWhiteSpace(safeName) ? entry.Id.ToString() : safeName)}.wav";
    }

    private async Task<string?> PickEntryExportDirectoryAsync()
    {
        var start = Directory.Exists(_lastEntryExportDirectory) ? _lastEntryExportDirectory : _lastSourceDirectory;
        var directory = await PickDirectoryAsync(UiText.Current.PickEntryExportTitle, start, StorageProvider);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            _lastEntryExportDirectory = directory;
            SavePreferences();
        }
        return directory;
    }

    private async Task<AwbEntryViewModel[]?> ReadBankEntriesAsync(string acb, string awb)
    {
        AwbEntryViewModel[]? entries = null;
        await RunBusyAsync(async () =>
        {
            ShowStatus(Local("Reading bank…", "Leyendo banco…"));
            var result = await RunAudioCommandAsync(["inspect", awb, "--acb", acb, "--include-duration", "--entry-list"]);
            if (result.ExitCode != 0)
            {
                AppendLog(result.CombinedOutput);
                ShowStatus(Local("Could not read the bank. See the log.", "No se pudo leer el banco. Consulta el registro."));
                return;
            }

            entries = ParseBankEntries(result.Stdout);
            if (entries is null)
                ShowStatus(Local("The selected file is not an AWB bank.", "El archivo seleccionado no es un banco AWB."));
        });
        return entries;
    }

    private static AwbEntryViewModel[]? ParseBankEntries(string json) =>
        JsonSerializer.Deserialize<AwbMetadata>(json, JsonOptions())?.Entries?
            .Select(entry => new AwbEntryViewModel(entry.Index, entry.Id, entry.Extension ?? "", entry.Size,
                entry.Name ?? "", entry.CueNames ?? [], entry.Duration)).ToArray();

    private async void OnAddEntryClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _publishing || !CanQueueSpecialChange())
            return;
        if (AwbEntriesGrid.SelectedItems.Count != 1 || AwbEntriesGrid.SelectedItem is not AwbEntryViewModel template ||
            string.IsNullOrWhiteSpace(_acbPath) || string.IsNullOrWhiteSpace(_awbPath))
        {
            AppendLog(UiText.Current.SelectBankBeforeNewEntry);
            return;
        }

        var audioPath = await PickFileAsync(UiText.Current.PickNewEntryAudioTitle,
            [new FilePickerFileType("Audio") { Patterns = ["*.wav", "*.flac", "*.ogg", "*.mp3", "*.m4a", "*.aac", "*.aiff", "*.aif"] }]);
        if (string.IsNullOrWhiteSpace(audioPath))
        {
            return;
        }

        var cueName = await PromptForTextAsync(UiText.Current.NewEntryNameTitle, Local($"Name for the new entry. Template: {template.PrimaryCue} (ID {template.Id})",
                $"Nombre de la nueva entrada. Plantilla: {template.PrimaryCue} (ID {template.Id})"),
            Path.GetFileNameWithoutExtension(audioPath));
        if (string.IsNullOrWhiteSpace(cueName))
        {
            return;
        }

        var normalizedCueName = cueName.Trim();
        if (_pendingCueActions.Any(action => action.NewName == normalizedCueName))
        {
            ShowStatus(Local("That cue name is already in use.", "Ese nombre ya se está usando."));
            return;
        }

        if (_awbEntries.SelectMany(entry => entry.CueNames).Contains(normalizedCueName, StringComparer.Ordinal))
        {
            if (_replacementQueue.Count != 0 || _pendingCueActions.Count != 0)
            {
                ShowStatus(Local("Save or remove the pending edits before redirecting an existing cue.",
                    "Guarda o quita las ediciones pendientes antes de redirigir una referencia existente."));
                return;
            }

            if (!await ConfirmRedirectAsync(normalizedCueName))
                return;
            _redirectEntryRequest = new RedirectEntryRequest(normalizedCueName, template.Id, audioPath);
            _newEntryRequest = null;
            AppendLog(UiText.Current.RedirectEntryQueued(normalizedCueName, template.Id));
        }
        else
        {
            _newEntryRequest = new NewEntryRequest(normalizedCueName, template.Id, audioPath);
            _redirectEntryRequest = null;
            AppendLog(UiText.Current.NewEntryQueued(normalizedCueName, template.Id));
        }
        UpdateCommandPreview();
    }

    private async Task PreviewAwbEntryAsync(AwbEntryViewModel entry, bool autoPlay)
    {
        if (string.IsNullOrWhiteSpace(_awbPath) || !File.Exists(_awbPath))
        {
            AppendLog(UiText.Current.SelectAwbBeforePreview);
            return;
        }

        var previewDirectory = Path.Combine(_dataRoot, "work", "preview");
        await RunBusyAsync(async () =>
        {
            if (await OpenOriginalStreamAsync(entry, autoPlay))
                return;
            Directory.CreateDirectory(previewDirectory);
            var previewArgs = new List<string>
            {
                "preview-awb-entry",
                _awbPath,
                "--output",
                previewDirectory,
                "--id",
                entry.Id.ToString(CultureInfo.InvariantCulture)
            };
            if (!string.IsNullOrWhiteSpace(_acbPath) && File.Exists(_acbPath))
            {
                previewArgs.Add("--acb");
                previewArgs.Add(_acbPath);
            }

            var result = await RunAudioCommandAsync(previewArgs);
            if (result.ExitCode != 0)
            {
                AppendLog(result.CombinedOutput);
                if (result.MissingHcaKey)
                    ClearPreview();
                ShowStatus(result.MissingHcaKey ? HcaKeyRequiredMessage() :
                    Local("Could not load the selected audio. See the log.",
                        "No se pudo cargar el audio seleccionado. Consulta el registro."));
                return;
            }

            var preview = JsonSerializer.Deserialize<PreviewReport>(result.Stdout, JsonOptions());
            if (string.IsNullOrWhiteSpace(preview?.Wav) || !File.Exists(preview.Wav))
            {
                AppendLog(UiText.Current.PreviewFailed);
                return;
            }

            _loopEditorItem = null;
            if (preview.WavInfo is not null)
            {
                ApplyWavInfo(preview.WavInfo);
                AppendLog(UiText.Current.AudioInfo(_wavSamples, _wavSampleRate, DescribeLoop()));
            }
            else
            {
                await LoadWavInfoAsync(preview.Wav);
            }
            ApplyPreviewLoop(preview);
            SetPlayerSource(preview.Wav);
            ShowStatus("");
            _previewEntryId = entry.Id;
            UpdateSourceLabel();
            var decoder = string.IsNullOrWhiteSpace(preview.Decoder) ? UiText.Current.Unknown : preview.Decoder;
            AppendLog(UiText.Current.PreviewReady(decoder, preview.Wav));
            if (autoPlay)
            {
                await StartPlaybackAsync();
            }
        });
    }

    private static string HcaKeyRequiredMessage() => Local(
        "This audio needs the game's HCA key. Place its .hcakey file beside the AWB.",
        "Este audio necesita la clave HCA del juego. Coloca su archivo .hcakey junto al AWB.");

    private void ApplyPreviewLoop(PreviewReport preview)
    {
        if (preview.Loop is null || _wavSamples <= 0)
        {
            return;
        }

        var start = preview.Loop.Start;
        var end = preview.Loop.End;
        start = Math.Clamp(start, 0, Math.Max(0, _wavSamples - 1));
        end = Math.Clamp(end, start + 1, _wavSamples);
        _wavLoopStart = start;
        _wavLoopEnd = end;

        _updatingLoopControls = true;
        LoopStartBox.Value = start;
        LoopEndBox.Value = end;
        _updatingLoopControls = false;

        LoopModeComboBox.SelectedIndex = 0;
        SetLoopEnabled(true);
        UpdateLoopVisuals();
    }

    private async void OnPlaybackToggleClick(object? sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        if (streamSeek is not null || _soundFlowPlayer.IsActive || _playbackProcess is not null && !_playbackProcess.HasExited)
        {
            StopPlayback();
            return;
        }

        if (streamingPreview is not null || _playerSourcePath is { } path && File.Exists(path))
            await StartPlaybackAsync();
        else if (AwbEntriesGrid.SelectedItem is AwbEntryViewModel entry)
            await PreviewAwbEntryAsync(entry, autoPlay: true);
    }

    private async void OnExecuteClick(object? sender, RoutedEventArgs e) => await SaveBankAsync();

    private async Task<bool> SaveBankAsync()
    {
        if (_busy || _publishing || !HasPendingChanges || !ValidateInputs(out var acbPath, out var awbPath))
            return false;

        _publishing = true;
        try
        {
            return await SaveBankToFolderAsync(acbPath, awbPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus(Local("Could not open the export folder. See the log.", "No se pudo abrir la carpeta de exportación. Consulta el registro."));
            AppendLog(ex.Message);
            return false;
        }
        finally { _publishing = false; UpdateCommandPreview(); }
    }

    private async Task<bool> SaveBankToFolderAsync(string acbPath, string awbPath)
    {
        var outputDirectory = await PickDirectoryAsync(UiText.Current.PickExportFolderTitle, OutputDirectoryTextBox.Text, StorageProvider);
        if (string.IsNullOrWhiteSpace(outputDirectory))
            return false;

        var targetAcb = BuildExportPath(outputDirectory, _sourceAcbPath, ".acb");
        var targetAwb = BuildExportPath(outputDirectory, _sourceAwbPath, ".awb");
        bool replacesAcb = IsSamePath(targetAcb, _sourceAcbPath);
        bool replacesAwb = IsSamePath(targetAwb, _sourceAwbPath);
        if (replacesAcb != replacesAwb ||
            IsSamePath(targetAcb, _sourceAwbPath) || IsSamePath(targetAwb, _sourceAcbPath))
        {
            ShowStatus(UiText.Current.OutputMatchesSource);
            return false;
        }

        if (replacesAcb && (new FileInfo(targetAcb).LinkTarget is not null || new FileInfo(targetAwb).LinkTarget is not null))
        {
            ShowStatus(Local("Could not overwrite a bank that uses file links.",
                "No se puede sobrescribir un banco que usa enlaces de archivo."));
            return false;
        }

        if (_replacementQueue.Any(item => item.LoopMode != 2) &&
            !await ConfirmActionAsync(Local("Save with loops", "Guardar con bucles"),
                Local("The HCA encoder may trim audio after the end of each loop. Save with the selected loops?",
                    "El codificador HCA puede recortar el audio después del final de cada bucle. ¿Guardar con los bucles seleccionados?"),
                UiText.Current.Save))
            return false;

        if (!await PrepareOverwriteAsync(targetAcb, targetAwb))
            return false;

        using FileStream? saveLock = TryLockExportDirectory(outputDirectory);
        if (saveLock is null)
            return false;

        OutputDirectoryTextBox.Text = outputDirectory;
        SavePreferences();
        var completed = false;
        await RunBusyAsync(async () =>
        {
            var stage = new DirectoryInfo(Path.Combine(outputDirectory, $".lilac-export-{Guid.NewGuid():N}"));
            try
            {
                // Stage beside the destination so publication uses same-volume moves.
                stage.Create();
                OpenExportFolderButton.IsVisible = false;
                ShowStatus(Local("Saving bank…", "Guardando banco…"));
                var stagedAcb = Path.Combine(stage.FullName, Path.GetFileName(targetAcb));
                var stagedAwb = Path.Combine(stage.FullName, Path.GetFileName(targetAwb));
                var written = await ExportQueuedBankAsync(acbPath, awbPath, stagedAcb, stagedAwb, stage);
                if (!written)
                {
                    ShowStatus(Local("Could not save the bank. See the log for details.", "No se pudo guardar el banco. Consulta el registro."));
                    return;
                }

                var inspection = await RunAudioCommandAsync(["inspect", stagedAwb, "--acb", stagedAcb, "--include-duration"]);
                var entries = inspection.ExitCode == 0 ? ParseBankEntries(inspection.Stdout) : null;
                if (entries is null || new FileInfo(stagedAcb).Length == 0)
                {
                    ShowStatus(Local("The exported bank could not be verified.", "No se pudo verificar el banco exportado."));
                    AppendLog(inspection.CombinedOutput);
                    return;
                }

                PublishExport(stage, outputDirectory);
                completed = true;
                var selectedId = (AwbEntriesGrid.SelectedItem as AwbEntryViewModel)?.Id;
                ClearPendingChanges();
                SetOpenBank(targetAcb, targetAwb, entries, selectedId);
                _lastExportFolder = outputDirectory;
                OpenExportFolderButton.IsVisible = true;
                ShowStatus(Local($"Bank saved in {outputDirectory}", $"Banco guardado en {outputDirectory}"));
            }
            catch (BankPublicationException ex)
            {
                // Retain the stage when rollback itself could not restore every file.
                ShowStatus(Local("Could not restore the previous export. See the log.", "No se pudo restaurar la exportación anterior. Consulta el registro."));
                AppendLog(ex.Message);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                ShowStatus(Local("Could not save the bank. See the log for details.", "No se pudo guardar el banco. Consulta el registro."));
                AppendLog(ex.Message);
            }
            finally
            {
                if (stage.Exists && (completed || !Directory.Exists(Path.Combine(stage.FullName, "previous"))))
                {
                    try { stage.Delete(true); }
                    catch (IOException ex) { AppendLog(ex.Message); }
                    catch (UnauthorizedAccessException ex) { AppendLog(ex.Message); }
                }
            }
        });
        return completed;
    }

    private async Task<bool> ExportQueuedBankAsync(string acbPath, string awbPath, string targetAcb, string targetAwb, DirectoryInfo stage)
    {
        if (_redirectEntryRequest is { } redirect)
            return await ExportRedirectEntryAsync(acbPath, awbPath, targetAcb, targetAwb, redirect);

        if (_newEntryRequest is { } add)
        {
            if (_replacementQueue.Count == 0 && _pendingCueActions.Count == 0)
                return await ExportNewEntryAsync(acbPath, awbPath, targetAcb, targetAwb, add);

            // Resolve the template before a queued rename or deletion changes its cue.
            var intermediate = stage.CreateSubdirectory("addition");
            var addedAcb = Path.Combine(intermediate.FullName, Path.GetFileName(targetAcb));
            var addedAwb = Path.Combine(intermediate.FullName, Path.GetFileName(targetAwb));
            if (!await ExportNewEntryAsync(acbPath, awbPath, addedAcb, addedAwb, add))
                return false;
            acbPath = addedAcb;
            awbPath = addedAwb;
        }

        return await ExportPendingEditsAsync(acbPath, awbPath, targetAcb, targetAwb);
    }

    private async Task<bool> ExportReplacementsAsync(string acbPath, string awbPath, string targetAcb, string targetAwb)
    {
        var jobs = BuildReplacementJobs();
        var outputDirectory = Path.GetDirectoryName(targetAcb)!;
        var stem = Path.GetFileNameWithoutExtension(awbPath);
        var currentAwb = awbPath;
        var currentAcb = acbPath;
        var intermediateFiles = new List<string>();

        for (var i = 0; i < jobs.Count; i++)
        {
            var job = jobs[i];
            var isLast = i == jobs.Count - 1;
            var nextAwb = isLast ? targetAwb : Path.Combine(outputDirectory, $"{stem}.batch-{i + 1}.awb");
            var nextAcb = isLast ? targetAcb : Path.Combine(outputDirectory, $"{Path.GetFileNameWithoutExtension(acbPath)}.batch-{i + 1}.acb");
            if (!isLast)
            {
                intermediateFiles.Add(nextAwb);
                intermediateFiles.Add(nextAcb);
                intermediateFiles.Add($"{nextAwb}.wav-replace-report.json");
                intermediateFiles.Add($"{nextAwb}.replace-report.json");
                intermediateFiles.Add($"{nextAcb}.patch-report.json");
                intermediateFiles.Add($"{nextAcb}.stream-awb-report.json");
            }

            var replaceArgs = new List<string>
            {
                "replace-awb-wav",
                currentAwb,
                nextAwb,
                job.AudioPath,
                "--id",
                job.Entry.ToString(CultureInfo.InvariantCulture)
            };

            AddLoopArgs(replaceArgs, job);
            if (_keepHca)
            {
                replaceArgs.Add("--keep-hca");
            }

            ShowStatus(UiText.Current.BuildingAwb(i + 1, jobs.Count, job.Label));
            var replaceResult = await RunAudioCommandAsync(replaceArgs);
            AppendLog(replaceResult.CombinedOutput);
            if (replaceResult.ExitCode != 0)
            {
                return false;
            }

            var replaceReport = LoadReplaceReport(nextAwb);
            LogReplaceWarnings(replaceReport);
            if (HasReplaceErrors(replaceReport))
            {
                return false;
            }

            var patchArgs = new List<string>
            {
                "patch-acb-waveform",
                currentAcb,
                nextAcb,
                "--id",
                job.Entry.ToString(CultureInfo.InvariantCulture),
                "--samples",
                replaceReport.EffectiveSampleCount.ToString(),
                "--encode-type",
                "2"
            };
            if (replaceReport.PreparedWavInfo?.Channels is > 0)
            {
                patchArgs.Add("--channels");
                patchArgs.Add(replaceReport.PreparedWavInfo.Channels.Value.ToString());
            }
            if (replaceReport.PreparedWavInfo?.SampleRate is > 0)
            {
                patchArgs.Add("--sampling-rate");
                patchArgs.Add(replaceReport.PreparedWavInfo.SampleRate.Value.ToString());
            }

            if (replaceReport.LoopStart is not null && replaceReport.LoopEnd is not null)
            {
                patchArgs.Add("--loop-start");
                patchArgs.Add(replaceReport.LoopStart.Value.ToString());
                patchArgs.Add("--loop-end");
                patchArgs.Add(replaceReport.LoopEnd.Value.ToString());
            }
            else
            {
                patchArgs.Add("--no-loop");
            }
            ShowStatus(UiText.Current.PatchingBank(i + 1, jobs.Count));
            var patchResult = await RunAudioCommandAsync(patchArgs);
            AppendLog(patchResult.CombinedOutput);
            if (patchResult.ExitCode != 0)
            {
                return false;
            }

            currentAcb = nextAcb;
            currentAwb = nextAwb;
        }

        var streamPatchArgs = new List<string>
        {
            "patch-acb-stream-awb",
            "--provenance", ExportProvenance,
            targetAcb,
            targetAcb,
            "--awb",
            targetAwb,
            "--name",
            Path.GetFileNameWithoutExtension(_sourceAwbPath)
        };

        AppendLog(UiText.Current.UpdatingBankInfo);
        var streamPatchResult = await RunAudioCommandAsync(streamPatchArgs);
        AppendLog(streamPatchResult.CombinedOutput);
        if (streamPatchResult.ExitCode != 0)
            return false;

        DeleteIntermediateFiles(intermediateFiles);
        if (!_keepReports) DeleteExportReports(targetAcb, targetAwb);
        return true;
    }

    private async Task<bool> ExportNewEntryAsync(string acbPath, string awbPath, string targetAcb, string targetAwb, NewEntryRequest request)
    {
        var stage = Path.Combine(_dataRoot, "work", $"new-entry-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stage);
        try
        {
            var encodedAwb = Path.Combine(stage, "encoded.awb");
            var encodeResult = await RunAudioCommandAsync([
                "replace-awb-wav", awbPath, encodedAwb, request.AudioPath,
                "--id", request.TemplateAwbId.ToString(), "--no-loop", "--keep-hca"]);
            AppendLog(encodeResult.CombinedOutput);
            if (encodeResult.ExitCode != 0)
            {
                return false;
            }

            var replacementHca = encodedAwb + ".replacement.hca";
            var report = LoadReplaceReport(encodedAwb);
            var addResult = await RunAudioCommandAsync([
                "add-acb-awb-hca",
                "--acb", acbPath,
                "--awb", awbPath,
                "--hca", replacementHca,
                "--output-acb", targetAcb,
                "--output-awb", targetAwb,
                "--name", request.CueName,
                "--template-name", FindCueName(request.TemplateAwbId),
                "--awb-id", FindNextAwbId().ToString(),
                "--samples", report.EffectiveSampleCount.ToString(),
                "--channels", (report.PreparedWavInfo?.Channels ?? _wavChannels).ToString(),
                "--sample-rate", (report.PreparedWavInfo?.SampleRate ?? _wavSampleRate).ToString(),
                "--length-ms", Math.Max(1, (int)Math.Round(report.EffectiveSampleCount * 1000d / Math.Max(1, report.PreparedWavInfo?.SampleRate ?? _wavSampleRate))).ToString()
            ]);
            AppendLog(addResult.CombinedOutput);
            if (addResult.ExitCode != 0)
            {
                return false;
            }

            var streamResult = await RunAudioCommandAsync([
                "patch-acb-stream-awb", "--provenance", ExportProvenance, targetAcb, targetAcb, "--awb", targetAwb,
                "--name", Path.GetFileNameWithoutExtension(_sourceAwbPath)]);
            AppendLog(streamResult.CombinedOutput);
            if (streamResult.ExitCode != 0) return false;
            if (!_keepReports) DeleteExportReports(targetAcb, targetAwb);
            return true;
        }
        finally
        {
            try { Directory.Delete(stage, true); } catch { }
        }
    }

    private async Task<bool> ExportRedirectEntryAsync(string acbPath, string awbPath, string targetAcb, string targetAwb, RedirectEntryRequest request)
    {
        var stage = Path.Combine(_dataRoot, "work", $"redirect-entry-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stage);
        try
        {
            var encodedAwb = Path.Combine(stage, "encoded.awb");
            var encodeResult = await RunAudioCommandAsync(["replace-awb-wav", awbPath, encodedAwb, request.AudioPath, "--id", request.TemplateAwbId.ToString(), "--no-loop", "--keep-hca"]);
            AppendLog(encodeResult.CombinedOutput);
            if (encodeResult.ExitCode != 0) return false;
            var report = LoadReplaceReport(encodedAwb);
            var result = await RunAudioCommandAsync([
                "redirect-acb-cue-awb-hca", "--acb", acbPath, "--awb", awbPath,
                "--hca", encodedAwb + ".replacement.hca", "--output-acb", targetAcb, "--output-awb", targetAwb,
                "--cue-name", request.CueName, "--awb-id", FindNextAwbId().ToString(),
                "--samples", report.EffectiveSampleCount.ToString(),
                "--channels", (report.PreparedWavInfo?.Channels ?? _wavChannels).ToString(),
                "--sample-rate", (report.PreparedWavInfo?.SampleRate ?? _wavSampleRate).ToString(),
                "--length-ms", Math.Max(1, (int)Math.Round(report.EffectiveSampleCount * 1000d / Math.Max(1, report.PreparedWavInfo?.SampleRate ?? _wavSampleRate))).ToString()
            ]);
            AppendLog(result.CombinedOutput);
            if (result.ExitCode != 0) return false;
            var stream = await RunAudioCommandAsync(["patch-acb-stream-awb", "--provenance", ExportProvenance, targetAcb, targetAcb, "--awb", targetAwb, "--name", Path.GetFileNameWithoutExtension(_sourceAwbPath)]);
            AppendLog(stream.CombinedOutput);
            if (stream.ExitCode != 0) return false;
            if (!_keepReports) DeleteExportReports(targetAcb, targetAwb);
            return true;
        }
        finally
        {
            try { Directory.Delete(stage, true); } catch { }
        }
    }

    private async Task<bool> ExportPendingEditsAsync(string acbPath, string awbPath, string targetAcb, string targetAwb)
    {
        if (_replacementQueue.Count != 0)
        {
            if (!await ExportReplacementsAsync(acbPath, awbPath, targetAcb, targetAwb))
                return false;
            acbPath = targetAcb;
            awbPath = targetAwb;
        }

        if (_pendingCueActions.Count == 0)
            return true;

        for (var i = 0; i < _pendingCueActions.Count; i++)
        {
            var action = _pendingCueActions[i];
            var nextAcb = targetAcb + $".cue-{i}";
            ShowStatus(UiText.Current.PatchingBank(i + 1, _pendingCueActions.Count));
            var command = new List<string> { action.Kind == "rename" ? "rename-acb-cue" : "delete-acb-cue",
                "--acb", acbPath, "--output", nextAcb, "--cue-name", action.OldName };
            if (action.Kind == "rename")
                command.AddRange(["--awb-id", action.AwbId.ToString(CultureInfo.InvariantCulture), "--new-name", action.NewName!]);
            var result = await RunAudioCommandAsync(command);
            AppendLog(result.CombinedOutput);
            if (result.ExitCode != 0)
                return false;

            File.Move(nextAcb, targetAcb, overwrite: true);
            acbPath = targetAcb;
        }

        if (!IsSamePath(awbPath, targetAwb))
            File.Copy(awbPath, targetAwb);

        var streamResult = await RunAudioCommandAsync(["patch-acb-stream-awb", "--provenance", ExportProvenance,
            targetAcb, targetAcb, "--awb", targetAwb, "--name", Path.GetFileNameWithoutExtension(_sourceAwbPath)]);
        AppendLog(streamResult.CombinedOutput);
        if (streamResult.ExitCode != 0)
            return false;
        if (!_keepReports) DeleteExportReports(targetAcb, targetAwb);
        return true;
    }

    private async Task<bool> ConfirmCueDeleteAsync(string cueName)
    {
        var dialog = new Window { Title = UiText.Current.DeleteEntryTitle, Width = 460, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var cancel = new Button { Content = UiText.Current.Cancel, MinWidth = 100, IsCancel = true };
        var confirm = new Button { Content = UiText.Current.Delete, MinWidth = 100 };
        dialog.Content = new StackPanel { Margin = new Avalonia.Thickness(18), Spacing = 14, Children = {
            new TextBlock { Text = Local($"Delete the cue “{cueName}” from the ACB? The audio remains in the AWB.",
                $"¿Eliminar la referencia «{cueName}» del ACB? El audio se conserva en el AWB."), TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, confirm } }
        }};
        cancel.Click += (_, _) => dialog.Close(false);
        confirm.Click += (_, _) => dialog.Close(true);
        return await dialog.ShowDialog<bool>(this);
    }

    private string FindCueName(int awbId)
    {
        return _awbEntries.FirstOrDefault(entry => entry.Id == awbId)?.CueNames.FirstOrDefault(name => !string.IsNullOrWhiteSpace(name))
            ?? _awbEntries.FirstOrDefault(entry => entry.Id == awbId)?.Name
            ?? throw new InvalidDataException(UiText.Current.TemplateNameMissing);
    }

    private int FindNextAwbId() => _awbEntries.Count == 0 ? 0 : _awbEntries.Max(entry => entry.Id) + 1;

    private async Task<string?> PromptForTextAsync(string title, string prompt, string initialValue)
    {
        var input = new TextBox { Text = initialValue, MinWidth = 420 };
        var ok = new Button { Content = UiText.Current.Accept, MinWidth = 100, IsDefault = true };
        var cancel = new Button { Content = UiText.Current.Cancel, MinWidth = 100, IsCancel = true };
        var dialog = new Window
        {
            Title = title, Width = 520, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(18), Spacing = 14,
                Children = { new TextBlock { Text = prompt, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, input,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, ok } } }
            }
        };
        cancel.Click += (_, _) => dialog.Close(false);
        ok.Click += (_, _) => dialog.Close(true);
        dialog.Opened += (_, _) => { input.Focus(); input.SelectAll(); };
        var accepted = await dialog.ShowDialog<bool>(this);
        return accepted ? input.Text?.Trim() : null;
    }

    private void OnLoopModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _updatingLoopControls)
        {
            return;
        }

        if (LoopModeComboBox.SelectedIndex == 0)
        {
            ApplyWavLoop();
        }

        SetLoopEnabled(LoopModeComboBox.SelectedIndex == 1 || LoopModeComboBox.SelectedIndex == 0 && _wavLoopStart is not null);
        UpdateLoopVisuals();
        UpdatePendingLoop();
        UpdateCommandPreview();
    }

    private void OnAwbEntrySelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _restoringEntrySelection)
            return;
        var entry = AwbEntriesGrid.SelectedItem as AwbEntryViewModel;
        if (!_loadingReplacement && _previewEntryId is not null && entry?.Id != _previewEntryId)
        {
            ReplacementQueueGrid.SelectedItem = null;
            ClearPreview();
        }
        SavePreferences();
        UpdateCommandPreview();
    }

    private async void OnAwbEntryDoubleTapped(object? sender, TappedEventArgs e)
    {
        var source = e.Source as Visual;
        var row = source as DataGridRow ?? source?.FindAncestorOfType<DataGridRow>();
        if (!MainMenu.IsEnabled || row?.DataContext is not AwbEntryViewModel entry)
            return;

        e.Handled = true;
        AwbEntriesGrid.SelectedItem = entry;
        await PreviewAwbEntryAsync(entry, autoPlay: true);
    }

    private void OnAwbEntriesPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(AwbEntriesGrid).Properties.PointerUpdateKind != PointerUpdateKind.RightButtonPressed)
        {
            return;
        }

        var control = e.Source as Control;
        while (control is not null && control is not DataGridRow)
        {
            control = control.Parent as Control;
        }

        if (control is DataGridRow row && row.DataContext is AwbEntryViewModel entry && !AwbEntriesGrid.SelectedItems.Contains(entry))
        {
            AwbEntriesGrid.SelectedItem = entry;
        }
    }

    private async void OnSubstituteClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _publishing || AwbEntriesGrid.SelectedItems.Count != 1 ||
            AwbEntriesGrid.SelectedItem is not AwbEntryViewModel entry || !CanQueueBankEdit())
            return;

        var path = await PickFileAsync(UiText.Current.PickReplacementAudioTitle, [new FilePickerFileType("Audio") { Patterns = ["*.wav", "*.flac", "*.ogg", "*.mp3", "*.m4a", "*.aac", "*.aiff", "*.aif"] }]);
        if (path is not null)
            await QueueReplacementAsync(entry, path);
    }

    private async void OnRenameEntryClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _publishing || !CanQueueBankEdit())
            return;
        if (AwbEntriesGrid.SelectedItems.Count != 1 || AwbEntriesGrid.SelectedItem is not AwbEntryViewModel entry ||
            string.IsNullOrWhiteSpace(_acbPath))
        {
            AppendLog(UiText.Current.SelectEntryBeforeAction);
            return;
        }

        if (HasCueChange(entry.Id))
            return;
        var currentName = await PickCueNameAsync(entry);
        if (currentName is null)
            return;
        var newName = await PromptForTextAsync(UiText.Current.RenameEntryTitle, UiText.Current.RenameEntryPrompt, currentName);
        if (string.IsNullOrWhiteSpace(newName) || string.Equals(newName, currentName, StringComparison.Ordinal))
        {
            return;
        }

        if (_awbEntries.SelectMany(candidate => candidate.CueNames).Contains(newName, StringComparer.Ordinal) ||
            _pendingCueActions.Any(action => action.NewName == newName) || _newEntryRequest?.CueName == newName)
        {
            ShowStatus(Local("That cue name is already in use.", "Ese nombre ya se está usando."));
            return;
        }
        _pendingCueActions.Add(new CueAction("rename", entry.Id, currentName, newName));
        AppendLog(UiText.Current.CueActionQueued(newName, "rename"));
        UpdateCommandPreview();
    }

    private async void OnDeleteEntryClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _publishing || !CanQueueBankEdit())
            return;
        if (AwbEntriesGrid.SelectedItems.Count != 1 || AwbEntriesGrid.SelectedItem is not AwbEntryViewModel entry ||
            string.IsNullOrWhiteSpace(_acbPath))
        {
            AppendLog(UiText.Current.SelectEntryBeforeAction);
            return;
        }

        if (HasCueChange(entry.Id) || _replacementQueue.Any(item => item.Entry == entry.Id))
        {
            ShowStatus(Local("Remove this entry’s pending changes before deleting it.",
                "Quita los cambios pendientes de esta entrada antes de eliminarla."));
            return;
        }
        var name = await PickCueNameAsync(entry);
        if (string.IsNullOrWhiteSpace(name) || !await ConfirmCueDeleteAsync(name))
        {
            return;
        }

        _pendingCueActions.Add(new CueAction("delete", entry.Id, name, null));
        AppendLog(UiText.Current.CueActionQueued(name, "delete"));
        UpdateCommandPreview();
    }

    private void OnRemoveReplacementClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _publishing)
            return;
        if (ReplacementQueueGrid.SelectedItem is ReplacementQueueItem item)
        {
            _replacementQueue.Remove(item);
            if (_loopEditorItem == item) ClearPreview();
            UpdateCommandPreview();
        }
        else if (ReplacementQueueGrid.SelectedItem is PendingOperationRow row)
        {
            if (row.Cue is { } cue)
            {
                _pendingCueActions.Remove(cue);
                UpdateCommandPreview();
            }
            else
            {
                ClearPendingChanges();
            }
        }
    }

    private async void OnClearReplacementsClick(object? sender, RoutedEventArgs e)
    {
        if (!_busy && !_publishing && HasPendingChanges && await ConfirmClearChangesAsync())
            ClearPendingChanges();
    }

    private void OnReplacementSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateCommandPreview();

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = _busy || _publishing ? DragDropEffects.None
            : _draggedEntry is not null && e.Data.Contains(EntryDragFormat) && EntryDragRow(e.Source)?.DataContext is AwbEntryViewModel
                ? DragDropEffects.Move : e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (_busy || _publishing)
            return;
        if (_draggedEntry is { } dragged && e.Data.Contains(EntryDragFormat))
        {
            if (EntryDragRow(e.Source) is { DataContext: AwbEntryViewModel target } targetRow)
                MoveEntry(dragged, target, e.GetPosition(targetRow).Y >= targetRow.Bounds.Height / 2);
            e.Handled = true;
            return;
        }
        var files = e.Data.GetFiles()?.Select(item => item.TryGetLocalPath()).OfType<string>().ToArray() ?? [];
        var bankFiles = files.Where(path => Path.GetExtension(path).Equals(".acb", StringComparison.OrdinalIgnoreCase) ||
            Path.GetExtension(path).Equals(".awb", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (bankFiles.Length > 0)
        {
            var first = bankFiles[0];
            if (bankFiles.All(file => IsSamePath(Path.ChangeExtension(file, ".acb"), Path.ChangeExtension(first, ".acb"))))
                await LoadBankPairAsync(first);
            else
                ShowStatus(Local("Open one bank at a time.", "Abre un solo banco a la vez."));
            e.Handled = true;
            return;
        }

        var audio = files.Where(IsSupportedAudio).ToArray();
        var source = e.Source as Visual;
        var row = source as DataGridRow ?? source?.FindAncestorOfType<DataGridRow>();
        var entry = row?.DataContext as AwbEntryViewModel;
        if (audio.Length == 1 && entry is not null)
            await QueueReplacementAsync(entry, audio[0]);
        else if (audio.Length > 0 && _awbEntries.Count > 0 && CanQueueBankEdit())
            await AssignDroppedAudioAsync(audio, entry);
        else if (audio.Length > 0)
            ShowStatus(Local("Open a bank and choose an entry first.", "Abre un banco y elige una entrada."));
        e.Handled = true;
    }

    private void OnUseWavLoopClick(object? sender, RoutedEventArgs e)
    {
        ApplyWavLoop();
        LoopModeComboBox.SelectedIndex = _wavLoopStart is null ? 2 : 0;
        UpdatePendingLoop();
        UpdateCommandPreview();
    }

    private async void OnPreviewLoopClick(object? sender, RoutedEventArgs e)
    {
        if (_wavSamples <= 0)
        {
            AppendLog(UiText.Current.SelectAudioToPlay);
            return;
        }

        var start = (int)(LoopStartBox.Value ?? 0);
        var end = (int)(LoopEndBox.Value ?? _wavSamples);
        if (LoopModeComboBox.SelectedIndex == 2 || start < 0 || end <= start || end > _wavSamples)
        {
            AppendLog(UiText.Current.InvalidLoopRange);
            return;
        }

        await PlaySampleRangeAsync(start, loops: true);
    }

    private void OnLoopNumberChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (!_uiReady || _updatingLoopControls)
        {
            return;
        }

        if (LoopModeComboBox.SelectedIndex == 0)
            LoopModeComboBox.SelectedIndex = 1;
        NormalizeLoopNumbers();
        UpdateLoopVisuals();
        UpdatePendingLoop();
        UpdateCommandPreview();
    }

    private void OnLoopTimelineSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (!_uiReady)
        {
            return;
        }

        UpdateLoopVisuals();
    }

    private async void OnLoopTimelinePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_busy || _wavSamples <= 0 || !e.GetCurrentPoint(LoopTimeline).Properties.IsLeftButtonPressed)
            return;

        var position = e.GetPosition(LoopTimeline);
        var x = position.X;
        var sample = LoopTimeline.XToSample(x);
        var startDistance = Math.Abs(x - LoopTimeline.SampleToX(CurrentLoopStart()));
        var endDistance = Math.Abs(x - LoopTimeline.SampleToX(CurrentLoopEnd()));
        if (HasActiveLoop() && position.Y <= PlaybackTimeline.RulerHeight + 12 && Math.Min(startDistance, endDistance) <= 16)
        {
            LoopModeComboBox.SelectedIndex = 1;
            _timelineDragMode = startDistance <= endDistance ? TimelineDragMode.Start : TimelineDragMode.End;
            e.Pointer.Capture(LoopTimeline);
        }
        else
        {
            await PlaySampleRangeAsync(sample, loops: ShouldLoopPlaybackFrom(sample));
        }
    }

    private void OnLoopTimelinePointerMoved(object? sender, PointerEventArgs e)
    {
        if (_timelineDragMode == TimelineDragMode.None || _wavSamples <= 0)
        {
            return;
        }

        var sample = LoopTimeline.XToSample(e.GetPosition(LoopTimeline).X);
        var start = (int)(LoopStartBox.Value ?? 0);
        var end = (int)(LoopEndBox.Value ?? _wavSamples);
        if (_timelineDragMode == TimelineDragMode.Start)
        {
            LoopStartBox.Value = Math.Clamp(sample, 0, Math.Max(0, end - 1));
        }
        else
        {
            LoopEndBox.Value = Math.Clamp(sample, Math.Min(_wavSamples, start + 1), _wavSamples);
        }
        UpdatePendingLoop();
    }

    private void OnLoopTimelinePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _timelineDragMode = TimelineDragMode.None;
        e.Pointer.Capture(null);
    }

    private void OnLoopTimelinePointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _timelineDragMode = TimelineDragMode.None;
    }

    private async Task LoadWavInfoAsync(string path)
    {
        var result = await RunAudioCommandAsync(["wav-info", path]);
        if (result.ExitCode != 0)
        {
            ClearPreview();
            AppendLog(result.CombinedOutput);
            return;
        }

        var info = JsonSerializer.Deserialize<WavInfo>(result.Stdout, JsonOptions());
        ApplyWavInfo(info);
        AppendLog(UiText.Current.AudioInfo(_wavSamples, _wavSampleRate, DescribeLoop()));
    }

    private void ApplyWavInfo(WavInfo? info)
    {
        _wavSamples = info?.SampleCount ?? 0;
        _wavSampleRate = info?.SampleRate ?? 0;
        _wavChannels = info?.Channels ?? 2;
        _wavLoopStart = info?.Loop?.Start;
        _wavLoopEnd = info?.Loop?.End;
        LoopTimeline.Peaks = info?.Peaks ?? [];

        _updatingLoopControls = true;
        LoopStartBox.Maximum = Math.Max(0, _wavSamples);
        LoopEndBox.Maximum = Math.Max(0, _wavSamples);
        LoopStartBox.Value = _wavLoopStart ?? 0;
        LoopEndBox.Value = _wavLoopEnd ?? _wavSamples;
        LoopModeComboBox.SelectedIndex = _wavLoopStart is null ? 2 : 0;
        _updatingLoopControls = false;
        SetLoopEnabled(_wavLoopStart is not null);
        UpdateLoopVisuals();
    }

    private static ReplaceReport LoadReplaceReport(string targetAwb)
    {
        var reportPath = $"{targetAwb}.wav-replace-report.json";
        var json = File.ReadAllText(reportPath);
        var report = JsonSerializer.Deserialize<ReplaceReport>(json, JsonOptions());
        if (report is null || report.EffectiveSampleCount <= 0)
        {
            throw new InvalidDataException(UiText.Current.ReplaceReportReadFailed(reportPath));
        }

        return report;
    }

    private void LogReplaceWarnings(ReplaceReport report)
    {
        foreach (var check in report.Checks ?? [])
        {
            if (!string.Equals(check.Status, "warning", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(check.Status, "error", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var prefix = string.Equals(check.Status, "error", StringComparison.OrdinalIgnoreCase) ? "Error" : "Aviso";
            AppendLog($"{prefix}: {check.Name} - {check.Describe()}");
        }
    }

    private bool HasReplaceErrors(ReplaceReport report)
    {
        return report.Checks?.Any(check => string.Equals(check.Status, "error", StringComparison.OrdinalIgnoreCase)) == true;
    }

    private void ApplyWavLoop()
    {
        if (_wavSamples <= 0)
        {
            return;
        }

        _updatingLoopControls = true;
        LoopStartBox.Value = _wavLoopStart ?? 0;
        LoopEndBox.Value = _wavLoopEnd ?? _wavSamples;
        _updatingLoopControls = false;
        SetLoopEnabled(_wavLoopStart is not null);
        UpdateLoopVisuals();
    }

    private (int Mode, int Start, int End) CurrentLoopSnapshot()
    {
        var mode = LoopModeComboBox.SelectedIndex;
        if (mode < 0 || mode == 0 && _wavLoopStart is null)
            mode = 2;

        return (Math.Min(mode, 2), (int)(LoopStartBox.Value ?? 0), (int)(LoopEndBox.Value ?? 0));
    }

    private void AddLoopArgs(List<string> args, ReplacementJob job)
    {
        if (job.LoopMode == 2)
        {
            args.Add("--no-loop");
            return;
        }

        args.Add("--allow-hca-loop-trim");
        if (job.LoopMode == 1)
        {
            args.Add("--loop-start");
            args.Add(job.LoopStart.ToString());
            args.Add("--loop-end");
            args.Add(job.LoopEnd.ToString());
        }
    }

    private List<ReplacementJob> BuildReplacementJobs() => _replacementQueue
        .Select(item => new ReplacementJob(item.Entry, item.AudioPath, item.LoopMode, item.LoopStart, item.LoopEnd))
        .ToList();

    private static bool IsSupportedAudio(string path)
    {
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".wav" or ".flac" or ".ogg" or ".mp3" or ".m4a" or ".aac" or ".aiff" or ".aif" => true,
            _ => false
        };
    }

    private string BuildExportPath(string outputDirectory, string sourcePath, string extension)
    {
        var stem = Path.GetFileNameWithoutExtension(sourcePath);
        if (_useModSuffix && !stem.EndsWith(".mod", StringComparison.OrdinalIgnoreCase))
            stem += ".mod";
        string sourceExtension = Path.GetExtension(sourcePath);
        if (sourceExtension.Equals(extension, StringComparison.OrdinalIgnoreCase))
            extension = sourceExtension;
        return Path.Combine(outputDirectory, stem + extension);
    }

    private async Task<bool> PrepareOverwriteAsync(params string[] paths)
    {
        var existing = paths.Where(File.Exists).ToList();
        if (existing.Count == 0)
        {
            return true;
        }

        if (!await ConfirmOverwriteAsync(existing))
        {
            AppendLog(UiText.Current.OverwriteCancelled);
            return false;
        }

        return true;
    }

    private async Task<bool> ConfirmOverwriteAsync(IReadOnlyCollection<string> existingPaths)
    {
        var names = string.Join(Environment.NewLine, existingPaths.Select(path => $"- {Path.GetFileName(path)}"));
        var message = new TextBlock
        {
            Text = $"{UiText.Current.OutputExistsPrompt}{Environment.NewLine}{Environment.NewLine}{names}",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            MaxWidth = 520
        };
        var overwriteButton = new Button
        {
            Content = UiText.Current.Overwrite,
            MinWidth = 110,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var cancelButton = new Button
        {
            Content = UiText.Current.Cancel,
            IsDefault = true,
            IsCancel = true,
            MinWidth = 110,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var dialog = new Window
        {
            Title = UiText.Current.OverwriteTitle,
            Width = 560,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(18),
                Spacing = 18,
                Children =
                {
                    message,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { cancelButton, overwriteButton }
                    }
                }
            }
        };

        cancelButton.Click += (_, _) => dialog.Close(false);
        overwriteButton.Click += (_, _) => dialog.Close(true);
        return await dialog.ShowDialog<bool>(this);
    }

    private static bool IsSamePath(string first, string second)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(ResolveFilePath(first), ResolveFilePath(second), comparison);
    }

    private static string ResolveFilePath(string path)
    {
        var file = new FileInfo(path);
        if (file.LinkTarget is not null && file.ResolveLinkTarget(true) is { } target)
            file = new FileInfo(target.FullName);
        return Path.Combine(ResolveDirectoryPath(file.Directory!), file.Name);
    }

    private static string ResolveDirectoryPath(DirectoryInfo directory)
    {
        if (directory.LinkTarget is not null && directory.ResolveLinkTarget(true) is { } target)
            return target.FullName;
        return directory.Parent is { } parent
            ? Path.Combine(ResolveDirectoryPath(parent), directory.Name)
            : directory.FullName;
    }

    private static void DeleteIntermediateFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    private static void DeleteExportReports(string targetAcb, string targetAwb)
    {
        DeleteExportReportsFor(targetAcb);
        DeleteExportReportsFor(targetAwb);
    }

    private static void DeleteExportReportsFor(string target)
    {
        foreach (var path in Directory.EnumerateFiles(Path.GetDirectoryName(target) ?? ".", $"{Path.GetFileName(target)}.*report.json"))
        {
            File.Delete(path);
        }
    }

    private bool ValidateInputs(out string acbPath, out string awbPath)
    {
        acbPath = _acbPath;
        awbPath = _awbPath;
        foreach (var path in new[] { acbPath, awbPath })
        {
            if (!File.Exists(path))
            {
                ShowStatus(UiText.Current.FileMissing(path));
                return false;
            }
        }

        foreach (var path in _replacementQueue.Select(item => item.AudioPath)
            .Concat(new[] { _newEntryRequest?.AudioPath, _redirectEntryRequest?.AudioPath }.OfType<string>()))
        {
            if (!File.Exists(path))
            {
                ShowStatus(UiText.Current.QueuedFileMissing(path));
                return false;
            }
        }

        foreach (var job in BuildReplacementJobs())
        {
            if (job.LoopMode == 1 && (job.LoopStart < 0 || job.LoopEnd <= job.LoopStart))
            {
                ShowStatus(UiText.Current.InvalidLoopRangeForEntry(UiText.Current.Id, job.Entry));
                return false;
            }
        }

        return true;
    }

    private void NormalizeLoopNumbers()
    {
        if (_wavSamples <= 0)
        {
            return;
        }

        _updatingLoopControls = true;
        var start = (int)(LoopStartBox.Value ?? 0);
        var end = (int)(LoopEndBox.Value ?? _wavSamples);
        start = Math.Clamp(start, 0, Math.Max(0, _wavSamples - 1));
        end = Math.Clamp(end, start + 1, _wavSamples);
        LoopStartBox.Value = start;
        LoopEndBox.Value = end;
        _updatingLoopControls = false;
    }

    private void UpdateLoopVisuals()
    {
        var start = LoopModeComboBox.SelectedIndex == 2 ? 0 : (int)(LoopStartBox.Value ?? 0);
        var end = LoopModeComboBox.SelectedIndex == 2 ? 0 : (int)(LoopEndBox.Value ?? _wavSamples);

        LoopTimeline.TotalSamples = _wavSamples;
        LoopTimeline.SampleRate = _useTimeUnits ? _wavSampleRate : 0;
        UpdateLoopTimeFields();
        LoopTimeline.LoopStart = start;
        LoopTimeline.LoopEnd = end;
        LoopTimeline.HasLoop = HasActiveLoop();
        PreviewLoopButton.IsEnabled = LoopTimeline.HasLoop;
        UseWavLoopButton.IsEnabled = _wavLoopStart is not null;
        UpdatePlaybackVisuals();
        LoopSummaryTextBlock.IsVisible = _showAudioMetadata && _wavSamples > 0;
        LoopSummaryTextBlock.Text = _wavSamples > 0
            ? Local($"{FormatSeconds(_wavSamples)} · {_wavSampleRate:N0} Hz · {_wavChannels} ch",
                $"{FormatSeconds(_wavSamples)} · {_wavSampleRate:N0} Hz · {_wavChannels} {(_wavChannels == 1 ? "canal" : "canales")}")
            : "";
    }

    private void SetLoopEnabled(bool enabled)
    {
        LoopModeComboBox.IsEnabled = _wavSamples > 0;
        LoopStartBox.IsEnabled = enabled;
        LoopEndBox.IsEnabled = LoopStartTime.IsEnabled = LoopEndTime.IsEnabled = enabled;
        LoopTimeline.Opacity = _wavSamples > 0 ? 1 : 0.45;
    }

    private void SetPlayerSource(string path)
    {
        StopPlayback();
        ReleaseStreamingPreview();
        _playerSourcePath = path;
        _playbackBaseSample = 0;
        _playbackEndSample = _wavSamples;
        _playbackDurationSamples = _wavSamples;
        _playbackOffset = TimeSpan.Zero;
        UpdatePlaybackVisuals();
        PlaybackButton.Content = "▶";
    }

    private Task StartPlaybackAsync() => PlaySampleRangeAsync(0, loops: HasActiveLoop());

    private async Task PlaySampleRangeAsync(int startSample, bool loops)
    {
        if (streamingPreview is { } stream)
        {
            await PlayStreamingAsync(stream, startSample, loops);
            return;
        }
        if (_playerSourcePath is not { } source || !File.Exists(source) || _wavSamples <= 0 || _wavSampleRate <= 0)
            return;

        startSample = Math.Clamp(startSample, 0, _wavSamples - 1);
        var endSample = loops ? CurrentLoopEnd() : _wavSamples;
        StopPlayback();
        var request = _playbackRequest;
        var plan = AudioPlaybackPlanner.Create(source, _wavSamples, _wavSampleRate, startSample,
            CurrentLoopStart(), CurrentLoopEnd(), loopEnabled: loops);
        if (TryStartSoundFlowPlayback(plan, out _))
        {
            _playbackDurationSamples = endSample - startSample;
            BeginPlayback(plan.PlayStartSample, endSample, loops);
            return;
        }

        var clipPath = Path.Combine(_dataRoot, "work", _playbackSession, $"{request}.wav");
        var args = loops
            ? new List<string> { "loop-audio", source, "--output", clipPath,
                "--play-start", startSample.ToString(CultureInfo.InvariantCulture),
                "--loop-start", CurrentLoopStart().ToString(CultureInfo.InvariantCulture),
                "--loop-end", endSample.ToString(CultureInfo.InvariantCulture) }
            : new List<string> { "clip-audio", source, "--output", clipPath,
                "--start-sample", startSample.ToString(CultureInfo.InvariantCulture),
                "--end-sample", endSample.ToString(CultureInfo.InvariantCulture) };
        args.AddRange(["--sample-rate", _wavSampleRate.ToString(CultureInfo.InvariantCulture)]);
        var result = await RunAudioCommandAsync(args);
        if (_playbackRequest != request)
            return;
        if (result.ExitCode != 0)
        {
            AppendLog(result.CombinedOutput);
            ShowStatus(Local("Could not play audio. See the log.", "No se pudo reproducir el audio. Consulta el registro."));
            return;
        }

        var clipInfo = JsonSerializer.Deserialize<PlaybackClipReport>(result.Stdout, JsonOptions());
        _playbackDurationSamples = clipInfo?.SampleCount ?? (endSample - startSample);
        // The fallback clip starts at zero; the timeline still uses the source position.
        var clip = AudioPlaybackPlanner.Create(clipPath, _playbackDurationSamples, _wavSampleRate, 0, 0,
            _playbackDurationSamples, loopEnabled: false);
        if (TryStartSoundFlowPlayback(clip, out _) || TryStartProcessPlayback(clipPath, out _))
            BeginPlayback(startSample, endSample, loops);
        else
            OpenWithSystemPlayer(clipPath);
    }

    private void BeginPlayback(int baseSample, int endSample, bool loops)
    {
        _playbackBaseSample = baseSample;
        _playbackEndSample = endSample;
        _playbackLoops = loops;
        _playbackOffset = TimeSpan.Zero;
        _playbackStartedAt = DateTime.UtcNow;
        PlaybackButton.Content = "■";
        _playbackTimer.Start();
    }

    private bool TryStartSoundFlowPlayback(AudioPlaybackPlan plan, out string? error)
    {
        return _soundFlowPlayer.TryPlay(
            plan.SourcePath,
            plan.SampleRate,
            _wavChannels,
            plan.PlayStartSample,
            plan.Kind == PlaybackPlanKind.LoopPreview ? plan.LoopStartSample : null,
            plan.Kind == PlaybackPlanKind.LoopPreview ? plan.LoopEndSample : null,
            out error);
    }

    private bool TryStartProcessPlayback(string path, out string? error)
    {
        error = null;
        if (!OperatingSystem.IsMacOS())
        {
            return false;
        }

        var startInfo = new ProcessStartInfo("afplay", [path])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        _playbackProcess = Process.Start(startInfo);
        if (_playbackProcess is null)
        {
            error = UiText.Current.PlayerStartFailed;
            return false;
        }

        if (_playbackProcess.WaitForExit(120))
        {
            var stderr = _playbackProcess.StandardError.ReadToEnd().Trim();
            _playbackProcess.Dispose();
            _playbackProcess = null;
            error = string.IsNullOrWhiteSpace(stderr)
                ? UiText.Current.PlayerCannotPlay
                : UiText.Current.PlayerCannotPlayWithError(stderr);
            return false;
        }

        return true;
    }

    private void StopPlayback()
    {
        _playbackRequest++;
        if (streamSeek is not null)
        {
            streamSeek.Cancel();
            ShowStatus("");
        }
        streamBufferWait?.Cancel();
        _playbackTimer.Stop();
        _soundFlowPlayer.Stop();
        if (_playbackProcess is not null)
        {
            try
            {
                if (!_playbackProcess.HasExited)
                {
                    _playbackProcess.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Best effort cleanup for platform players.
            }
            finally
            {
                _playbackProcess.Dispose();
                _playbackProcess = null;
            }
        }

        _playbackOffset = TimeSpan.Zero;
        _playbackBaseSample = 0;
        _playbackEndSample = _wavSamples;
        _playbackDurationSamples = _wavSamples;
        _playbackLoops = false;
        if (PlaybackButton is not null)
        {
            PlaybackButton.Content = "▶";
        }
        UpdatePlaybackVisuals();
    }

    private void OnPlaybackTimerTick(object? sender, EventArgs e)
    {
        if (_soundFlowPlayer.IsActive)
        {
            if (!_soundFlowPlayer.IsPlaying)
            {
                StopPlayback();
                return;
            }
        }
        else if (_playbackProcess is null || _playbackProcess.HasExited)
        {
            StopPlayback();
            return;
        }

        if (streamingPreview is { } stream)
        {
            if (stream.DecodeError is { } error)
                ReportStreamFailure(error);
            else if (_soundFlowPlayer.StreamingPendingFrame is >= 0 and var requested)
                ResumeStreamBuffer(stream, requested);
            UpdatePlaybackVisuals();
            return;
        }
        if (!_playbackLoops && CurrentPlaybackPosition().TotalSeconds >= AudioDuration().TotalSeconds)
        {
            StopPlayback();
            return;
        }

        UpdatePlaybackVisuals();
    }

    private TimeSpan CurrentPlaybackPosition()
    {
        return _playbackOffset + (DateTime.UtcNow - _playbackStartedAt);
    }

    private int CurrentPlaybackSample()
    {
        if (_soundFlowPlayer.StreamingPosition is { } position)
            return position / Math.Max(1, _wavChannels);
        if (_wavSampleRate <= 0)
        {
            return _playbackBaseSample;
        }

        var elapsedSamples = Math.Max(0, (int)Math.Round(CurrentPlaybackPosition().TotalSeconds * _wavSampleRate));
        if (_playbackLoops && HasActiveLoop())
        {
            var loopStart = CurrentLoopStart();
            var loopEnd = CurrentLoopEnd();
            var introSamples = Math.Max(0, loopEnd - _playbackBaseSample);
            if (elapsedSamples < introSamples)
            {
                return Math.Clamp(_playbackBaseSample + elapsedSamples, 0, Math.Max(0, _wavSamples));
            }

            var loopLength = Math.Max(1, loopEnd - loopStart);
            return loopStart + (elapsedSamples - introSamples) % loopLength;
        }

        return Math.Clamp(_playbackBaseSample + elapsedSamples, 0, Math.Max(0, _wavSamples));
    }

    private TimeSpan AudioDuration()
    {
        var sampleCount = _playbackDurationSamples > 0
            ? _playbackDurationSamples
            : _playbackEndSample > _playbackBaseSample ? _playbackEndSample - _playbackBaseSample : _wavSamples;
        return _wavSampleRate <= 0 || sampleCount <= 0
            ? TimeSpan.Zero
            : TimeSpan.FromSeconds(sampleCount / (double)_wavSampleRate);
    }

    private void UpdatePlaybackVisuals()
    {
        if (LoopTimeline is null)
        {
            return;
        }

        LoopTimeline.PlayheadSample = CurrentPlaybackSample();
    }

    private bool HasActiveLoop()
    {
        var mode = LoopModeComboBox.SelectedIndex;
        return (mode == 1 || mode == 0 && _wavLoopStart is not null) &&
            _wavSamples > 0 && CurrentLoopEnd() > CurrentLoopStart();
    }

    private bool ShouldLoopPlaybackFrom(int sample)
    {
        return HasActiveLoop() && sample < CurrentLoopEnd();
    }

    private int CurrentLoopStart()
    {
        return Math.Clamp((int)(LoopStartBox.Value ?? 0), 0, Math.Max(0, _wavSamples - 1));
    }

    private int CurrentLoopEnd()
    {
        return Math.Clamp((int)(LoopEndBox.Value ?? _wavSamples), CurrentLoopStart() + 1, Math.Max(CurrentLoopStart() + 1, _wavSamples));
    }

    private string DescribeLoop()
    {
        if (LoopModeComboBox.SelectedIndex == 2 || _wavSamples <= 0)
        {
            return UiText.Current.NoLoopLower;
        }

        var start = (int)(LoopStartBox.Value ?? 0);
        var end = (int)(LoopEndBox.Value ?? _wavSamples);
        return $"{start}..{end} ({FormatSeconds(end - start)})";
    }

    private string FormatSeconds(int samples)
    {
        return _wavSampleRate <= 0 ? "0.000 s" : $"{samples / (double)_wavSampleRate:0.000} s";
    }

    private void UpdateCommandPreview()
    {
        if (!_uiReady)
            return;

        UpdatePendingRows();
        var count = _replacementQueue.Count + _pendingCueActions.Count + (HasSpecialChange ? 1 : 0);
        ReplacementQueueGrid.IsVisible = RemoveChangeButton.IsVisible = count > 0;
        CommandPreviewTextBlock.IsVisible = count == 0;
        ChangesHeading.Text = count == 0
            ? Local("Pending changes", "Cambios pendientes")
            : Local($"Pending changes ({count})", $"Cambios pendientes ({count})");
        CommandPreviewTextBlock.Text = count switch
        {
            0 => Local("No changes", "Sin cambios"),
            1 => Local("1 change", "1 cambio"),
            _ => Local($"{count} changes", $"{count} cambios")
        };
        var bankOpen = _bankLoaded;
        OpenBankButton.IsVisible = !bankOpen;
        var enabled = !_busy && !_publishing && bankOpen;
        var selectedCount = AwbEntriesGrid.SelectedItems.Count;
        var entry = AwbEntriesGrid.SelectedItem as AwbEntryViewModel;
        SaveBankMenuItem.IsEnabled = enabled && HasPendingChanges;
        ExportEntriesMenuItem.IsEnabled = ContextExportEntriesItem.IsEnabled = enabled && selectedCount > 0;
        ExportEntriesMenuItem.Header = ContextExportEntriesItem.Header = selectedCount > 1
            ? Local($"Export {selectedCount} entries as WAV…", $"Exportar {selectedCount} entradas como WAV…")
            : Local("Export selection as WAV…", "Exportar selección como WAV…");
        AddEntryMenuItem.IsEnabled = enabled && selectedCount == 1;
        RenameEntryMenuItem.IsEnabled = ContextRenameItem.IsEnabled =
            DeleteEntryMenuItem.IsEnabled = ContextDeleteItem.IsEnabled = enabled && selectedCount == 1;
        SubstituteMenuItem.IsEnabled = ContextSubstituteItem.IsEnabled = enabled && selectedCount == 1;
        RemoveChangeButton.IsEnabled = RemoveReplacementMenuItem.IsEnabled =
            enabled && ReplacementQueueGrid.SelectedItem is not null;
        ClearReplacementsMenuItem.IsEnabled = enabled && HasPendingChanges;
        PlaybackButton.IsEnabled = enabled && (entry is not null || _playerSourcePath is not null || streamingPreview is not null);
        var substitution = _loopEditorItem is not null;
        OriginalButton.Classes.Set("source-active", !substitution);
        ReplacementButton.Classes.Set("source-active", substitution);
        OriginalButton.IsEnabled = enabled && substitution;
        ReplacementButton.IsEnabled = enabled && !substitution && entry is not null &&
            _replacementQueue.Any(item => item.Entry == entry.Id);
        EntrySearchBox.IsEnabled = enabled;
        OpenBankButton.IsEnabled = !_busy && !_publishing;
        OpenBankMenuItem.IsEnabled = !_publishing;
    }

    private void UpdatePendingRows()
    {
        IEnumerable<object> rows = _replacementQueue.Cast<object>().Concat(_pendingCueActions.Select(cue =>
            new PendingOperationRow(cue.Kind == "rename" ? Local("Rename", "Renombrado") : Local("Deletion", "Eliminación"),
                cue.AwbId, _awbEntries.FirstOrDefault(entry => entry.Id == cue.AwbId)?.PrimaryCue ?? cue.OldName,
                cue.NewName ?? Path.GetFileName(_acbPath), "", cue)));

        if (_newEntryRequest is { } add)
            rows = rows.Append(new PendingOperationRow(Local("Creation", "Creación"), null, add.CueName,
                Path.GetFileName(add.AudioPath), add.AudioPath, null));
        else if (_redirectEntryRequest is { } redirect)
            rows = rows.Append(new PendingOperationRow(Local("Replacement", "Sustitución"),
                _awbEntries.FirstOrDefault(entry => entry.CueNames.Contains(redirect.CueName))?.Id, redirect.CueName,
                Path.GetFileName(redirect.AudioPath), redirect.AudioPath, null));
        var pending = rows.ToArray();
        if (ReplacementQueueGrid.ItemsSource is object[] current && current.SequenceEqual(pending))
            return;

        var selected = ReplacementQueueGrid.SelectedItem;
        ReplacementQueueGrid.ItemsSource = pending;
        if (selected is not null && pending.Contains(selected))
            ReplacementQueueGrid.SelectedItem = selected;
    }

    private async Task<string?> PickFileAsync(string title, IReadOnlyList<FilePickerFileType> filters)
    {
        var options = new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = filters
        };
        if (Directory.Exists(_lastSourceDirectory) && await StorageProvider.TryGetFolderFromPathAsync(_lastSourceDirectory) is { } start)
        {
            options.SuggestedStartLocation = start;
        }
        var files = await StorageProvider.OpenFilePickerAsync(options);
        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (!string.IsNullOrWhiteSpace(path))
        {
            _lastSourceDirectory = Path.GetDirectoryName(path) ?? "";
            SavePreferences();
        }
        return path;
    }

    private static Window CreateOptionsDialog(string title, StackPanel content, Button accept, string cancelLabel)
    {
        var cancel = new Button { Content = cancelLabel, IsCancel = true };
        content.Margin = new Thickness(18);
        content.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 8, 0, 0),
            Children = { cancel, accept }
        });
        var dialog = new Window
        {
            Title = title, Width = 500, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = content
        };
        cancel.Click += (_, _) => dialog.Close(false);
        return dialog;
    }

    private static async Task<string?> PickDirectoryAsync(string title, string? start, IStorageProvider provider)
    {
        var options = new FolderPickerOpenOptions { Title = title, AllowMultiple = false };
        if (!string.IsNullOrWhiteSpace(start) && Directory.Exists(start) && await provider.TryGetFolderFromPathAsync(start) is { } folder)
        {
            options.SuggestedStartLocation = folder;
        }
        var folders = await provider.OpenFolderPickerAsync(options);
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private async Task LoadBankPairAsync(string path)
    {
        if (_busy || _publishing)
            return;
        var extension = Path.GetExtension(path);
        if (!extension.Equals(".acb", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".awb", StringComparison.OrdinalIgnoreCase))
            return;
        var isAcb = extension.Equals(".acb", StringComparison.OrdinalIgnoreCase);
        var acb = isAcb ? path : FindBankCompanion(path, ".acb");
        var awb = isAcb ? FindBankCompanion(path, ".awb") : path;
        if (!File.Exists(acb) || !File.Exists(awb))
        {
            var missing = !File.Exists(acb) ? ".acb" : ".awb";
            ShowStatus(Local($"Missing companion {missing} file.", $"Falta el archivo {missing} del banco."));
            var companion = await PickFileAsync(Local($"Locate the companion {missing} file", $"Localizar el archivo {missing}"),
                [new FilePickerFileType(missing.ToUpperInvariant()) { Patterns = ["*" + missing] }]);
            if (companion is null) return;
            if (missing == ".acb") acb = companion;
            else awb = companion;
        }
        await OpenBankAsync(acb, awb);
    }

    private static string FindBankCompanion(string path, string extension)
    {
        var companion = Path.ChangeExtension(path, extension);
        if (File.Exists(companion) || !Directory.Exists(Path.GetDirectoryName(path)))
            return companion;
        return Directory.EnumerateFiles(Path.GetDirectoryName(path)!)
            .FirstOrDefault(file => string.Equals(Path.GetFileName(file), Path.GetFileName(companion), StringComparison.OrdinalIgnoreCase))
            ?? companion;
    }

    private async Task OpenBankAsync(string acb, string awb)
    {
        var entries = await ReadBankEntriesAsync(acb, awb);
        if (entries is null || !await ConfirmLeaveBankAsync())
            return;

        _sourceAcbPath = acb;
        _sourceAwbPath = awb;
        SetOpenBank(acb, awb, entries, null);
        ShowStatus("");
    }

    private void SetOpenBank(string acb, string awb, AwbEntryViewModel[] entries, int? selectedId)
    {
        ClearPreview();
        _acbPath = acb;
        _awbPath = awb;
        _bankLoaded = true;
        _awbEntries.Clear();
        _awbEntries.AddRange(entries);
        ApplySavedRowOrder();
        AwbEntriesGrid.SelectedItem = null;
        EntrySearchBox.Text = "";
        FilterEntries();
        AwbEntriesGrid.SelectedItem = _awbEntries.FirstOrDefault(entry => entry.Id == selectedId);
        SavePreferences();
    }

    private async Task RestorePreviousSessionAsync()
    {
        if (File.Exists(_acbPath) && File.Exists(_awbPath))
        {
            var entries = await ReadBankEntriesAsync(_acbPath, _awbPath);
            if (entries is not null)
            {
                var selected = entries.FirstOrDefault(entry =>
                    (_selectorModeIndex == 0 ? entry.Id : entry.Index) == _restoredEntryNumber);
                SetOpenBank(_acbPath, _awbPath, entries, selected?.Id);
            }
        }
        else if (File.Exists(_acbPath) || File.Exists(_awbPath))
        {
            ShowStatus(UiText.Current.BankPairMissing);
        }
    }

    private void LoadPreferences()
    {
        if (!File.Exists(_preferencesPath))
        {
            return;
        }

        try
        {
            _loadingPreferences = true;
            var json = File.ReadAllText(_preferencesPath);
            var preferences = JsonSerializer.Deserialize<UserPreferences>(json, PreferenceJsonOptions());
            if (preferences is null)
            {
                return;
            }

            _acbPath = preferences.AcbPath ?? "";
            _awbPath = preferences.AwbPath ?? "";
            _sourceAcbPath = string.IsNullOrWhiteSpace(preferences.SourceAcbPath) ? _acbPath : preferences.SourceAcbPath;
            _sourceAwbPath = string.IsNullOrWhiteSpace(preferences.SourceAwbPath) ? _awbPath : preferences.SourceAwbPath;
            OutputDirectoryTextBox.Text = string.IsNullOrWhiteSpace(preferences.OutputDirectory)
                ? Path.Combine(_dataRoot, "work")
                : preferences.OutputDirectory;
            _lastSourceDirectory = string.IsNullOrWhiteSpace(preferences.LastSourceDirectory)
                ? Path.GetDirectoryName(new[] { preferences.AudioPath, preferences.AwbPath, preferences.AcbPath }.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path)) ?? "") ?? ""
                : preferences.LastSourceDirectory;
            _lastEntryExportDirectory = string.IsNullOrWhiteSpace(preferences.LastEntryExportDirectory)
                ? preferences.OutputDirectory ?? ""
                : preferences.LastEntryExportDirectory;
            var language = preferences.Language == "es" ? "es" : "en";
            UiText.LanguageCode = language;
            _selectorModeIndex = Math.Clamp(preferences.SelectorModeIndex, 0, 1);
            _useTimeUnits = preferences.UseTimeUnits;
            _showAudioMetadata = preferences.ShowAudioMetadata;
            _entryColumns = preferences.EntryColumns is { Length: 5 } columns && columns.Any(value => value)
                ? columns : [true, true, false, preferences.ShowAudioType, true];
            if (TryReadPaletteColor(preferences.PaletteColor, out _)) _paletteColor = preferences.PaletteColor!;
            _rowOrders = preferences.RowOrders ?? new(StringComparer.Ordinal);
            _savedColumnOrder = preferences.ColumnOrder ?? [];
            _restoredEntryNumber = preferences.EntryNumber;
            _keepHca = preferences.KeepHca;
            _keepReports = preferences.KeepReports;
            _useModSuffix = preferences.UseModSuffix;
            _savedAwbColumnWidths = preferences.AwbColumnWidths is { Count: 6 } previous
                ? [previous[_selectorModeIndex == 0 ? 1 : 0], previous[4], previous[2], previous[3]]
                : preferences.AwbColumnWidths ?? [];
            if (_savedAwbColumnWidths is { Count: 4 } widths)
                _savedAwbColumnWidths = [widths[0], widths[1], 100, widths[2], widths[3]];
            _savedQueueColumnWidths = preferences.QueueColumnWidths ?? [];
        }
        catch (Exception ex)
        {
            AppendLog(UiText.Current.PreferencesLoadFailed(ex.Message));
        }
        finally
        {
            _loadingPreferences = false;
        }
    }

    private void SavePreferences()
    {
        if (!_uiReady || _loadingPreferences)
        {
            return;
        }

        try
        {
            var preferences = new UserPreferences
            {
                AcbPath = _acbPath.Trim(),
                AwbPath = _awbPath.Trim(),
                SourceAcbPath = _sourceAcbPath,
                SourceAwbPath = _sourceAwbPath,
                OutputDirectory = OutputDirectoryTextBox.Text?.Trim() ?? "",
                LastSourceDirectory = _lastSourceDirectory,
                LastEntryExportDirectory = _lastEntryExportDirectory,
                Language = UiText.LanguageCode,
                ShowAudioType = _entryColumns[3],
                EntryColumns = _entryColumns,
                UseTimeUnits = _useTimeUnits,
                ShowAudioMetadata = _showAudioMetadata,
                PaletteColor = _paletteColor,
                RowOrders = _rowOrders,
                ColumnOrder = AwbEntriesGrid.Columns.Select(column => column.DisplayIndex).ToArray(),
                SelectorModeIndex = Math.Clamp(_selectorModeIndex, 0, 1),
                EntryNumber = AwbEntriesGrid.SelectedItem is AwbEntryViewModel selected
                    ? (_selectorModeIndex == 0 ? selected.Id : selected.Index) : -1,
                KeepHca = _keepHca,
                KeepReports = _keepReports,
                UseModSuffix = _useModSuffix,
                AwbColumnWidths = ReadColumnWidths(AwbEntriesGrid),
                QueueColumnWidths = ReadColumnWidths(ReplacementQueueGrid)
            };

            Directory.CreateDirectory(Path.GetDirectoryName(_preferencesPath)!);
            File.WriteAllText(_preferencesPath, JsonSerializer.Serialize(preferences, PreferenceJsonOptions()));
        }
        catch (Exception ex)
        {
            AppendLog(UiText.Current.PreferencesSaveFailed(ex.Message));
        }
    }

    private List<double> _savedAwbColumnWidths = [];
    private List<double> _savedQueueColumnWidths = [];

    private void AttachColumnPreferenceHandlers()
    {
        foreach (var column in AwbEntriesGrid.Columns.Concat(ReplacementQueueGrid.Columns))
        {
            column.PropertyChanged += (_, _) =>
            {
                if (_uiReady) SavePreferences();
            };
        }
    }

    private void RestoreColumnWidths()
    {
        ApplyColumnWidths(AwbEntriesGrid.Columns, _savedAwbColumnWidths);
        RestoreDisplayOrder();
        ApplyColumnWidths(ReplacementQueueGrid.Columns, _savedQueueColumnWidths);
    }

    private static void ApplyColumnWidths(IList<DataGridColumn> columns, IReadOnlyList<double> widths)
    {
        for (var i = 0; i < columns.Count && i < widths.Count; i++)
        {
            if (widths[i] > 0 && double.IsFinite(widths[i]))
            {
                columns[i].Width = new DataGridLength(widths[i], DataGridLengthUnitType.Pixel);
            }
        }
    }

    private static List<double> ReadColumnWidths(DataGrid grid)
    {
        return grid.Columns.Select(column => column.Width.IsAbsolute ? column.Width.Value : 0).ToList();
    }

    private async Task RunBusyAsync(Func<Task> action)
    {
        _busy = true;
        MainMenu.IsEnabled = false;
        AwbEntriesGrid.IsEnabled = ReplacementQueueGrid.IsEnabled = PlayerPanel.IsEnabled = LoopTimeline.IsEnabled = false;
        UpdateCommandPreview();
        try
        {
            await action();
        }
        finally
        {
            _busy = false;
            MainMenu.IsEnabled = true;
            AwbEntriesGrid.IsEnabled = ReplacementQueueGrid.IsEnabled = PlayerPanel.IsEnabled = LoopTimeline.IsEnabled = true;
            UpdateCommandPreview();
        }
    }

    private Task<ProcessResult> RunAudioCommandAsync(IReadOnlyList<string> arguments) =>
        Task.Run(() =>
        {
            try
            {
                return new ProcessResult(0, CriCommands.Run(arguments, _audioRoot, _dataRoot), "");
            }
            catch (HcaKeyUnavailableException exception)
            {
                return new ProcessResult(1, "", exception.Message, MissingHcaKey: true);
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or InvalidOperationException
                or InvalidDataException or FormatException or OverflowException or System.ComponentModel.Win32Exception or HttpRequestException
                or JsonException or UnauthorizedAccessException or NotSupportedException)
            {
                return new ProcessResult(1, "", exception.Message);
            }
        });

    private static JsonSerializerOptions JsonOptions()
    {
        return new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
    }

    private static JsonSerializerOptions PreferenceJsonOptions()
    {
        return new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            WriteIndented = true
        };
    }

    internal static string ResolveAudioRoot()
    {
        var explicitRoot = Environment.GetEnvironmentVariable("L5_AUDIO_ROOT");
        if (IsAudioRoot(explicitRoot))
        {
            return Path.GetFullPath(explicitRoot!);
        }

        var directory = AppContext.BaseDirectory;
        while (!string.IsNullOrWhiteSpace(directory))
        {
            if (IsAudioRoot(directory))
            {
                return directory;
            }

            var parent = Directory.GetParent(directory);
            if (parent is null)
            {
                break;
            }

            directory = parent.FullName;
        }

        return AppContext.BaseDirectory;
    }

    private static bool IsAudioRoot(string? path)
    {
        return !string.IsNullOrWhiteSpace(path) &&
            (File.Exists(Path.Combine(path, "Lilac.AudioTool.slnx")) ||
             Directory.Exists(Path.Combine(path, "tools", "CriHcaToolRuntime")));
    }

    internal static string ResolveDataRoot()
    {
        var explicitRoot = Environment.GetEnvironmentVariable("L5_AUDIO_DATA_ROOT");
        if (!string.IsNullOrWhiteSpace(explicitRoot))
        {
            return Path.GetFullPath(explicitRoot);
        }

        var basePath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(basePath))
        {
            basePath = AppContext.BaseDirectory;
        }

        return Path.Combine(basePath, "LilacAudioTool");
    }

    private static void OpenWithSystemPlayer(string path)
    {
        ProcessStartInfo startInfo;
        if (OperatingSystem.IsMacOS())
        {
            startInfo = new ProcessStartInfo("open", [path]);
        }
        else if (OperatingSystem.IsWindows())
        {
            startInfo = new ProcessStartInfo(path) { UseShellExecute = true };
        }
        else
        {
            startInfo = new ProcessStartInfo("xdg-open", [path]);
        }

        Process.Start(startInfo);
    }

    private void AppendLog(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        _log.AppendLine($"[{DateTime.Now:HH:mm:ss}] {text.Trim()}");
    }

    private sealed record ProcessResult(int ExitCode, string Stdout, string Stderr, bool MissingHcaKey = false)
    {
        public string CombinedOutput => string.Join(Environment.NewLine, new[] { Stdout, Stderr }.Where(static value => !string.IsNullOrWhiteSpace(value)));
    }

    private sealed record AwbEntryViewModel(int Index, int Id, string Extension, long Size, string Name, List<string> CueNames, double? Duration)
    {
        public string PrimaryCue => FirstCueOrTechnicalId();
        public string CueTooltip => CueDetails;
        public string DisplayDuration => Duration is { } seconds ? PlaybackTimeline.FormatClock(seconds) : "—";
        public string DisplaySize => Size >= 1024 * 1024
            ? $"{Size / (1024d * 1024):0.##} MiB"
            : Size >= 1024 ? $"{Size / 1024d:0.#} KiB" : $"{Size} B";
        public string ExactSize => $"{Size:N0} B";
        public string CueDetails => CueNames.Count == 0 ? UiText.Current.NoResolvedName : string.Join(Environment.NewLine, CueNames);

        private string FirstCueOrTechnicalId()
        {
            if (!string.IsNullOrWhiteSpace(Name))
            {
                return Name;
            }

            return CueNames.FirstOrDefault(static name => !string.IsNullOrWhiteSpace(name)) ?? UiText.Current.NoResolvedName;
        }
    }

    private sealed record ReplacementJob(int Entry, string AudioPath, int LoopMode, int LoopStart, int LoopEnd)
    {
        public string Label => $"ID {Entry} · {Path.GetFileName(AudioPath)}";
    }

    private sealed record NewEntryRequest(string CueName, int TemplateAwbId, string AudioPath);
    private sealed record RedirectEntryRequest(string CueName, int TemplateAwbId, string AudioPath);
    private sealed record CueAction(string Kind, int AwbId, string OldName, string? NewName);

    private sealed class ReplacementQueueItem(
        int entry, string entryName, string audioPath, int loopMode, int loopStart, int loopEnd) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public int Entry { get; } = entry;
        public string EntryName { get; } = entryName;
        public string AudioPath { get; } = audioPath;
        public int LoopMode { get; private set; } = loopMode;
        public int LoopStart { get; private set; } = loopStart;
        public int LoopEnd { get; private set; } = loopEnd;
        public string Mode => Local("Replacement", "Sustitución");
        public string AudioName => Path.GetFileName(AudioPath);
        public string DetailTooltip => LoopMode == 2 ? AudioPath : $"{AudioPath}{Environment.NewLine}{LoopStart} - {LoopEnd}";
        public void SetLoop(int mode, int start, int end)
        {
            LoopMode = mode;
            LoopStart = start;
            LoopEnd = end;
            OnPropertyChanged(nameof(DetailTooltip));
        }

        public void RefreshLanguage() => OnPropertyChanged(nameof(Mode));

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    private sealed class UiText
    {
        public static string LanguageCode { get; set; } = "en";
        private static bool IsSpanish => LanguageCode == "es";
        public static UiText Current => IsSpanish ? Spanish : English;

        private static UiText Spanish { get; } = new()
        {
            Open = "Abrir…",
            Save = "Guardar…",
            Settings = "Ajustes",
            EntryIdentifier = "Identificador de entrada",
            ShowAudioType = "Mostrar tipo de audio",
            Language = "Idioma",
            PlayEntry = "Reproducir",
            Replace = "Sustituir",
            AddEntry = "Nueva entrada",
            Rename = "Renombrar",
            Delete = "Eliminar",
            ExportEntries = "Exportar WAV",
            Remove = "Quitar de la cola",
            Clear = "Vaciar cola",
            UseSmpl = "Cargar bucle original",
            PreviewLoop = "Reproducir bucle",
            KeepHca = "Guardar audio codificado junto al AWB",
            KeepReports = "Guardar informes de exportación",
            UseModSuffix = "Añadir sufijo .mod",
            FileMenu = "Archivo",
            EditMenu = "Editar",
            ExportOptions = "Opciones de exportación",
            Operation = "Registro",
            Mode = "Modo",
            Entry = "Entrada",
            Audio = "Audio",
            Index = "Índice",
            Id = "ID",
            Type = "Tipo",
            Size = "Tamaño",
            PrimaryCue = "Nombre",
            NoResolvedName = "Nombre no resuelto en el ACB cargado",
            AutoWavSmpl = "Bucle del archivo",
            Manual = "Manual",
            NoLoop = "Sin bucle",
            AudioMissingPrefix = "No existe el archivo en cola",
            OutputExistsPrompt = "Ya existen archivos de salida. ¿Quieres sobrescribirlos?",
            OverwriteTitle = "Sobreescribir salida",
            Overwrite = "Sobreescribir",
            Cancel = "Cancelar",
            OverwriteCancelled = "Exportación cancelada: la salida ya existe.",
            BankListsClearedForBankChange = "Listas limpiadas al cambiar de banco ACB/AWB.",
            OutputMatchesSource = "Para sobrescribir el banco original, sustituye juntos los archivos ACB y AWB.",
            NoAvailableReplacementEntry = "No hay más entradas disponibles en la lista cargada.",
            Unknown = "desconocido",
            PluginCheckFailed = "No se pudieron comprobar las herramientas de audio.",
            SelectAwbBeforeInspect = "Selecciona un AWB antes de leer las entradas.",
            SelectAwbBeforePreview = "Selecciona un AWB antes de reproducir una entrada.",
            SelectAwbBeforeExport = "Selecciona una o varias entradas de un AWB para exportarlas.",
            EntryWavExported = path => $"WAV exportado: {path}",
            PreviewFailed = "No se pudo preparar la entrada para reproducirla.",
            SelectAudioToPlay = "Selecciona una entrada o un audio de la cola para reproducirlo.",
            AddReplacementRequired = "Añade al menos un reemplazo.",
            UpdatingBankInfo = "Actualizando datos del banco...",
            PickReplacementAudioTitle = "Seleccionar audio de reemplazo",
            PickNewEntryAudioTitle = "Seleccionar audio para la nueva entrada",
            SelectEntryBeforeAction = "Selecciona una entrada antes de realizar esta acción.",
            RenameEntryTitle = "Renombrar entrada",
            RenameEntryPrompt = "Escribe el nuevo nombre del cue:",
            DeleteEntryTitle = "Eliminar entrada",
            DeleteEntryPrompt = cue => $"¿Quieres eliminar el cue «{cue}»? El audio AWB se conservará como espacio no utilizado.",
            CueActionCannotBatch = "Las acciones de cue se exportan por separado; limpia la cola de sustituciones antes de exportar.",
            CueActionQueued = (name, action) => $"Acción en cola: {action} «{name}».",
            NewEntryNameTitle = "Nombre de la nueva entrada",
            NewEntryNamePrompt = "Escribe el nombre exacto del cue nuevo:",
            SelectBankBeforeNewEntry = "Carga y lee un banco ACB/AWB antes de añadir una entrada nueva.",
            NewEntryCannotBatch = "La nueva entrada se exporta por separado; limpia la cola de sustituciones antes de exportar.",
            TemplateNameMissing = "La entrada elegida no tiene un nombre de cue utilizable.",
            NewEntryExported = cue => $"Nueva entrada exportada: {cue}",
            RedirectEntryQueued = (cue, id) => $"Redirección en cola: {cue} (nuevo audio desde la plantilla ID {id})",
            RedirectEntryExported = cue => $"Audio nuevo asignado al cue: {cue}",
            RedirectPreview = cue => $"Se añadirá un audio nuevo y se redirigirá el cue «{cue}».",
            NewEntryPreview = cue => $"Se añadirá la nueva entrada «{cue}».",
            CueActionPreview = (action, cue) => $"Se exportará la acción {action} para «{cue}».",
            Accept = "Aceptar",
            SelectReplacementBeforeQueue = "Selecciona un audio de reemplazo antes de añadirlo a la cola.",
            AudioMetadataMissing = "No se pudo leer la duración directamente. Se normalizará al exportar.",
            SelectOutputFolder = "Selecciona una carpeta de salida.",
            InvalidLoopRange = "El rango de loop manual no es válido.",
            ReadEntriesBeforeIndexPatch = "Para usar índice, primero lee las entradas del AWB.",
            BankPairMissing = "No se encontró el par ACB/AWB junto al archivo seleccionado.",
            NoLoopLower = "sin bucle",
            PlayerStartFailed = "No se pudo iniciar el reproductor integrado.",
            PlayerCannotPlay = "El reproductor integrado no pudo reproducir ese archivo.",
            PickBankTitle = "Seleccionar ACB/AWB",
            PickAudioTitle = "Seleccionar audio",
            PickExportFolderTitle = "Seleccionar carpeta de exportación",
            PickEntryExportTitle = "Seleccionar carpeta para los WAV"
        };

        private static UiText English { get; } = new()
        {
            Open = "Open…",
            Save = "Save…",
            Settings = "Settings",
            EntryIdentifier = "Entry identifier",
            ShowAudioType = "Show audio type",
            Language = "Language",
            PlayEntry = "Play",
            Replace = "Replace",
            AddEntry = "New entry",
            Rename = "Rename",
            Delete = "Delete",
            ExportEntries = "Export WAV",
            Remove = "Remove from queue",
            Clear = "Clear queue",
            UseSmpl = "Load original loop",
            PreviewLoop = "Play loop",
            KeepHca = "Keep encoded audio next to the AWB",
            KeepReports = "Keep export reports",
            UseModSuffix = "Append .mod suffix",
            FileMenu = "File",
            EditMenu = "Edit",
            ExportOptions = "Export options",
            Operation = "Log",
            Mode = "Mode",
            Entry = "Entry",
            Audio = "Audio",
            Index = "Index",
            Id = "ID",
            Type = "Type",
            Size = "Size",
            PrimaryCue = "Name",
            NoResolvedName = "No name resolved from the loaded ACB",
            AutoWavSmpl = "File loop",
            Manual = "Manual",
            NoLoop = "No loop",
            AudioMissingPrefix = "Queued file does not exist",
            OutputExistsPrompt = "Output files already exist. Do you want to overwrite them?",
            OverwriteTitle = "Overwrite output",
            Overwrite = "Overwrite",
            Cancel = "Cancel",
            OverwriteCancelled = "Export cancelled: output already exists.",
            BankListsClearedForBankChange = "Lists cleared after changing the ACB/AWB bank.",
            OutputMatchesSource = "To overwrite the original bank, replace its ACB and AWB files together.",
            NoAvailableReplacementEntry = "There are no more available entries in the loaded list.",
            Unknown = "unknown",
            PluginCheckFailed = "Audio tools could not be checked.",
            SelectAwbBeforeInspect = "Select an AWB before reading entries.",
            SelectAwbBeforePreview = "Select an AWB before playing an entry.",
            SelectAwbBeforeExport = "Select one or more entries from an AWB to export.",
            EntryWavExported = path => $"WAV exported: {path}",
            PreviewFailed = "The entry could not be prepared for playback.",
            SelectAudioToPlay = "Select an entry or queued audio to play it.",
            AddReplacementRequired = "Add at least one replacement.",
            UpdatingBankInfo = "Updating bank data...",
            PickReplacementAudioTitle = "Select replacement audio",
            PickNewEntryAudioTitle = "Select audio for the new entry",
            SelectEntryBeforeAction = "Select an entry before performing this action.",
            RenameEntryTitle = "Rename entry",
            RenameEntryPrompt = "Enter the new cue name:",
            DeleteEntryTitle = "Delete entry",
            DeleteEntryPrompt = cue => $"Delete cue \"{cue}\"? The AWB audio will remain as unused space.",
            CueActionCannotBatch = "Cue actions are exported separately. Clear the replacement queue before exporting.",
            CueActionQueued = (name, action) => $"Queued action: {action} \"{name}\".",
            NewEntryNameTitle = "New entry name",
            NewEntryNamePrompt = "Enter the exact name for the new cue:",
            SelectBankBeforeNewEntry = "Load and read an ACB/AWB bank before adding a new entry.",
            NewEntryCannotBatch = "The new entry is exported separately. Clear the replacement queue before exporting.",
            TemplateNameMissing = "The selected entry has no usable cue name.",
            NewEntryExported = cue => $"New entry exported: {cue}",
            RedirectEntryQueued = (cue, id) => $"Redirect queued: {cue} (new audio from template ID {id})",
            RedirectEntryExported = cue => $"New audio assigned to cue: {cue}",
            RedirectPreview = cue => $"A new audio payload will be added and cue \"{cue}\" will be redirected.",
            NewEntryPreview = cue => $"New entry \"{cue}\" will be added.",
            CueActionPreview = (action, cue) => $"The {action} action for \"{cue}\" will be exported.",
            Accept = "Accept",
            SelectReplacementBeforeQueue = "Select replacement audio before adding it to the queue.",
            AudioMetadataMissing = "Duration could not be read directly. The file will be normalized on export.",
            SelectOutputFolder = "Select an output folder.",
            InvalidLoopRange = "The manual loop range is invalid.",
            ReadEntriesBeforeIndexPatch = "Read the AWB entries before using index mode.",
            BankPairMissing = "No matching ACB/AWB pair was found next to the selected file.",
            NoLoopLower = "no loop",
            PlayerStartFailed = "The built-in player could not be started.",
            PlayerCannotPlay = "The built-in player could not play that file.",
            PickBankTitle = "Select ACB/AWB",
            PickAudioTitle = "Select audio",
            PickExportFolderTitle = "Select export folder",
            PickEntryExportTitle = "Select folder for WAV files"
        };

        public string Open { get; init; } = "";
        public string Save { get; init; } = "";
        public string Settings { get; init; } = "";
        public string EntryIdentifier { get; init; } = "";
        public string ShowAudioType { get; init; } = "";
        public string Language { get; init; } = "";
        public string PlayEntry { get; init; } = "";
        public string Replace { get; init; } = "";
        public string AddEntry { get; init; } = "";
        public string Rename { get; init; } = "";
        public string Delete { get; init; } = "";
        public string ExportEntries { get; init; } = "";
        public string Remove { get; init; } = "";
        public string Clear { get; init; } = "";
        public string UseSmpl { get; init; } = "";
        public string PreviewLoop { get; init; } = "";
        public string KeepHca { get; init; } = "";
        public string KeepReports { get; init; } = "";
        public string UseModSuffix { get; init; } = "";
        public string FileMenu { get; init; } = "";
        public string EditMenu { get; init; } = "";
        public string ExportOptions { get; init; } = "";
        public string Operation { get; init; } = "";
        public string Mode { get; init; } = "";
        public string Entry { get; init; } = "";
        public string Audio { get; init; } = "";
        public string Index { get; init; } = "";
        public string Id { get; init; } = "";
        public string Type { get; init; } = "";
        public string Size { get; init; } = "";
        public string PrimaryCue { get; init; } = "";
        public string NoResolvedName { get; init; } = "";
        public string AutoWavSmpl { get; init; } = "";
        public string Manual { get; init; } = "";
        public string NoLoop { get; init; } = "";
        public string AudioMissingPrefix { get; init; } = "";
        public string OutputExistsPrompt { get; init; } = "";
        public string OverwriteTitle { get; init; } = "";
        public string Overwrite { get; init; } = "";
        public string Cancel { get; init; } = "";
        public string OverwriteCancelled { get; init; } = "";
        public string BankListsClearedForBankChange { get; init; } = "";
        public string OutputMatchesSource { get; init; } = "";
        public string NoAvailableReplacementEntry { get; init; } = "";
        public string Unknown { get; init; } = "";
        public string PluginCheckFailed { get; init; } = "";
        public string SelectAwbBeforeInspect { get; init; } = "";
        public string SelectAwbBeforePreview { get; init; } = "";
        public string SelectAwbBeforeExport { get; init; } = "";
        public Func<string, string> EntryWavExported { get; init; } = _ => "";
        public string PreviewFailed { get; init; } = "";
        public string SelectAudioToPlay { get; init; } = "";
        public string AddReplacementRequired { get; init; } = "";
        public string UpdatingBankInfo { get; init; } = "";
        public string PickReplacementAudioTitle { get; init; } = "";
        public string PickNewEntryAudioTitle { get; init; } = "";
        public string SelectEntryBeforeAction { get; init; } = "";
        public string RenameEntryTitle { get; init; } = "";
        public string RenameEntryPrompt { get; init; } = "";
        public string DeleteEntryTitle { get; init; } = "";
        public Func<string, string> DeleteEntryPrompt { get; init; } = _ => "";
        public string CueActionCannotBatch { get; init; } = "";
        public Func<string, string, string> CueActionQueued { get; init; } = (_, _) => "";
        public string NewEntryNameTitle { get; init; } = "";
        public string NewEntryNamePrompt { get; init; } = "";
        public string SelectBankBeforeNewEntry { get; init; } = "";
        public string NewEntryCannotBatch { get; init; } = "";
        public string TemplateNameMissing { get; init; } = "";
        public Func<string, string> NewEntryExported { get; init; } = _ => "";
        public Func<string, int, string> RedirectEntryQueued { get; init; } = (_, _) => "";
        public Func<string, string> RedirectEntryExported { get; init; } = _ => "";
        public Func<string, string> RedirectPreview { get; init; } = _ => "";
        public Func<string, string> NewEntryPreview { get; init; } = _ => "";
        public Func<string, string, string> CueActionPreview { get; init; } = (_, _) => "";
        public string Accept { get; init; } = "";
        public string SelectReplacementBeforeQueue { get; init; } = "";
        public string AudioMetadataMissing { get; init; } = "";
        public string SelectOutputFolder { get; init; } = "";
        public string InvalidLoopRange { get; init; } = "";
        public string ReadEntriesBeforeIndexPatch { get; init; } = "";
        public string BankPairMissing { get; init; } = "";
        public string NoLoopLower { get; init; } = "";
        public string PlayerStartFailed { get; init; } = "";
        public string PlayerCannotPlay { get; init; } = "";
        public string PickBankTitle { get; init; } = "";
        public string PickAudioTitle { get; init; } = "";
        public string PickExportFolderTitle { get; init; } = "";
        public string PickEntryExportTitle { get; init; } = "";

        public string AudioMissing(string path) => $"{AudioMissingPrefix}: {path}";
        public string NewEntryQueued(string cue, int templateId) => IsSpanish
            ? $"Nueva entrada en cola: {cue} (plantilla ID {templateId})"
            : $"New entry queued: {cue} (template ID {templateId})";
        public string AudioRoot(string path) => IsSpanish ? $"Raíz: {path}" : $"Root: {path}";
        public string DataRoot(string path) => IsSpanish ? $"Datos: {path}" : $"Data: {path}";
        public string PreferencesPath(string path) => IsSpanish ? $"Preferencias: {path}" : $"Preferences: {path}";
        public string PluginAvailable(string name, string source, string path) => IsSpanish ? $"Herramienta lista: {name} ({source}) {path}" : $"Tool ready: {name} ({source}) {path}";
        public string PluginUnavailable(string name, string error) => IsSpanish ? $"Herramienta no disponible: {name}. {error}" : $"Tool unavailable: {name}. {error}";
        public string AwbInspected(int count) => IsSpanish ? $"Entradas leídas: {count}." : $"Entries read: {count}.";
        public string PreviewReady(string decoder, string path) => IsSpanish ? $"Listo para reproducir ({decoder}): {path}" : $"Ready to play ({decoder}): {path}";
        public string BuildingAwb(int current, int total, string label) => IsSpanish ? $"Generando audio ({current}/{total}): {label}" : $"Building audio ({current}/{total}): {label}";
        public string PatchingBank(int current, int total) => IsSpanish ? $"Actualizando banco ({current}/{total})..." : $"Updating bank ({current}/{total})...";
        public string Done(string path) => IsSpanish ? $"Listo: {path}" : $"Done: {path}";
        public string AudioInfo(int samples, int sampleRate, string loop) => IsSpanish ? $"Audio: {samples} muestras, {sampleRate} Hz, loop: {loop}." : $"Audio: {samples} samples, {sampleRate} Hz, loop: {loop}.";
        public string Queued(string file, string mode, int entry) => IsSpanish ? $"Cola: {file} -> {mode} {entry}" : $"Queued: {file} -> {mode} {entry}";
        public string FileMissing(string path) => IsSpanish ? $"No existe el archivo: {path}" : $"File not found: {path}";
        public string QueuedFileMissing(string path) => IsSpanish ? $"No existe el archivo en cola: {path}" : $"Queued file not found: {path}";
        public string InvalidLoopRangeForEntry(string mode, int entry) => IsSpanish ? $"El rango de loop manual no es válido para {mode} {entry}." : $"The manual loop range is invalid for {mode} {entry}.";
        public string InvalidReplacementTarget(string mode, int entry) => IsSpanish ? $"No se añadió a la cola: {mode} {entry} no está disponible." : $"Not queued: {mode} {entry} is not available.";
        public string AudioSummary(int samples, string duration, string loop) => IsSpanish ? $"Audio: {samples} muestras ({duration}). Loop: {loop}." : $"Audio: {samples} samples ({duration}). Loop: {loop}.";
        public string PlayerCannotPlayWithError(string error) => IsSpanish ? $"El reproductor integrado no pudo reproducir ese archivo: {error}" : $"The built-in player could not play that file: {error}";
        public string ReplaceReportReadFailed(string path) => IsSpanish ? $"No se pudo leer el informe de reemplazo: {path}" : $"Replacement report could not be read: {path}";
        public string SingleReplacementPreview(string mode, string selectorValue, string patchId) => IsSpanish ? $"Se exportará 1 reemplazo: {mode} {selectorValue} -> entrada {patchId}." : $"1 replacement will be exported: {mode} {selectorValue} -> entry {patchId}.";
        public string BatchReplacementPreview(int count) => IsSpanish ? $"Se exportarán {count} reemplazos en este banco." : $"{count} replacements will be exported in this bank.";
        public string PreferencesLoadFailed(string message) => IsSpanish ? $"No se pudieron cargar preferencias: {message}" : $"Preferences could not be loaded: {message}";
        public string PreferencesSaveFailed(string message) => IsSpanish ? $"No se pudieron guardar preferencias: {message}" : $"Preferences could not be saved: {message}";
    }

    private sealed class UserPreferences
    {
        public string AcbPath { get; set; } = "";
        public string AwbPath { get; set; } = "";
        public string SourceAcbPath { get; set; } = "";
        public string SourceAwbPath { get; set; } = "";
        public string AudioPath { get; set; } = "";
        public string OutputDirectory { get; set; } = "";
        public string Language { get; set; } = "en";
        public int SelectorModeIndex { get; set; }
        public bool ShowAudioType { get; set; } = true;
        public bool[]? EntryColumns { get; set; }
        public bool UseTimeUnits { get; set; }
        public bool ShowAudioMetadata { get; set; } = true;
        public string? PaletteColor { get; set; }
        public Dictionary<string, int[]>? RowOrders { get; set; }
        public int[]? ColumnOrder { get; set; }
        public int EntryNumber { get; set; }
        public bool KeepHca { get; set; }
        public bool KeepReports { get; set; }
        public bool UseModSuffix { get; set; }
        public string LastSourceDirectory { get; set; } = "";
        public string LastEntryExportDirectory { get; set; } = "";
        public List<double> AwbColumnWidths { get; set; } = [];
        public List<double> QueueColumnWidths { get; set; } = [];
    }

    private sealed class AwbMetadata
    {
        public List<AwbEntryMetadata>? Entries { get; set; }
    }

    private sealed class AwbEntryMetadata
    {
        public int Index { get; set; }
        public int Id { get; set; }
        public long Size { get; set; }
        public double? Duration { get; set; }
        public string? Extension { get; set; }
        public string? Name { get; set; }
        [JsonPropertyName("cue_names")]
        public List<string>? CueNames { get; set; }
    }

    private sealed class WavInfo
    {
        [JsonPropertyName("sample_count")]
        public int SampleCount { get; set; }
        [JsonPropertyName("sample_rate")]
        public int SampleRate { get; set; }
        [JsonPropertyName("channels")]
        public int Channels { get; set; }
        [JsonPropertyName("loop")]
        public WavLoop? Loop { get; set; }
        [JsonPropertyName("peaks")]
        public double[] Peaks { get; set; } = [];
    }

    private sealed class WavLoop
    {
        [JsonPropertyName("start")]
        public int Start { get; set; }
        [JsonPropertyName("end")]
        public int End { get; set; }
    }

    private sealed class PlaybackClipReport
    {
        [JsonPropertyName("sample_count")]
        public int SampleCount { get; set; }
    }

    private sealed class ReplaceReport
    {
        [JsonPropertyName("effective_sample_count")]
        public int EffectiveSampleCount { get; set; }
        [JsonPropertyName("loop_start")]
        public int? LoopStart { get; set; }
        [JsonPropertyName("loop_end")]
        public int? LoopEnd { get; set; }
        [JsonPropertyName("prepared_wav_info")]
        public PreparedWavInfo? PreparedWavInfo { get; set; }
        [JsonPropertyName("checks")]
        public List<ReplaceCheck>? Checks { get; set; }
    }

    private sealed class PreviewReport
    {
        [JsonPropertyName("wav")]
        public string? Wav { get; set; }
        [JsonPropertyName("decoder")]
        public string? Decoder { get; set; }
        [JsonPropertyName("cached")]
        public bool Cached { get; set; }
        [JsonPropertyName("wav_info")]
        public WavInfo? WavInfo { get; set; }
        [JsonPropertyName("loop")]
        public WavLoop? Loop { get; set; }
        [JsonPropertyName("sample_count")]
        public int? SampleCount { get; set; }
        [JsonPropertyName("sample_rate")]
        public int? SampleRate { get; set; }
    }

    private sealed class PreparedWavInfo
    {
        [JsonPropertyName("sample_rate")]
        public int? SampleRate { get; set; }
        [JsonPropertyName("channels")]
        public int? Channels { get; set; }
    }

    private sealed class ReplaceCheck
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
        [JsonPropertyName("status")]
        public string? Status { get; set; }
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; set; }

        public string Describe()
        {
            if (Extra is null || Extra.Count == 0)
            {
                return "revisa el reporte generado.";
            }

            return string.Join(", ", Extra.Select(item => $"{item.Key}={FormatJsonValue(item.Value)}"));
        }

        private static string FormatJsonValue(JsonElement value)
        {
            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() ?? "",
                JsonValueKind.Number => value.ToString(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Null => "null",
                _ => value.GetRawText()
            };
        }
    }

    private sealed class PluginReport
    {
        [JsonPropertyName("checks")]
        public List<PluginCheck>? Checks { get; set; }
    }

    private sealed class PluginCheck
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
        [JsonPropertyName("available")]
        public bool Available { get; set; }
        [JsonPropertyName("path")]
        public string? Path { get; set; }
        [JsonPropertyName("source")]
        public string? Source { get; set; }
        [JsonPropertyName("error")]
        public string? Error { get; set; }
    }

    private enum TimelineDragMode
    {
        None,
        Start,
        End
    }
}
