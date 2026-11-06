using System.Text;

namespace BMTB.FiveMDLSSInstaller.Services;

/// Local-only log. No telemetry, no network, no personal data beyond the FiveM
/// path the user picked themselves.
public sealed class LoggingService
{
    private const long MaxLogBytes = 1024 * 1024;

    private readonly object _sync = new();
    private readonly List<string> _session = new();

    public string LogFilePath { get; }

    public LoggingService(string? logFilePath = null)
    {
        LogFilePath = logFilePath ?? AppPaths.LogFile;

        try
        {
            if (logFilePath is null)
            {
                AppPaths.EnsureDataRoot();
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(logFilePath))!);
            }

            TrimIfTooLarge();
        }
        catch
        {
            // Logging must never take the application down.
        }
    }

    public IReadOnlyList<string> SessionLines
    {
        get
        {
            lock (_sync)
            {
                return _session.ToArray();
            }
        }
    }

    public void Info(string message) => Write("INFO", message);

    public void Warn(string message) => Write("WARN", message);

    public void Error(string message, Exception? exception = null)
    {
        Write("ERROR", exception is null ? message : $"{message} :: {exception.GetType().Name}: {exception.Message}");

        if (exception is not null)
        {
            Write("TRACE", exception.ToString());
        }
    }

    private void Write(string level, string message)
    {
        var now = DateTimeOffset.Now;
        var line = $"[{now:yyyy-MM-dd HH:mm:ss}] {level,-5} {message}";
        var display = $"[{now:HH:mm:ss}] {message}";

        lock (_sync)
        {
            if (level != "TRACE")
            {
                _session.Add(display);
                if (_session.Count > 500)
                {
                    _session.RemoveAt(0);
                }
            }

            try
            {
                File.AppendAllText(LogFilePath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // A locked or unavailable log file is not worth an error dialog.
            }
        }
    }

    private void TrimIfTooLarge()
    {
        var info = new FileInfo(LogFilePath);
        if (info.Exists && info.Length > MaxLogBytes)
        {
            var keep = File.ReadLines(LogFilePath).Reverse().Take(2000).Reverse().ToArray();
            File.WriteAllLines(LogFilePath, keep, Encoding.UTF8);
        }
    }
}
