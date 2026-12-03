// Atalhos globais (funcionam com qualquer janela em foco) pelo RegisterHotKey do Windows, numa
// janela só de mensagens. Formato: "Ctrl+Alt+Shift+Win+Tecla", com a tecla do enum Key do WPF.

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

    readonly HwndSource _janela;
    readonly Dictionary<int, Atalho> _ativos = [];
    int _proximo = 1;

    public event Action<Atalho>? Pressionado;

    public HotKeys()
    {
        // HWND_MESSAGE (-3): uma janela invisível só para receber o WM_HOTKEY.
        _janela = new HwndSource(new HwndSourceParameters("LgAcTrayHotKeys") { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
        _janela.AddHook(Hook);
    }

    IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && _ativos.TryGetValue(wParam.ToInt32(), out var a))
        {
            handled = true;
            Pressionado?.Invoke(a);
        }
        return IntPtr.Zero;
    }

    /// <summary>Troca todos os atalhos. Devolve as frases dos que não puderam ser registrados.</summary>
    public List<string> Registrar(IEnumerable<Atalho> atalhos)
    {
        Limpar();
        var falhas = new List<string>();
        foreach (var a in atalhos)
        {
            if (!TryParse(a.Teclas, out var mods, out var key))
            {
                falhas.Add($"\"{a.Teclas}\" não é um atalho válido.");
                continue;
            }
            var id = _proximo++;
            if (RegisterHotKey(_janela.Handle, id, mods | ModNoRepeat, (uint)KeyInterop.VirtualKeyFromKey(key)))
                _ativos[id] = a;
            else
                falhas.Add($"{Exibir(a.Teclas)} já é usado por outro programa.");
        }
        return falhas;
    }

    void Limpar()
    {
        foreach (var id in _ativos.Keys) UnregisterHotKey(_janela.Handle, id);
        _ativos.Clear();
    }

    /// <summary>"Ctrl+Alt+A" → modificadores e tecla. Precisa de ao menos um modificador.</summary>
    public static bool TryParse(string? texto, out uint mods, out Key key)
    {
        mods = 0;
        key = Key.None;
        if (string.IsNullOrWhiteSpace(texto)) return false;
        foreach (var parte in texto.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (parte.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= ModControl; break;
                case "alt": mods |= ModAlt; break;
                case "shift": mods |= ModShift; break;
                case "win" or "windows": mods |= ModWin; break;
                default:
                    if (key != Key.None) return false;
                    var nome = parte.Length == 1 && char.IsDigit(parte[0]) ? "D" + parte : parte;
                    if (!Enum.TryParse(nome, ignoreCase: true, out key) || key == Key.None) return false;
                    break;
            }
        }
        return mods != 0 && key != Key.None;
    }

    /// <summary>A tecla de um KeyDown como texto de atalho ("Ctrl+Alt+A"), ou nulo se só há modificadores.</summary>
    public static string? DeTeclas(ModifierKeys mods, Key key)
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
    public static string Exibir(string teclas) => string.Join(" + ", teclas.Split('+', StringSplitOptions.TrimEntries));

    public void Dispose()
    {
        Limpar();
        _janela.Dispose();
    }
}
