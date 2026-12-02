using System.IO;
using System.Text.Json;
using ClipBridge.Models;

namespace ClipBridge.Services;

/// <summary>
/// Loads and persists ClipBridge user settings to JSON.
/// </summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _settingsFilePath;

    public SettingsService(string? settingsFilePath = null)
    {
        if (!string.IsNullOrWhiteSpace(settingsFilePath))
        {
            _settingsFilePath = settingsFilePath;
            return;
        }

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var folder = Path.Combine(appData, "ClipBridge");
        _settingsFilePath = Path.Combine(folder, "settings.json");
    }

    public string SettingsFilePath => _settingsFilePath;

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_settingsFilePath))
            {
                return new AppSettings();
            }

            var json = File.ReadAllText(_settingsFilePath);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            return Normalize(loaded ?? new AppSettings());
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var normalized = Normalize(settings.Clone());
        var dir = Path.GetDirectoryName(_settingsFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(normalized, JsonOptions);
        File.WriteAllText(_settingsFilePath, json);
    }

    public static AppSettings Normalize(AppSettings settings)
    {
        settings.KeystrokeDelayMs = Math.Clamp(settings.KeystrokeDelayMs, 0, 250);
        settings.NewlineDelayMs = Math.Clamp(settings.NewlineDelayMs, 0, 1000);
        settings.MaxAutoTypeLength = Math.Clamp(settings.MaxAutoTypeLength, 100, 500_000);
        settings.DropzonePort = settings.DropzonePort is >= 1024 and <= 65535 ? settings.DropzonePort : 47890;

        if (string.IsNullOrWhiteSpace(settings.PasteHotkey)) settings.PasteHotkey = "Ctrl+Alt+V";
        if (string.IsNullOrWhiteSpace(settings.OcrSnipHotkey)) settings.OcrSnipHotkey = "Ctrl+Alt+C";
        if (string.IsNullOrWhiteSpace(settings.AbortHotkey)) settings.AbortHotkey = "Ctrl+Alt+X";

        return settings;
    }
}
