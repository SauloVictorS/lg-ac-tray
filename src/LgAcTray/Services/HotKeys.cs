// Global shortcuts (they work whichever window is in focus) through Windows' RegisterHotKey, on a
// message-only window. Format: "Ctrl+Alt+Shift+Win+Key", with the key from WPF's Key enum.

using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace LgAcTray.Services;

public sealed class HotKeys : IDisposable
{
    const int WmHotkey = 0x0312;
    const uint ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModWin = 0x8, ModNoRepeat = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    readonly HwndSource _window;
    readonly Dictionary<int, Shortcut> _active = [];
    int _nextId = 1;

    public event Action<Shortcut>? Pressed;

    public HotKeys()
    {
        // HWND_MESSAGE (-3): an invisible window only to receive WM_HOTKEY.
        _window = new HwndSource(new HwndSourceParameters("LgAcTrayHotKeys") { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
        _window.AddHook(Hook);
    }

    IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && _active.TryGetValue(wParam.ToInt32(), out var s))
        {
            handled = true;
            Pressed?.Invoke(s);
        }
        return IntPtr.Zero;
    }

    /// <summary>Replaces all shortcuts. Returns the phrases for those that couldn't be registered.</summary>
    public List<string> Register(IEnumerable<Shortcut> shortcuts)
    {
        Clear();
        var failures = new List<string>();
        foreach (var s in shortcuts)
        {
            if (!TryParse(s.Keys, out var mods, out var key))
            {
                failures.Add(L.T($"\"{s.Keys}\" não é um atalho válido.", $"\"{s.Keys}\" isn't a valid shortcut."));
                continue;
            }
            var id = _nextId++;
            if (RegisterHotKey(_window.Handle, id, mods | ModNoRepeat, (uint)KeyInterop.VirtualKeyFromKey(key)))
                _active[id] = s;
            else
                failures.Add(L.T($"{Display(s.Keys)} já é usado por outro programa.", $"{Display(s.Keys)} is already used by another program."));
        }
        return failures;
    }

    void Clear()
    {
        foreach (var id in _active.Keys) UnregisterHotKey(_window.Handle, id);
        _active.Clear();
    }

    /// <summary>"Ctrl+Alt+A" → modifiers and key. Needs at least one modifier.</summary>
    public static bool TryParse(string? text, out uint mods, out Key key)
    {
        mods = 0;
        key = Key.None;
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var part in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= ModControl; break;
                case "alt": mods |= ModAlt; break;
                case "shift": mods |= ModShift; break;
                case "win" or "windows": mods |= ModWin; break;
                default:
                    if (key != Key.None) return false;
                    var name = part.Length == 1 && char.IsDigit(part[0]) ? "D" + part : part;
                    if (!Enum.TryParse(name, ignoreCase: true, out key) || key == Key.None) return false;
                    break;
            }
        }
        return mods != 0 && key != Key.None;
    }

    /// <summary>The key of a KeyDown as shortcut text ("Ctrl+Alt+A"), or null if there are only modifiers.</summary>
    public static string? FromKeys(ModifierKeys mods, Key key)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.System or Key.None) return null;
        var p = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) p.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) p.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) p.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) p.Add("Win");
        if (p.Count == 0) return null;
        p.Add(key is >= Key.D0 and <= Key.D9 ? ((int)(key - Key.D0)).ToString() : key.ToString());
        return string.Join("+", p);
    }

    /// <summary>"Ctrl+Alt+A" → "Ctrl + Alt + A".</summary>
    public static string Display(string keys) => string.Join(" + ", keys.Split('+', StringSplitOptions.TrimEntries));

    public void Dispose()
    {
        Clear();
        _window.Dispose();
    }
}
