using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using ClipBridge.Models;
using ClipBridge.Native;
using ClipBridge.Services;
using ClipBridge.Views;
using Forms = System.Windows.Forms;

namespace ClipBridge;

public partial class MainWindow : Window
{
    private const int MaxHistoryItems = 25;

    private readonly SettingsService _settingsService = new();
    private readonly KeyboardTyperService _typerService = new();
    private readonly WindowsOcrService _ocrService = new();
    private readonly ScreenCaptureService _captureService = new();
    private readonly GlobalHotkeyManager _hotkeyManager = new();
    private readonly ClipboardMonitor _clipboardMonitor = new();
    private readonly DropzoneServer _dropzoneServer = new();

    private readonly ObservableCollection<ClipboardEntry> _history = new();
    private Forms.NotifyIcon? _trayIcon;
    private AppSettings _settings = new();
    private bool _suppressOptionEvents;
    private bool _suppressClipboardRefresh;
    private bool _isExiting;
    private string? _selectedFilePath;

    public MainWindow()
    {
        InitializeComponent();
        InitializeControls();
        InitializeTrayIcon();

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        Closed += MainWindow_Closed;
    }

    private void InitializeControls()
    {
        _settings = _settingsService.Load();

        _suppressOptionEvents = true;
        QuickTypingModeCombo.ItemsSource = Enum.GetValues<TypingMode>();
        FileShellCombo.ItemsSource = Enum.GetValues<TargetShellType>();

        var ocrLangs = _ocrService.GetAvailableLanguages();
        OcrLanguageCombo.ItemsSource = ocrLangs.Select(l => new OcrLanguageItem(l.Tag, $"{l.DisplayName} ({l.Tag})")).ToList();
        OcrLanguageCombo.DisplayMemberPath = nameof(OcrLanguageItem.Label);
        OcrLanguageCombo.SelectedValuePath = nameof(OcrLanguageItem.Tag);

        HistoryListBox.ItemsSource = _history;
        ApplySettingsToUi();
        _suppressOptionEvents = false;
    }

