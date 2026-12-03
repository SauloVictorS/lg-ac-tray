// Um log local pequeno (%APPDATA%\LgAcTray\log.txt) para entender falhas. Nunca recebe o token.

using System.IO;

namespace LgAcTray.Services;

public static class Log
{
    static readonly object Trava = new();
    const long MaxBytes = 256 * 1024;

    public static void Info(string msg) => Escrever("INFO", msg);

    public static void Erro(string msg, Exception? e = null) =>
        Escrever("ERRO", e is null ? msg : $"{msg}: {e.GetType().Name}: {e.Message}");

    static void Escrever(string nivel, string msg)
    {
        try
        {
            lock (Trava)
            {
                Directory.CreateDirectory(AppConfig.Pasta);
                var arq = Path.Combine(AppConfig.Pasta, "log.txt");
                if (File.Exists(arq) && new FileInfo(arq).Length > MaxBytes)
                    File.Move(arq, arq + ".old", overwrite: true);
                File.AppendAllText(arq, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {nivel} {msg}{Environment.NewLine}");
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
