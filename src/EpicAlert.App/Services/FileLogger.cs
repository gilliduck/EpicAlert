namespace EpicAlert.App.Services;

public sealed class FileLogger
{
    private const long MaxLogBytes = 2 * 1024 * 1024;
    private readonly object _sync = new();

    public string LogDirectory { get; }
    public string LogFilePath { get; }

    public FileLogger(string dataDirectory)
    {
        LogDirectory = Path.Combine(dataDirectory, "logs");
        LogFilePath = Path.Combine(LogDirectory, "epicalert.log");
    }

    public void Info(string message) => Write("INFO", message);
    public void Warn(string message) => Write("WARN", message);

    public void Error(string message, Exception? ex = null)
    {
        var full = ex is null ? message : $"{message} | {ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex.StackTrace}";
        Write("ERROR", full);
    }

    private void Write(string level, string message)
    {
        try
        {
            lock (_sync)
            {
                Directory.CreateDirectory(LogDirectory);

                var info = new FileInfo(LogFilePath);
                if (info.Exists && info.Length > MaxLogBytes)
                {
                    var backupPath = LogFilePath + ".old";
                    File.Move(LogFilePath, backupPath, overwrite: true);
                }

                var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(LogFilePath, line);
            }
        }
        catch
        {
            // Never crash the background tray app because logging failed.
        }
    }
}
