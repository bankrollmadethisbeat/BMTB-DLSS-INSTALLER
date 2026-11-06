using System.Text;
using System.Text.Json;
using BMTB.FiveMDLSSInstaller.Models;

namespace BMTB.FiveMDLSSInstaller.Services;

/// Remembers the last update check so GitHub is not contacted on every launch.
public sealed class UpdateStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly LoggingService _log;
    private readonly string _filePath;
    private readonly object _sync = new();

    public UpdateStateStore(LoggingService log, string? filePath = null)
    {
        _log = log;
        _filePath = filePath ?? AppPaths.UpdateStateFile;
    }

    public UpdateState Load()
    {
        lock (_sync)
        {
            try
            {
                if (!File.Exists(_filePath))
                {
                    return new UpdateState();
                }

                using var stream = File.OpenRead(_filePath);
                return JsonSerializer.Deserialize<UpdateState>(stream) ?? new UpdateState();
            }
            catch (Exception ex)
            {
                _log.Warn($"Update state could not be read: {ex.Message}");
                return new UpdateState();
            }
        }
    }

    public void Save(UpdateState state)
    {
        lock (_sync)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
                var json = JsonSerializer.Serialize(state, JsonOptions);
                File.WriteAllText(_filePath, json, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                _log.Warn($"Update state could not be saved: {ex.Message}");
            }
        }
    }

    public bool IsAutoCheckDue(UpdateState state)
    {
        if (state.RateLimitResetUtc is { } reset && reset > DateTimeOffset.UtcNow)
        {
            return false;
        }

        return state.LastCheckedUtc is not { } last
               || DateTimeOffset.UtcNow - last >= UpdateConfig.AutoCheckInterval;
    }

    public void MarkChecked(string? latestVersion, GitHubReleaseInfo? release = null)
    {
        var state = Load();
        state.LastCheckedUtc = DateTimeOffset.UtcNow;

        if (!string.IsNullOrWhiteSpace(latestVersion))
        {
            state.LastKnownVersion = latestVersion;
        }

        if (release is not null)
        {
            state.LastKnownRelease = release;
            state.LastKnownVersion = release.Version;
        }

        Save(state);
    }

    public void MarkRateLimited(DateTimeOffset resetUtc)
    {
        var state = Load();
        state.LastCheckedUtc = DateTimeOffset.UtcNow;
        state.RateLimitResetUtc = resetUtc;
        Save(state);
    }

    public void SkipVersion(string version)
    {
        var state = Load();
        state.IgnoredVersion = VersionUtil.Normalize(version);
        Save(state);
        _log.Info($"Update {version} was skipped by the user.");
    }
}