    private void InitializeTrayIcon()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open ClipBridge", null, (_, _) => RestoreFromTray());
        menu.Items.Add("Snip Screen OCR", null, async (_, _) => await RunScreenOcrAsync());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitApplication());

        _trayIcon = new Forms.NotifyIcon
        {
            Text = "ClipBridge — Browser Remote Clipboard",
            Icon = System.Drawing.SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _clipboardMonitor.ClipboardChanged += (_, _) => Dispatcher.Invoke(RefreshFromClipboard);
        _clipboardMonitor.Attach(this);

        _dropzoneServer.TextReceivedFromRemote += (_, text) => Dispatcher.Invoke(() =>
        {
            SetClipboardTextSafe(text);
            EditorTextBox.Text = text;
            AddHistoryEntry(ClipboardEntrySource.DropzoneReceived, text);
            SetStatus($"Received {text.Length} chars from Dropzone and copied to Local Clipboard.");
        });

        _dropzoneServer.FileReceivedFromRemote += (_, item) => Dispatcher.Invoke(() =>
        {
            RefreshDropzoneFiles();
            SetStatus($"Received file '{item.Name}' ({item.SizeBytes / 1024.0:F1} KB) via Dropzone.");
        });

        RegisterHotkeys();
        RefreshFromClipboard();
    }

    private void ApplySettingsToUi()
    {
        QuickTypingModeCombo.SelectedItem = _settings.TypingMode;
        QuickDelayBox.Text = _settings.KeystrokeDelayMs.ToString();
        QuickNormalizeCheck.IsChecked = _settings.NormalizeNewlines;
        QuickTrimNewlineCheck.IsChecked = _settings.TrimTrailingNewline;
        QuickCleanOcrCheck.IsChecked = _settings.CleanOcrWhitespace;

        FileShellCombo.SelectedItem = _settings.DefaultFileShell;
        DropzonePortBox.Text = _settings.DropzonePort.ToString();

        PasteHotkeyBox.Text = _settings.PasteHotkey;
        OcrHotkeyBox.Text = _settings.OcrSnipHotkey;
        AbortHotkeyBox.Text = _settings.AbortHotkey;
        NewlineDelayBox.Text = _settings.NewlineDelayMs.ToString();
        MaxCharsBox.Text = _settings.MaxAutoTypeLength.ToString();
        MinimizeToTrayCheck.IsChecked = _settings.MinimizeToTrayOnClose;

        if (OcrLanguageCombo.ItemsSource is IReadOnlyList<OcrLanguageItem> langs && langs.Count > 0)
        {
            var match = langs.FirstOrDefault(l => string.Equals(l.Tag, _settings.OcrLanguageTag, StringComparison.OrdinalIgnoreCase));
            OcrLanguageCombo.SelectedItem = match ?? langs[0];
        }
    }

    private void RegisterHotkeys()
    {
        _hotkeyManager.UnregisterAll();
        var errors = new List<string>();

        if (!_hotkeyManager.TryRegister(_settings.PasteHotkey, () => Dispatcher.InvokeAsync(RunHotkeyPasteAsync), out var pasteErr))
        {
            errors.Add($"Paste: {pasteErr}");
        }

        if (!_hotkeyManager.TryRegister(_settings.OcrSnipHotkey, () => Dispatcher.InvokeAsync(RunScreenOcrAsync), out var ocrErr))
        {
            errors.Add($"OCR: {ocrErr}");
        }

        if (!_hotkeyManager.TryRegister(_settings.AbortHotkey, () => _typerService.CancelCurrent(), out var abortErr))
        {
            errors.Add($"Abort: {abortErr}");
        }

        HotkeySummaryText.Text = $"Paste: {_settings.PasteHotkey}  |  OCR: {_settings.OcrSnipHotkey}  |  Abort: {_settings.AbortHotkey}/Esc";

        if (errors.Count > 0)
        {
            SetStatus("Hotkey warning: " + string.Join(" ", errors), isWarning: true);
        }
        else
        {
            SetStatus("Hotkeys active. Ready.");
        }
    }

    private async Task RunHotkeyPasteAsync()
    {
        var text = GetClipboardTextSafe();
        if (string.IsNullOrEmpty(text))
        {
            SetStatus("Local clipboard has no text to type.", isWarning: true);
            return;
        }

        await ExecuteAutoTypeAsync(text);
    }

    private async Task ExecuteAutoTypeAsync(string text)
    {
        if (_typerService.IsTyping)
        {
            SetStatus("Already typing; press Esc or Stop to cancel.", isWarning: true);
            return;
        }

        SetTypingUiState(true);
        var progress = new Progress<TypingProgress>(p =>
        {
            StatusBadgeText.Text = $"Typing {p.TypedCharacters}/{p.TotalCharacters}";
        });

        var result = await _typerService.TypeTextAsync(text, _settings, progress);
        SetTypingUiState(false);

        SetStatus(result.Message, isWarning: !result.Completed);
    }

    private async Task RunDelayedAutoTypeAsync(string text)
    {
        for (var sec = 2; sec >= 1; sec--)
        {
            SetStatus($"Click inside your remote browser window... typing in {sec}s");
            await Task.Delay(1000);
        }

        await ExecuteAutoTypeAsync(text);
    }

    private async Task RunScreenOcrAsync()
    {
        try
        {
            SetStatus("Select screen area to OCR...");

            // Brief pause so any triggered menu or tooltip closes cleanly before capture
            await Task.Delay(120);

            using var fullScreen = _captureService.CaptureVirtualScreen();
            var overlay = new SnipOverlayWindow(fullScreen);
            var ok = overlay.ShowDialog() == true;

            if (!ok || overlay.CapturedRegion is null)
            {
                SetStatus("Screen OCR cancelled.");
                return;
            }

            using var region = overlay.CapturedRegion;
            var recognized = await _ocrService.RecognizeAsync(
                region,
                _settings.OcrLanguageTag,
                _settings.CleanOcrWhitespace);

            if (string.IsNullOrWhiteSpace(recognized))
            {
                SetStatus("No text detected in selected region.", isWarning: true);
                return;
            }

            SetClipboardTextSafe(recognized);
            EditorTextBox.Text = recognized;
            AddHistoryEntry(ClipboardEntrySource.OcrCapture, recognized);

            if (_dropzoneServer.IsRunning)
            {
                _dropzoneServer.SetSharedText(recognized);
            }

            SetStatus($"OCR copied {recognized.Length} chars to Local Clipboard.");
            ShowTrayNotification("ClipBridge OCR", $"Copied {recognized.Length} chars to clipboard.");
        }
        catch (Exception ex)
        {
            SetStatus($"OCR failed: {ex.Message}", isWarning: true);
        }
    }

    private void RefreshFromClipboard()
    {
        if (_suppressClipboardRefresh) return;

        var text = GetClipboardTextSafe();
        if (!string.IsNullOrEmpty(text))
        {
            if (!string.Equals(EditorTextBox.Text, text, StringComparison.Ordinal))
            {
                EditorTextBox.Text = text;
            }

            AddHistoryEntry(ClipboardEntrySource.LocalClipboard, text);

            if (_dropzoneServer.IsRunning)
            {
                _dropzoneServer.SetSharedText(text);
            }
            return;
        }

        var files = GetClipboardFilesSafe();
        if (files.Count > 0)
        {
            LoadFileForEncoding(files[0]);
            AddHistoryEntry(ClipboardEntrySource.LocalClipboard, string.Empty, files);
            SetStatus($"Detected copied file: {Path.GetFileName(files[0])} (open File Transfer tab to send).");
        }
    }

    private void AddHistoryEntry(ClipboardEntrySource source, string text, IReadOnlyList<string>? files = null)
    {
        var fileList = files ?? Array.Empty<string>();
        if (_history.Count > 0)
        {
            var latest = _history[0];
            if (!latest.HasFiles && fileList.Count == 0 && string.Equals(latest.Text, text, StringComparison.Ordinal))
            {
                return;
            }
        }

        _history.Insert(0, new ClipboardEntry
        {
            Source = source,
            Text = text,
            FilePaths = fileList
        });

        while (_history.Count > MaxHistoryItems)
        {
            _history.RemoveAt(_history.Count - 1);
        }
    }

    private void LoadFileForEncoding(string filePath)
    {
        if (!File.Exists(filePath)) return;

        _selectedFilePath = filePath;
        SelectedFilePathBox.Text = filePath;

        var shell = FileShellCombo.SelectedItem is TargetShellType s ? s : _settings.DefaultFileShell;
        var encoded = FileTransferEncoder.EncodeFile(filePath, shell);
        EncodedCommandBox.Text = encoded.Command;
        FileEncodeInfoText.Text = $"{encoded.OriginalBytes / 1024.0:F1} KB → {encoded.Command.Length:N0} chars";
        FileWarningText.Text = encoded.Warning ?? string.Empty;
    }

    private async void PasteToRemoteButton_Click(object sender, RoutedEventArgs e)
    {
        var text = GetClipboardTextSafe();
        if (string.IsNullOrEmpty(text))
        {
            text = EditorTextBox.Text;
        }

        if (string.IsNullOrEmpty(text))
        {
            SetStatus("Nothing in clipboard or buffer to paste.", isWarning: true);
            return;
        }

        await RunDelayedAutoTypeAsync(text);
    }

    private async void TypeEditorBuffer_Click(object sender, RoutedEventArgs e)
    {
        var text = EditorTextBox.Text;
        if (string.IsNullOrEmpty(text))
        {
            SetStatus("Buffer is empty.", isWarning: true);
            return;
        }

        await RunDelayedAutoTypeAsync(text);
    }

    private async void SnipOcrButton_Click(object sender, RoutedEventArgs e) => await RunScreenOcrAsync();

    private void StopTypingButton_Click(object sender, RoutedEventArgs e) => _typerService.CancelCurrent();

    private void CopyBufferToClipboard_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(EditorTextBox.Text)) return;
        SetClipboardTextSafe(EditorTextBox.Text);
        SetStatus("Copied buffer to Local Clipboard.");
    }

    private void PullClipboard_Click(object sender, RoutedEventArgs e)
    {
        RefreshFromClipboard();
        SetStatus("Refreshed from Local Clipboard.");
    }

    private void ClearBuffer_Click(object sender, RoutedEventArgs e)
    {
        EditorTextBox.Clear();
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        _history.Clear();
        SetStatus("History cleared.");
    }

    private void EditorTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        CharCountText.Text = $"{EditorTextBox.Text.Length:N0} chars";
    }

    private void HistoryListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HistoryListBox.SelectedItem is not ClipboardEntry entry) return;

        if (entry.HasFiles)
        {
            LoadFileForEncoding(entry.FilePaths[0]);
            SetStatus($"Loaded file '{Path.GetFileName(entry.FilePaths[0])}' into File Transfer.");
        }
        else
        {
            EditorTextBox.Text = entry.Text;
            SetClipboardTextSafe(entry.Text);
            SetStatus("Loaded history item into buffer and Local Clipboard.");
        }
    }

    private void QuickOptionChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressOptionEvents) return;

        if (QuickTypingModeCombo.SelectedItem is TypingMode mode)
        {
            _settings.TypingMode = mode;
        }

        _settings.NormalizeNewlines = QuickNormalizeCheck.IsChecked == true;
        _settings.TrimTrailingNewline = QuickTrimNewlineCheck.IsChecked == true;
        _settings.CleanOcrWhitespace = QuickCleanOcrCheck.IsChecked == true;
        _settingsService.Save(_settings);
    }

    private void QuickDelayBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_suppressOptionEvents) return;

        if (int.TryParse(QuickDelayBox.Text, out var ms))
        {
            _settings.KeystrokeDelayMs = ms;
            _settings = SettingsService.Normalize(_settings);
            QuickDelayBox.Text = _settings.KeystrokeDelayMs.ToString();
            _settingsService.Save(_settings);
        }
    }

    private void BrowseFileButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select a file to send to remote terminal"
        };
        if (dialog.ShowDialog() == true)
        {
            LoadFileForEncoding(dialog.FileName);
        }
    }

    private void FileDropBorder_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void FileDropBorder_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            LoadFileForEncoding(files[0]);
        }
    }

    private void FileShellCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressOptionEvents) return;

        if (FileShellCombo.SelectedItem is TargetShellType shell)
        {
            _settings.DefaultFileShell = shell;
            _settingsService.Save(_settings);
            if (!string.IsNullOrEmpty(_selectedFilePath))
            {
                LoadFileForEncoding(_selectedFilePath);
            }
        }
    }

    private async void TypeFileCommandButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(EncodedCommandBox.Text))
        {
            SetStatus("Select or drop a file first.", isWarning: true);
            return;
        }

        await RunDelayedAutoTypeAsync(EncodedCommandBox.Text);
    }

    private void CopyFileCommandButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(EncodedCommandBox.Text)) return;
        SetClipboardTextSafe(EncodedCommandBox.Text);
        SetStatus("Copied encoded file command to Local Clipboard.");
    }

    private void ToggleDropzoneButton_Click(object sender, RoutedEventArgs e)
    {
        if (_dropzoneServer.IsRunning)
        {
            _dropzoneServer.Stop();
            ToggleDropzoneButton.Content = "Start Dropzone";
            DropzonePinText.Text = string.Empty;
            DropzoneUrlsBox.Clear();
            SetStatus("Local Web Dropzone stopped.");
            return;
        }

        if (!int.TryParse(DropzonePortBox.Text, out var port) || port < 1024 || port > 65535)
        {
            SetStatus("Enter a valid port between 1024 and 65535.", isWarning: true);
            return;
        }

        try
        {
            _settings.DropzonePort = port;
            _settingsService.Save(_settings);

            _dropzoneServer.Start(port);
            _dropzoneServer.SetSharedText(EditorTextBox.Text);

            ToggleDropzoneButton.Content = "Stop Dropzone";
            DropzonePinText.Text = $"PIN: {_dropzoneServer.Pin}";
            DropzoneUrlsBox.Text = string.Join(Environment.NewLine, _dropzoneServer.GetAccessUrls());
            RefreshDropzoneFiles();
            SetStatus($"Dropzone listening on port {port}.");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not start Dropzone: {ex.Message}", isWarning: true);
        }
    }

    private void AddDropzoneFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Select file to share via Dropzone" };
        if (dialog.ShowDialog() == true)
        {
            var item = _dropzoneServer.AddLocalFile(dialog.FileName);
            RefreshDropzoneFiles();
            SetStatus($"Shared '{item.Name}' in Dropzone.");
        }
    }

    private void PushDropzoneText_Click(object sender, RoutedEventArgs e)
    {
        _dropzoneServer.SetSharedText(EditorTextBox.Text);
        SetStatus("Updated Dropzone shared text.");
    }

    private void OpenDropzoneFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_dropzoneServer.StorageFolder);
        Process.Start(new ProcessStartInfo
        {
            FileName = _dropzoneServer.StorageFolder,
            UseShellExecute = true
        });
    }

    private void RefreshDropzoneFiles()
    {
        DropzoneFilesList.ItemsSource = _dropzoneServer
            .GetFiles()
            .Select(f => $"{f.Name}  ({f.SizeBytes / 1024.0:F1} KB) — {f.AddedAt:HH:mm:ss}")
            .ToList();
    }

    private void SaveSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var candidate = _settings.Clone();
        candidate.PasteHotkey = PasteHotkeyBox.Text.Trim();
        candidate.OcrSnipHotkey = OcrHotkeyBox.Text.Trim();
        candidate.AbortHotkey = AbortHotkeyBox.Text.Trim();

        if (!GlobalHotkeyManager.TryParse(candidate.PasteHotkey, out var pasteSpec, out var err1))
        {
            SetStatus($"Invalid Paste hotkey: {err1}", isWarning: true);
            return;
        }
        if (!GlobalHotkeyManager.TryParse(candidate.OcrSnipHotkey, out var ocrSpec, out var err2))
        {
            SetStatus($"Invalid OCR hotkey: {err2}", isWarning: true);
            return;
        }
        if (!GlobalHotkeyManager.TryParse(candidate.AbortHotkey, out var abortSpec, out var err3))
        {
            SetStatus($"Invalid Abort hotkey: {err3}", isWarning: true);
            return;
        }

        candidate.PasteHotkey = pasteSpec.CanonicalText;
        candidate.OcrSnipHotkey = ocrSpec.CanonicalText;
        candidate.AbortHotkey = abortSpec.CanonicalText;

        if (int.TryParse(NewlineDelayBox.Text, out var nlDelay)) candidate.NewlineDelayMs = nlDelay;
        if (int.TryParse(MaxCharsBox.Text, out var maxChars)) candidate.MaxAutoTypeLength = maxChars;
        candidate.MinimizeToTrayOnClose = MinimizeToTrayCheck.IsChecked == true;

        if (OcrLanguageCombo.SelectedValue is string langTag)
        {
            candidate.OcrLanguageTag = langTag;
        }

        _settings = SettingsService.Normalize(candidate);
        _settingsService.Save(_settings);

        _suppressOptionEvents = true;
        ApplySettingsToUi();
        _suppressOptionEvents = false;

        RegisterHotkeys();
    }

    private void SetTypingUiState(bool isTyping)
    {
        StopTypingButton.IsEnabled = isTyping;
        PasteToRemoteButton.IsEnabled = !isTyping;
        StatusBadgeText.Text = isTyping ? "Typing..." : "Ready";
    }

    private void SetStatus(string message, bool isWarning = false)
    {
        StatusFooterText.Text = message;
        StatusFooterText.Foreground = isWarning
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(251, 191, 36))
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(203, 213, 225));
    }

    private void ShowTrayNotification(string title, string text)
    {
        _trayIcon?.ShowBalloonTip(2000, title, text, Forms.ToolTipIcon.Info);
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void ExitApplication()
    {
        _isExiting = true;
        Close();
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_isExiting && _settings.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
            ShowTrayNotification("ClipBridge", "Still running in the system tray. Hotkeys remain active.");
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _typerService.CancelCurrent();
        _hotkeyManager.Dispose();
        _clipboardMonitor.Dispose();
        _dropzoneServer.Dispose();

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
    }

    private string GetClipboardTextSafe()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                return System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : string.Empty;
            }
            catch (COMException)
            {
                Thread.Sleep(25);
            }
        }
        return string.Empty;
    }

    private IReadOnlyList<string> GetClipboardFilesSafe()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (!System.Windows.Clipboard.ContainsFileDropList()) return Array.Empty<string>();
                var list = System.Windows.Clipboard.GetFileDropList();
                return list.Cast<string>().Where(File.Exists).ToList();
            }
            catch (COMException)
            {
                Thread.Sleep(25);
            }
        }
        return Array.Empty<string>();
    }

    private void SetClipboardTextSafe(string text)
    {
        _suppressClipboardRefresh = true;
        try
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    System.Windows.Clipboard.SetText(text);
                    return;
                }
                catch (COMException)
                {
                    Thread.Sleep(25);
                }
            }
        }
        finally
        {
            _suppressClipboardRefresh = false;
        }
    }

    private sealed record OcrLanguageItem(string Tag, string Label);
}
