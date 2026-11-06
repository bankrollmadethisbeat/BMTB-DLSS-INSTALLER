namespace BMTB.FiveMDLSSInstaller.Services;

/// All persistent user data lives under %LOCALAPPDATA% so an application update
/// never wipes settings, logs, or update preferences stored next to the EXE.
public static class AppPaths
{
    public static string DataRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BMTB",
        "FiveMDLSS5");

    public static string LogFile => Path.Combine(DataRoot, "BMTB_DLSS5_Installer.log");

    public static string UpdateStateFile => Path.Combine(DataRoot, "update-state.json");

    public static string UpdatesRoot => Path.Combine(DataRoot, "Updates");

    public static string SettingsFile => Path.Combine(DataRoot, "settings.json");

    /// Restore points live here rather than in the game folder, so reinstalling or
    /// cleaning FiveM can never delete the user's only copy of their original files.
    public static string BackupsRoot => Path.Combine(DataRoot, "Backups");

    public static string DefaultFiveMAppPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FiveM",
        "FiveM.app");

    public static void EnsureDataRoot()
    {
        Directory.CreateDirectory(DataRoot);
    }

    /// Full path of the running executable. Works for single-file publishes.
    public static string CurrentExecutablePath =>
        Environment.ProcessPath ?? AppContext.BaseDirectory;
}
