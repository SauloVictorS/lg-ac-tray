// "Start with Windows": an entry in HKCU\...\Run, for the current user only.

using Microsoft.Win32;

namespace LgAcTray.Services;

public static class AutoStart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "LgAcTray";

    static string Command => $"\"{Environment.ProcessPath}\" --tray";

    public static bool Enabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(ValueName) is string s && s.Length > 0;
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue(ValueName, Command);
            else k.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }

    /// <summary>If the exe moved (or the command changed), the entry is pointed at the new one.</summary>
    public static void Fix()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (k?.GetValue(ValueName) is string s && s != Command) k.SetValue(ValueName, Command);
    }
}
