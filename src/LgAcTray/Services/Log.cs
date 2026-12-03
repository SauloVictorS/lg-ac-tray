// A small local log (%APPDATA%\LgAcTray\log.txt) to understand failures. It never gets the token.

using System.IO;

namespace LgAcTray.Services;

public static class Log
{
    static readonly object Sync = new();
    const long MaxBytes = 256 * 1024;

    public static void Info(string msg) => Write("INFO", msg);

    public static void Error(string msg, Exception? e = null) =>
        Write("ERROR", e is null ? msg : $"{msg}: {e.GetType().Name}: {e.Message}");

    static void Write(string level, string msg)
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(AppConfig.Folder);
                var file = Path.Combine(AppConfig.Folder, "log.txt");
                if (File.Exists(file) && new FileInfo(file).Length > MaxBytes)
                    File.Move(file, file + ".old", overwrite: true);
                File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {msg}{Environment.NewLine}");
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
