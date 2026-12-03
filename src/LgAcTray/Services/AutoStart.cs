// "Iniciar com o Windows": uma entrada em HKCU\...\Run, só do usuário atual.

using Microsoft.Win32;

namespace LgAcTray.Services;

public static class AutoStart
{
    const string Chave = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Nome = "LgAcTray";

    static string Comando => $"\"{Environment.ProcessPath}\" --bandeja";

    public static bool Ligado
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(Chave);
            return k?.GetValue(Nome) is string s && s.Length > 0;
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(Chave);
            if (value) k.SetValue(Nome, Comando);
            else k.DeleteValue(Nome, throwOnMissingValue: false);
        }
    }

    /// <summary>Se o exe mudou de lugar, a entrada passa a apontar para o novo.</summary>
    public static void Corrigir()
    {
        using var k = Registry.CurrentUser.OpenSubKey(Chave, writable: true);
        if (k?.GetValue(Nome) is string s && s != Comando) k.SetValue(Nome, Comando);
    }
}
