using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using PdfReader.App.Models;
using PdfReader.Core.Pdf;

namespace PdfReader.App.Services;

/// <summary>Loads and persists user preferences and the recent-files list under %LocalAppData%\Folio.</summary>
public sealed class AppState
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static AppState Current { get; } = new();

    public string DataDirectory { get; }
    public string StateFile => Path.Combine(DataDirectory, "state.json");
    public AppSettings Settings { get; private set; } = new();

    private AppState()
    {
        DataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Folio");
    }

    public void Load()
    {
        try
        {
            if (File.Exists(StateFile))
            {
                var json = File.ReadAllText(StateFile);
                Settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            }
        }
        catch
        {
            Settings = new AppSettings();
        }
        Settings.RecentFiles ??= new();
        Settings.SidebarWidth = Math.Clamp(Settings.SidebarWidth, 200, 440);
        Settings.WindowWidth = Math.Max(Settings.WindowWidth, 1050);
        Settings.WindowHeight = Math.Max(Settings.WindowHeight, 680);
        if (!Enum.TryParse<ThemePreference>(Settings.Theme, true, out _)) Settings.Theme = nameof(ThemePreference.System);
        if (!Enum.TryParse<ZoomMode>(Settings.DefaultZoomMode, true, out _)) Settings.DefaultZoomMode = nameof(ZoomMode.FitWidth);
        if (!Enum.TryParse<PageLayout>(Settings.DefaultPageLayout, true, out _)) Settings.DefaultPageLayout = nameof(PageLayout.Continuous);
        Settings.AutoScrollSpeed = Math.Clamp(Settings.AutoScrollSpeed <= 0 ? 42 : Settings.AutoScrollSpeed, 10, 200);
        Settings.SpeechRate = Math.Clamp(Settings.SpeechRate, -10, 10);
        Settings.SpeechVolume = Math.Clamp(Settings.SpeechVolume, 0, 100);
        Settings.SpeechVoice ??= "";
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            var json = JsonSerializer.Serialize(Settings, JsonOptions);
            var temp = StateFile + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, StateFile, overwrite: true);
        }
        catch
        {
            // Preferences are best-effort; a read-only profile must not break the reader.
        }
    }

    public void AddRecent(DocumentInfo info)
    {
        try
        {
            var full = Path.GetFullPath(info.FilePath);
            var list = Settings.RecentFiles;
            list.RemoveAll(r => string.Equals(r.Path, full, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, new RecentFile
            {
                Path = full,
                Title = string.IsNullOrWhiteSpace(info.Metadata.Title) ? info.FileName : info.Metadata.Title,
                PageCount = info.PageCount,
                LastOpenedUtc = DateTime.UtcNow,
            });
            while (list.Count > 8) list.RemoveAt(list.Count - 1);
            Save();
        }
        catch { }
    }

    public void RemoveRecent(string path)
    {
        Settings.RecentFiles.RemoveAll(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
        Save();
    }
}
