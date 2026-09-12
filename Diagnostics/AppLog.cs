using System.IO;

namespace YeneSound.Diagnostics;

public static class AppLog
{
    private static readonly object Gate = new();

    public static string LogDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "YeneSound", "logs");

    public static void Info(string area, string message) => Write("INFO", area, message, null);
    public static void Warn(string area, string message) => Write("WARN", area, message, null);
    public static void Error(string area, string message, Exception? ex = null) => Write("ERROR", area, message, ex);

    private static void Write(string level, string area, string message, Exception? ex)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(LogDirectory);
                var path = Path.Combine(LogDirectory, $"{DateTime.Now:yyyy-MM-dd}.log");
                var line = $"{DateTime.Now:O} [{level}] [{area}] {message}";
                if (ex is not null)
                    line += Environment.NewLine + ex;
                File.AppendAllText(path, line + Environment.NewLine);
            }
        }
        catch
        {
            // Logging must never take down the tray utility.
        }
    }
}
