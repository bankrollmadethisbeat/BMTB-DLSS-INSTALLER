using System.Text;
using System.Text.Json;
using BMTB.FiveMDLSSInstaller.Models;

namespace BMTB.FiveMDLSSInstaller.Services;

/// Game folders the user added by hand, kept in settings.json under %LOCALAPPDATA%.
/// Every entry is validated again on load, so a stale or edited file cannot point
/// the installer at a folder that no longer passes the game checks.
public sealed class ManualGameStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly LoggingService _log;
    private readonly string _filePath;
    private readonly object _sync = new();

    public ManualGameStore(LoggingService log, string? filePath = null)
    {
        _log = log;
        _filePath = filePath ?? AppPaths.SettingsFile;
    }

    public IReadOnlyList<DiscoveredGame> LoadValidGames(FiveMDetectionService detection)
    {
        var games = new List<DiscoveredGame>();

        foreach (var entry in LoadEntries())
        {
            if (string.IsNullOrWhiteSpace(entry.Folder) || !Directory.Exists(entry.Folder))
            {
                continue;
            }

            var location = detection.Validate(
                entry.Folder, FiveMLocationSource.UserSelected, entry.DisplayName, DiscoveredGame.ManualLauncher);

            if (location.IsValid
                && !games.Any(existing => PathSafety.SamePath(existing.Location.AppPath, location.AppPath)))
            {
                games.Add(FromLocation(location, entry.Folder));
            }
        }

        return games;
    }

    public static DiscoveredGame FromLocation(FiveMLocation location, string selectedFolder) =>
        new(location.DisplayName,
            DiscoveredGame.ManualLauncher,
            PathSafety.Normalize(selectedFolder),
            location with { LauncherName = DiscoveredGame.ManualLauncher });

    public bool Add(string folder, string? displayName)
    {
        var normalized = PathSafety.Normalize(folder);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return false;
        }

        lock (_sync)
        {
            var settings = LoadSettingsUnlocked();
            if (settings.ManualGames.Any(entry => PathSafety.SamePath(entry.Folder, normalized)))
            {
                return false;
            }

            settings.ManualGames.Add(new ManualGameEntry { Folder = normalized, DisplayName = displayName });
            SaveSettingsUnlocked(settings);
        }

        _log.Info($"Manual game folder saved: {normalized}");
        return true;
    }

    public bool Remove(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return false;
        }

        lock (_sync)
        {
            var settings = LoadSettingsUnlocked();
            var kept = settings.ManualGames.Where(entry => !PathSafety.SamePath(entry.Folder, folder)).ToList();
            if (kept.Count == settings.ManualGames.Count)
            {
                return false;
            }

            settings.ManualGames = kept;
            SaveSettingsUnlocked(settings);
        }

        _log.Info($"Manual game folder removed: {folder}");
        return true;
    }

    private IReadOnlyList<ManualGameEntry> LoadEntries()
    {
        lock (_sync)
        {
            return LoadSettingsUnlocked().ManualGames.ToArray();
        }
    }

    private AppSettings LoadSettingsUnlocked()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return new AppSettings();
            }

            using var stream = File.OpenRead(_filePath);
            return JsonSerializer.Deserialize<AppSettings>(stream, JsonOptions) ?? new AppSettings();
        }
        catch (Exception ex)
        {
            _log.Warn($"Saved game folders could not be read: {ex.Message}");
            return new AppSettings();
        }
    }

    private void SaveSettingsUnlocked(AppSettings settings)
    {
        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(_filePath, JsonSerializer.Serialize(settings, JsonOptions), Encoding.UTF8);
        }
        catch (Exception ex)
        {
            _log.Warn($"Saved game folders could not be written: {ex.Message}");
        }
    }
}
