// The panel: opens near the tray icon (or in the screen corner, from a shortcut), shows one card per
// unit and the settings, and goes away when it loses focus or with Esc.

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using LgAcTray.Services;

namespace LgAcTray.UI;

public partial class PanelWindow : Window
{
    readonly AcService _svc;
    readonly AppConfig _config;
    readonly SettingsView _settings;
    readonly Dictionary<string, UnitCard> _cards = [];
    POINT? _anchor;
    DateTime _hiddenAt = DateTime.MinValue;
    bool _inSettings;

    static readonly TimeSpan StaleRead = TimeSpan.FromSeconds(30);

    public PanelWindow(AcService svc, AppConfig config, SettingsView settings)
    {
        InitializeComponent();
        _svc = svc;
        _config = config;
        _settings = settings;
        SettingsHost.Content = settings;

        BtnBack.Content = Ui.Icon(Icons.Back, 16);
        BtnRefresh.Content = Ui.Icon(Icons.Refresh, 16);
        BtnSettings.Content = Ui.Icon(Icons.Gear, 16);
        BtnClose.Content = Ui.Icon(Icons.Close, 15);
        Title = L.App;
        BtnBack.ToolTip = L.T("Voltar", "Back");
        BtnRefresh.ToolTip = L.T("Atualizar", "Refresh");
        BtnSettings.ToolTip = L.T("Configurações", "Settings");
        BtnClose.ToolTip = L.T("Fechar (Esc)", "Close (Esc)");
        BtnRetry.Content = L.T("Tentar de novo", "Try again");
        BtnOpenSettings.Content = L.T("Abrir configurações", "Open settings");
        BtnRefresh.Click += async (_, _) => await _svc.RefreshAsync(reloadList: true);
        BtnSettings.Click += (_, _) => ShowSettings(!_inSettings);
        BtnBack.Click += (_, _) => ShowSettings(false);
        BtnClose.Click += (_, _) => HidePanel();
        BtnRetry.Click += async (_, _) => await _svc.RefreshAsync(reloadList: true);
        BtnOpenSettings.Click += (_, _) => ShowSettings(true);

        _svc.Changed += Redraw;
        // Closed only on a language change (a new panel takes its place) and on exit.
        Closed += (_, _) => _svc.Changed -= Redraw;
        Deactivated += (_, _) => HidePanel();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !_settings.CapturingKeys)
            {
                if (_inSettings) ShowSettings(false);
                else HidePanel();
                e.Handled = true;
            }
        };
        SizeChanged += (_, _) => { if (IsVisible) Place(); };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place);
        SourceInitialized += (_, _) => RoundCorners();
        Redraw();
    }

    // ── Showing and hiding ──────────────────────────────────────────────────

    /// <summary>The click on the icon: opens near the cursor, or closes if it is already open.</summary>
    public void Toggle(bool nearCursor)
    {
        // The click on the icon takes the focus away from the panel before getting here: don't reopen right away.
        if (IsVisible || DateTime.Now - _hiddenAt < TimeSpan.FromMilliseconds(350))
        {
            HidePanel();
            return;
        }
        Open(nearCursor);
    }

    /// <param name="settings">Opens on the settings (always, while there is no token).</param>
    public void Open(bool nearCursor, bool settings = false)
    {
        _anchor = nearCursor && GetCursorPos(out var p) ? p : null;
        ShowSettings(settings || !_svc.HasToken);
        if (!IsVisible)
        {
            Left = -32000;
            Top = -32000;
            Show();
            UpdateLayout();
        }
        Place();
        Activate();
        Focus();
        if (!_inSettings && (DateTime.Now - _svc.ReadAt > StaleRead || _svc.Units.Count == 0)) _ = _svc.RefreshAsync();
    }

    public void HidePanel()
    {
        if (!IsVisible) return;
        Hide();
        _hiddenAt = DateTime.Now;
        // Hidden, the app sits in the tray all day: give back to Windows the memory the UI used.
        Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(1500);
            if (IsVisible) return;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, -1, -1);
        });
    }

    [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr proc, nint min, nint max);

    void ShowSettings(bool show)
    {
        _inSettings = show;
        if (show) _settings.Load();
        Redraw();
    }

    // ── Drawing ───────────────────────────────────────────────────────────

    void Redraw()
    {
        TitleText.Text = _inSettings ? L.T("Configurações", "Settings") : _svc.IsDemo ? $"{L.App} ({L.T("demonstração", "demo")})" : L.App;
        BtnBack.Visibility = _inSettings ? Visibility.Visible : Visibility.Collapsed;
        BtnRefresh.Visibility = _inSettings ? Visibility.Collapsed : Visibility.Visible;
        BtnRefresh.IsEnabled = !_svc.IsReading;
        BtnSettings.Visibility = _inSettings ? Visibility.Collapsed : Visibility.Visible;
        SettingsHost.Visibility = _inSettings ? Visibility.Visible : Visibility.Collapsed;
        Cards.Visibility = _inSettings ? Visibility.Collapsed : Visibility.Visible;

        var units = _svc.Units;

        // The cards: one per unit, reused between reads (they keep what is on its way).
        foreach (var id in _cards.Keys.Except(units.Select(u => u.Device.Id)).ToList()) _cards.Remove(id);
        foreach (var u in units)
        {
            if (_cards.TryGetValue(u.Device.Id, out var c)) c.Update(u);
            else _cards[u.Device.Id] = new UnitCard(u, _svc);
        }
        if (_config.Focus != AppConfig.AllDevices && !_cards.ContainsKey(_config.Focus)) _config.Focus = AppConfig.AllDevices;
        Cards.Children.Clear();
        var first = true;
        foreach (var u in units)
        {
            if (_config.Focus != AppConfig.AllDevices && u.Device.Id != _config.Focus) continue;
            var c = _cards[u.Device.Id];
            c.Margin = new Thickness(first ? 0 : 10, 0, 0, 0);
            first = false;
            Cards.Children.Add(c);
        }

        // The device switcher: only with more than one.
        Switcher.Children.Clear();
        if (!_inSettings && units.Count > 1)
        {
            void Option(string id, string label, bool? on)
            {
                var b = new ToggleButton { Style = Ui.Style("Seg"), Height = 30, Margin = new Thickness(0, 0, 4, 0), IsChecked = _config.Focus == id, Tag = Ui.Brush("Accent") };
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                if (on is { } isOn)
                {
                    content.Children.Add(new System.Windows.Shapes.Ellipse
                    {
                        Width = 7,
                        Height = 7,
                        Margin = new Thickness(0, 0, 6, 0),
                        Fill = isOn ? AcColors.Power : Ui.Brush("Dim4"),
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                }
                content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
                b.Content = content;
                System.Windows.Automation.AutomationProperties.SetName(b, on is null ? label : $"{label} ({(on == true ? L.T("ligado", "on") : L.T("desligado", "off"))})");
                b.Click += (_, _) =>
                {
                    _config.Focus = id;
                    TrySave();
                    Redraw();
                };
                Switcher.Children.Add(b);
            }
            foreach (var u in units) Option(u.Device.Id, ShortName(u.Device.Name), u.State?.On ?? false);
            Option(AppConfig.AllDevices, units.Count > 2 ? L.T("Todos", "All") : L.T("Os dois", "Both"), null);
        }

        // The message: connecting, general failure or no devices.
        string? title = null, text = null;
        var canRetry = true;
        if (!_inSettings && units.Count == 0)
        {
            if (_svc.IsReading) (title, text, canRetry) = (L.T("Conectando aos ares-condicionados…", "Connecting to the air conditioners…"), "", false);
            else if (!_svc.HasToken) (title, text, canRetry) = (L.T("Falta o token da LG ThinQ", "LG ThinQ token missing"), L.T("Crie um token pessoal em connect-pat.lgthinq.com e salve nas configurações.", "Create a personal access token at connect-pat.lgthinq.com and save it in Settings."), false);
            else if (_svc.GeneralError is { } e) (title, text) = (L.T("Não consegui ler os ares-condicionados", "Couldn't read the air conditioners"), e);
            else (title, text) = (L.T("Nenhum ar-condicionado na conta", "No air conditioners on the account"), L.T("A conta ThinQ deste token não tem ar-condicionado.", "The ThinQ account of this token has no air conditioners."));
        }
        else if (!_inSettings && _svc.GeneralError is { } e2)
        {
            (title, text) = (L.T("Não consegui atualizar", "Couldn't refresh"), e2);
        }
        Message.Visibility = title is null ? Visibility.Collapsed : Visibility.Visible;
        MessageTitle.Text = title ?? "";
        MessageText.Text = text ?? "";
        MessageText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        BtnRetry.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
        BtnOpenSettings.Visibility = !_svc.HasToken || (_svc.GeneralError?.Contains("token", StringComparison.OrdinalIgnoreCase) ?? false) ? Visibility.Visible : Visibility.Collapsed;
    }

    static string ShortName(string name)
    {
        // "Ar do Quarto" → "Quarto", "Bedroom AC" → "Bedroom"; the full name stays in the tooltip and on the card.
        foreach (var prefix in new[] { "Ar-condicionado ", "Ar condicionado ", "Ar do ", "Ar da ", "Ar de ", "Ar ", "Air conditioner ", "AC " })
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && name.Length > prefix.Length) return name[prefix.Length..];
        foreach (var suffix in new[] { " air conditioner", " AC" })
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && name.Length > suffix.Length) return name[..^suffix.Length];
        return name;
    }

    void TrySave()
    {
        try { _config.Save(); }
        catch (Exception e) { Log.Error("save config", e); }
    }

    // ── Position (in physical pixels, on the cursor's monitor) ──────────────────

    void Place()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var point = _anchor ?? (GetCursorPos(out var c) ? c : new POINT());
        var mon = MonitorFromPoint(point, MonitorDefaultToNearest);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref info)) return;
        var scale = GetDpiForMonitor(mon, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1.0;
        var work = info.rcWork;
        var screen = info.rcMonitor;

        // Don't go past the height of the work area: the content scrolls.
        var maxHeight = (work.Bottom - work.Top) / scale - 24;
        Scroller.MaxHeight = Math.Max(200, maxHeight - 80);

        var w = (int)Math.Ceiling(ActualWidth * scale);
        var h = (int)Math.Ceiling(ActualHeight * scale);
        var m = (int)(12 * scale);
        int x, y;
        if (_anchor is null)
        {
            // From a shortcut: the corner near the clock.
            x = work.Right - w - m;
            y = work.Bottom - h - m;
        }
        else if (work.Top > screen.Top)
        {
            x = Clamp(point.X - w / 2, work.Left + m, work.Right - w - m);
            y = work.Top + m;
        }
        else if (work.Left > screen.Left)
        {
            x = work.Left + m;
            y = Clamp(point.Y - h / 2, work.Top + m, work.Bottom - h - m);
        }
        else if (work.Right < screen.Right)
        {
            x = work.Right - w - m;
            y = Clamp(point.Y - h / 2, work.Top + m, work.Bottom - h - m);
        }
        else
        {
            x = Clamp(point.X - w / 2, work.Left + m, work.Right - w - m);
            y = work.Bottom - h - m;
        }
        SetWindowPos(hwnd, HwndTopmost, x, y, 0, 0, SwpNoSize | SwpNoActivate);
    }

    static int Clamp(int v, int min, int max) => max < min ? min : Math.Clamp(v, min, max);

    /// <summary>Rounded corners and the subtle Windows 11 border (on 10, nothing changes).</summary>
    void RoundCorners()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int round = 2;
        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
        int border = 0x00332D2A; // COLORREF (BGR) of #2A2D33
        DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int));
        int dark = 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
    }

    // ── Win32 ─────────────────────────────────────────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public int dwFlags; }

    const int MonitorDefaultToNearest = 2;
    static readonly IntPtr HwndTopmost = new(-1);
    const uint SwpNoSize = 0x1, SwpNoActivate = 0x10;

    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, int flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO info);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr mon, int type, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}
