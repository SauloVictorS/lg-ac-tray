// The tray icon: left click opens the panel; right click opens the quick menu (turn each unit on
// and off, scenes, temperature). The tooltip shows the state of each one, and the icon changes:
// blue with some unit on, just the snowflake with all off, an amber dot when something needs attention.

using System.Drawing;
using System.Windows.Forms;
using LgAcTray.Services;
using LgAcTray.ThinQ;

namespace LgAcTray.UI;

public sealed class TrayIcon : IDisposable
{
    readonly NotifyIcon _notify;
    readonly AcService _svc;
    readonly Action<bool> _openPanel;
    readonly Action _exit;
    Icon? _current;
    (TrayState, bool, int)? _drawn;

    /// <param name="openPanel">Opens the panel; true opens it on the settings.</param>
    public TrayIcon(AcService svc, Action<bool> openPanel, Action togglePanel, Action exit)
    {
        _svc = svc;
        _openPanel = openPanel;
        _exit = exit;
        var menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true };
        menu.Opening += (_, e) =>
        {
            BuildMenu(menu);
            // An empty menu arrives here already canceled: built now, it opens.
            e.Cancel = false;
        };
        _notify = new NotifyIcon { ContextMenuStrip = menu, Text = L.App };
        _notify.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) togglePanel();
        };
        _notify.BalloonTipClicked += (_, _) => _openPanel(false);
        _svc.Changed += Refresh;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, _) => Refresh();
        Refresh();
        _notify.Visible = true;
    }

    /// <summary>The tooltip and the icon from the stored state.</summary>
    public void Refresh()
    {
        _notify.Text = _svc.Tooltip();
        var u = _svc.Units;
        var state =
            !_svc.HasToken || (_svc.GeneralError is not null && u.Count == 0) || u.Any(x => x.State?.Fault == true || (x.State is null && x.Error is not null)) ? TrayState.Attention
            : u.Any(x => x.State?.On == true) ? TrayState.On
            : TrayState.Off;
        var light = IconRenderer.LightTaskbar();
        var px = SystemInformation.SmallIconSize.Width;
        if (_drawn == (state, light, px)) return;
        _drawn = (state, light, px);
        var icon = IconRenderer.CreateIcon(px, state, light);
        _notify.Icon = icon;
        _current?.Dispose();
        _current = icon;
    }

    /// <summary>A Windows notification (the result of a shortcut, a failed menu command).</summary>
    public void ShowBalloon(string text, bool ok)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        _notify.ShowBalloonTip(4000, ok ? L.App : $"{L.App} — {L.T("não deu certo", "something went wrong")}", text, ok ? ToolTipIcon.None : ToolTipIcon.Warning);
    }

    // ── The menu ────────────────────────────────────────────────────────────

    void BuildMenu(ContextMenuStrip menu)
    {
        menu.Items.Clear();
        menu.Renderer = IconRenderer.LightTaskbar() ? new ToolStripProfessionalRenderer() : new DarkMenuRenderer();
        var units = _svc.Units;
        // Submenus open towards the inside of the screen: with Windows scaling, Forms miscalculates
        // the space left at the edge and, on its own, would open the submenu off screen.
        var screen = Screen.FromPoint(Control.MousePosition).Bounds;
        var side = Control.MousePosition.X > screen.Left + screen.Width / 2 ? ToolStripDropDownDirection.Left : ToolStripDropDownDirection.Right;

        if (!_svc.HasToken)
        {
            menu.Items.Add(Item(L.T("Configurar o token da LG…", "Set up the LG token…"), () => _openPanel(true), bold: true));
            menu.Items.Add(new ToolStripSeparator());
        }
        else if (units.Count == 0)
        {
            menu.Items.Add(new ToolStripMenuItem(_svc.IsReading ? L.T("Conectando…", "Connecting…") : _svc.GeneralError ?? L.T("Nenhum ar-condicionado", "No air conditioners")) { Enabled = false });
            menu.Items.Add(new ToolStripSeparator());
        }

        foreach (var unit in units)
        {
            var e = unit.State;
            var title = e is null ? $"{unit.Device.Name} — {L.T("sem resposta", "not responding")}"
                : e.On ? $"{unit.Device.Name} — {L.T("ligado", "on")}, {Ac.Degrees(e.Target)}"
                : $"{unit.Device.Name} — {L.T("desligado", "off")}";
            var sub = new ToolStripMenuItem(title) { DropDownDirection = side };
            var id = unit.Device.Id;
            if (e is not null)
            {
                sub.DropDownItems.Add(Item(e.On ? L.T("Desligar", "Turn off") : L.T("Ligar", "Turn on"), () => Run(e.On ? ShortcutAction.TurnOff : ShortcutAction.TurnOn, id), bold: true));
                sub.DropDownItems.Add(new ToolStripSeparator());
                var active = Ac.ActiveScene(e, unit.Capabilities);
                foreach (var (s, a) in new[] { (Scene.Sleep, ShortcutAction.Sleep), (Scene.QuickCool, ShortcutAction.QuickCool), (Scene.Eco, ShortcutAction.Eco) })
                {
                    var it = Item($"{Ac.SceneName(s)}  ({Ac.SceneHint(s)})", () => Run(a, id));
                    it.Checked = active == s;
                    sub.DropDownItems.Add(it);
                }
                sub.DropDownItems.Add(new ToolStripSeparator());
                var temp = new ToolStripMenuItem(L.T("Temperatura", "Temperature")) { Enabled = e.On, DropDownDirection = side };
                for (var t = 18; t <= 28; t++)
                {
                    var degrees = (double)t;
                    var it = Item($"{t} °C", () => SetTemperature(id, degrees));
                    it.Checked = e.Target == degrees;
                    temp.DropDownItems.Add(it);
                }
                sub.DropDownItems.Add(temp);
            }
            else
            {
                sub.DropDownItems.Add(new ToolStripMenuItem(unit.Error ?? L.T("Sem resposta", "Not responding")) { Enabled = false });
            }
            menu.Items.Add(sub);
        }

        if (units.Count > 1)
        {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Item(L.T("Ligar todos", "Turn all on"), () => Run(ShortcutAction.TurnOn, null)));
            menu.Items.Add(Item(L.T("Desligar todos", "Turn all off"), () => Run(ShortcutAction.TurnOff, null)));
        }
        if (units.Count > 0) menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item(L.T("Abrir o painel", "Open the panel"), () => _openPanel(false)));
        menu.Items.Add(Item(L.T("Atualizar", "Refresh"), () => _ = _svc.RefreshAsync(reloadList: true)));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item(L.T("Configurações…", "Settings…"), () => _openPanel(true)));
        var auto = Item(L.T("Iniciar com o Windows", "Start with Windows"), () =>
        {
            try { AutoStart.Enabled = !AutoStart.Enabled; }
            catch (Exception ex) { Log.Error("autostart", ex); }
        });
        auto.Checked = AutoStart.Enabled;
        menu.Items.Add(auto);
        menu.Items.Add(Item(L.T("Sair", "Exit"), _exit));
    }

    async void Run(ShortcutAction action, string? id)
    {
        var (text, ok) = await _svc.RunAsync(action, id);
        if (!ok) ShowBalloon(text, ok: false);
    }

    async void SetTemperature(string id, double degrees)
    {
        try
        {
            await _svc.ApplyAsync(id, new Change { Temperature = degrees });
        }
        catch (AcException e)
        {
            ShowBalloon(e.Message, ok: false);
        }
    }

    static ToolStripMenuItem Item(string text, Action action, bool bold = false)
    {
        var it = new ToolStripMenuItem(text);
        if (bold) it.Font = new Font(it.Font, FontStyle.Bold);
        it.Click += (_, _) => action();
        return it;
    }

    public void Dispose()
    {
        _svc.Changed -= Refresh;
        _notify.Visible = false;
        _notify.Dispose();
        _current?.Dispose();
    }

    /// <summary>The menu in the panel's colors when Windows uses the dark theme.</summary>
    sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColors()) => RoundedEdges = false;

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Color.FromArgb(0xF5, 0xF6, 0xF8) : Color.FromArgb(0x80, 0x85, 0x8E);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Color.FromArgb(0xC0, 0xC4, 0xCA);
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            using var p = new Pen(Color.FromArgb(0x38, 0xBD, 0xF8), 2);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.DrawLines(p, [new PointF(r.Left + r.Width * 0.22f, r.Top + r.Height * 0.52f), new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.72f), new PointF(r.Left + r.Width * 0.78f, r.Top + r.Height * 0.3f)]);
        }
    }

    sealed class DarkColors : ProfessionalColorTable
    {
        static readonly Color Background = Color.FromArgb(0x1B, 0x1D, 0x21);
        static readonly Color Highlight = Color.FromArgb(0x2A, 0x2D, 0x33);
        static readonly Color Line = Color.FromArgb(0x33, 0x36, 0x3C);
        public override Color ToolStripDropDownBackground => Background;
        public override Color ImageMarginGradientBegin => Background;
        public override Color ImageMarginGradientMiddle => Background;
        public override Color ImageMarginGradientEnd => Background;
        public override Color MenuBorder => Line;
        public override Color MenuItemBorder => Highlight;
        public override Color MenuItemSelected => Highlight;
        public override Color MenuItemSelectedGradientBegin => Highlight;
        public override Color MenuItemSelectedGradientEnd => Highlight;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Background;
        public override Color CheckBackground => Background;
        public override Color CheckSelectedBackground => Highlight;
        public override Color CheckPressedBackground => Highlight;
    }
}
