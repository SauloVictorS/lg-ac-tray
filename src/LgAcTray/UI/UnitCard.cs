// The card of one unit: power, temperature, mode, fan speed, swing, display light, turn off after
// and scenes, each function in its own color. A change shows up on screen right away, goes to the
// unit in steps (AcService → ThinQClient) and goes back to what the unit said if it refuses. The
// sliders send 600 ms after the last movement.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using LgAcTray.Services;
using LgAcTray.ThinQ;

namespace LgAcTray.UI;

public sealed class UnitCard : Border
{
    static readonly TimeSpan SendAfter = TimeSpan.FromMilliseconds(600);

    readonly AcService _svc;
    Unit _unit;
    AcState? _shown;
    AcState? _confirmed;
    Change? _pending;
    bool _sending;
    double? _draftTemp;
    int? _draftTimer;
    string _note = "";
    bool _noteIsError;
    bool _redrawing;
    readonly DispatcherTimer _sendTimer;
    Action? _onSend;

    // Pieces
    readonly ToggleButton _power;
    readonly TextBlock _name, _state, _sub, _room, _big, _timerText, _status, _hint, _banner, _failureText;
    readonly Button _minus, _plus;
    readonly Slider _temp, _timer;
    readonly Dictionary<Mode, ToggleButton> _modes = [];
    readonly Dictionary<FanSpeed, ToggleButton> _fans = [];
    readonly Dictionary<Scene, ToggleButton> _scenes = [];
    readonly ToggleButton _swing, _light;
    readonly TextBlock _swingSub, _lightSub;
    readonly WrapPanel _chips;
    readonly UniformGrid _modeGrid, _tiles;
    readonly StackPanel _controls;
    readonly FrameworkElement _scenesSection, _failure;
    readonly Border _bannerBox;

    public string Id => _unit.Device.Id;

    public UnitCard(Unit unit, AcService svc)
    {
        _unit = unit;
        _svc = svc;
        _shown = _confirmed = unit.State;
        _sendTimer = new DispatcherTimer { Interval = SendAfter };
        _sendTimer.Tick += (_, _) =>
        {
            _sendTimer.Stop();
            var f = _onSend;
            _onSend = null;
            f?.Invoke();
        };

        Background = Ui.Brush("Card");
        BorderBrush = Ui.Brush("Line");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(16);
        Padding = new Thickness(16);
        Width = 392;
        VerticalAlignment = VerticalAlignment.Top;
        TextElement.SetForeground(this, Ui.Brush("Ink"));

        // ── Header ─────────────────────────────────────────────────────────
        _power = new ToggleButton { Style = Ui.Style("Power"), Content = Ui.Icon(Icons.Power, 24, 2) };
        _power.Click += (_, _) =>
        {
            var on = _shown?.On == true;
            _power.IsChecked = on;
            Send(new Change { Power = !on });
        };
        _name = Ui.Text("", 15, FontWeights.SemiBold);
        _name.TextTrimming = TextTrimming.CharacterEllipsis;
        _state = Ui.Text("", 12, FontWeights.SemiBold);
        _sub = Ui.Text("", 11, color: Ui.Brush("Dim"));
        _sub.TextWrapping = TextWrapping.Wrap;
        var id = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        id.Children.Add(_name);
        id.Children.Add(_state);
        id.Children.Add(_sub);
        var header = new DockPanel();
        DockPanel.SetDock(_power, Dock.Left);
        header.Children.Add(_power);
        header.Children.Add(id);

        _banner = Ui.Text("", 12, color: Ui.Brush("RedText"));
        _banner.TextWrapping = TextWrapping.Wrap;
        _bannerBox = new Border { Child = _banner, Background = new SolidColorBrush(Color.FromArgb(0x22, 0xF4, 0x50, 0x5E)), CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 12, 0, 0) };

        // ── Temperature ────────────────────────────────────────────────────
        _room = Ui.Text("", 11, color: Ui.Brush("Dim"));
        _big = new TextBlock { FontSize = 34, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _minus = new Button { Style = Ui.Style("RoundIconButton"), Content = Ui.Icon(Icons.Minus, 18, 2), ToolTip = L.T("Diminuir a temperatura", "Lower the temperature") };
        _plus = new Button { Style = Ui.Style("RoundIconButton"), Content = Ui.Icon(Icons.Plus, 18, 2), ToolTip = L.T("Aumentar a temperatura", "Raise the temperature") };
        _minus.Click += (_, _) => QueueTemp(Ac.Clamp(TempNow() - Ac.StepC));
        _plus.Click += (_, _) => QueueTemp(Ac.Clamp(TempNow() + Ac.StepC));
        var dial = new Grid { Margin = new Thickness(0, 4, 0, 2) };
        dial.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dial.ColumnDefinitions.Add(new ColumnDefinition());
        dial.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_big, 1);
        Grid.SetColumn(_plus, 2);
        dial.Children.Add(_minus);
        dial.Children.Add(_big);
        dial.Children.Add(_plus);
        _temp = new Slider { Style = Ui.Style("ColorSlider"), Minimum = Ac.MinC, Maximum = Ac.MaxC, TickFrequency = Ac.StepC, SmallChange = Ac.StepC, LargeChange = 1, Tag = AcColors.Temperature };
        var target = L.T("Temperatura desejada", "Target temperature");
        System.Windows.Automation.AutomationProperties.SetName(_temp, target);
        _temp.ValueChanged += (_, e) =>
        {
            if (_redrawing) return;
            QueueTemp(e.NewValue);
        };
        var tempSection = Section(target, AcColors.Temperature, Icons.Thermometer, _room, dial, _temp);

        // ── Mode ───────────────────────────────────────────────────────────
        // Every mode is built; Redraw shows the ones the unit accepts, up to three per row.
        _modeGrid = new UniformGrid { Margin = new Thickness(-3, -3, -3, -3) };
        var modes = _modeGrid;
        foreach (var (m, icon, color) in new[] { (Mode.Cool, Icons.Cool, AcColors.Cool), (Mode.Heat, Icons.Heat, AcColors.Heat), (Mode.Dry, Icons.Dry, AcColors.Dry), (Mode.Fan, Icons.Fan, AcColors.Fan), (Mode.Auto, Icons.Auto, AcColors.Auto) })
        {
            var b = new ToggleButton { Style = Ui.Style("Seg"), Tag = color, Content = Ui.IconText(icon, Ac.ModeName(m)), Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(3) };
            b.Click += (_, _) =>
            {
                b.IsChecked = _shown?.Mode == m;
                if (_shown?.Mode != m) Send(new Change { Mode = m });
            };
            _modes[m] = b;
            modes.Children.Add(b);
        }
        var modeSection = Section(L.T("Modo", "Mode"), AcColors.Cool, Icons.Cool, null, modes);

        // ── Fan speed ──────────────────────────────────────────────────────
        var fans = new UniformGrid { Rows = 1, Margin = new Thickness(-3, 0, -3, 0) };
        foreach (var v in new[] { FanSpeed.Low, FanSpeed.Mid, FanSpeed.High, FanSpeed.Auto })
        {
            var b = new ToggleButton { Style = Ui.Style("Seg"), Tag = AcColors.FanSpeed, Content = Ac.FanName(v), Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(3, 0, 3, 0) };
            b.Click += (_, _) =>
            {
                b.IsChecked = _shown?.FanSpeed == v;
                if (_shown?.FanSpeed != v) Send(new Change { FanSpeed = v });
            };
            _fans[v] = b;
            fans.Children.Add(b);
        }
        var fanSection = Section(L.T("Velocidade do vento", "Fan speed"), AcColors.FanSpeed, Icons.Fan, null, fans);

        // ── Swing and display light ────────────────────────────────────────
        (_swing, _swingSub) = Tile(L.T("Aleta", "Swing"), AcColors.Swing, Icons.Swing);
        _swing.Click += (_, _) =>
        {
            _swing.IsChecked = _shown?.Swing == true;
            Send(new Change { Swing = !(_shown?.Swing ?? false) });
        };
        (_light, _lightSub) = Tile(L.T("Luz do visor", "Display light"), AcColors.Light, Icons.Display);
        _light.Click += (_, _) =>
        {
            _light.IsChecked = _shown?.Light != false;
            Send(new Change { Light = !(_shown?.Light ?? true) });
        };
        _swing.Margin = new Thickness(3, 0, 3, 0);
        _light.Margin = new Thickness(3, 0, 3, 0);
        var tiles = _tiles = new UniformGrid { Rows = 1, Margin = new Thickness(-3, 16, -3, 0) };
        tiles.Children.Add(_swing);
        tiles.Children.Add(_light);

        // ── Turn off after ─────────────────────────────────────────────────
        _chips = new WrapPanel();
        _timerText = Ui.Text("", 11, color: Ui.Brush("Dim"));
        _timer = new Slider { Style = Ui.Style("ColorSlider"), Minimum = 0, Maximum = Ac.MaxTimerMinutes, TickFrequency = 10, SmallChange = 10, LargeChange = 60, Tag = AcColors.Timer };
        System.Windows.Automation.AutomationProperties.SetName(_timer, L.T("Outro tempo para desligar sozinho", "Custom time to turn off"));
        _timer.ValueChanged += (_, e) =>
        {
            if (_redrawing) return;
            _draftTimer = (int)e.NewValue;
            _timerText.Text = TimeText(_draftTimer.Value);
            Later(() =>
            {
                var n = _draftTimer;
                _draftTimer = null;
                if (n is { } m) Send(new Change { OffAfterMinutes = m });
            });
        };
        var custom = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
        DockPanel.SetDock(_timerText, Dock.Right);
        custom.Children.Add(_timerText);
        custom.Children.Add(Ui.Text(L.T("Outro tempo", "Custom time"), 11, color: Ui.Brush("Dim")));
        var timerSection = Section(L.T("Desligar sozinho", "Turn off after"), AcColors.Timer, Icons.Timer, null, _chips, custom, _timer);

        _controls = new StackPanel();
        _controls.Children.Add(tempSection);
        _controls.Children.Add(modeSection);
        _controls.Children.Add(fanSection);
        _controls.Children.Add(tiles);
        _controls.Children.Add(timerSection);

        // ── Scenes ─────────────────────────────────────────────────────────
        var scenes = new WrapPanel();
        foreach (var (s, icon) in new[] { (Scene.Sleep, Icons.Moon), (Scene.QuickCool, Icons.Bolt), (Scene.Eco, Icons.Leaf) })
        {
            var b = new ToggleButton { Style = Ui.Style("Chip"), Tag = AcColors.Cool, Content = Ui.IconText(icon, Ac.SceneName(s), 14), ToolTip = Ac.SceneHint(s) };
            System.Windows.Automation.AutomationProperties.SetName(b, $"{Ac.SceneName(s)}. {Ac.SceneHint(s)}");
            b.Click += (_, _) =>
            {
                b.IsChecked = _shown is { } e && Ac.ActiveScene(e, _unit.Capabilities) == s;
                Send(Ac.FromScene(s));
            };
            _scenes[s] = b;
            scenes.Children.Add(b);
        }
        _scenesSection = Section(L.T("Cenas", "Scenes"), AcColors.Off, Icons.Bolt, null, scenes);

        _hint = Ui.Text(L.T("Ligue o ar para ajustar.", "Turn the unit on to adjust."), 11, color: Ui.Brush("Dim"));
        _hint.Margin = new Thickness(0, 12, 0, 0);
        _status = Ui.Text("", 11, color: Ui.Brush("Dim"));
        _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(0, 10, 0, 0);

        _failureText = Ui.Text("", 12, color: Ui.Brush("RedText"));
        _failureText.TextWrapping = TextWrapping.Wrap;
        var retry = new Button { Style = Ui.Style("Button"), Content = L.T("Tentar de novo", "Try again"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        retry.Click += async (_, _) => await _svc.RefreshAsync();
        var failure = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        failure.Children.Add(_failureText);
        failure.Children.Add(retry);
        _failure = failure;

        var root = new StackPanel();
        root.Children.Add(header);
        root.Children.Add(_bannerBox);
        root.Children.Add(_controls);
        root.Children.Add(_hint);
        root.Children.Add(_scenesSection);
        root.Children.Add(_failure);
        root.Children.Add(_status);
        Child = root;

        Redraw();
    }

    // ── What comes from the service ─────────────────────────────────────────

    /// <summary>A new read. A change on its way keeps what the screen shows.</summary>
    public void Update(Unit unit)
    {
        _unit = unit;
        if (!_sending && _pending is null)
        {
            _shown = _confirmed = unit.State;
            if (!_noteIsError) _note = "";
        }
        Redraw();
    }

    // ── Changing ───────────────────────────────────────────────────────────

    void Send(Change c)
    {
        c = Ac.Fit(c, _unit.Capabilities);
        if (c.IsEmpty)
        {
            Redraw();
            return;
        }
        if (_shown is not null) _shown = Ac.Apply(_shown, c);
        _pending = _pending is null ? c : _pending.With(c);
        _note = L.T("Aplicando…", "Applying…");
        _noteIsError = false;
        Redraw();
        _ = Pump();
    }

    async Task Pump()
    {
        if (_sending || _pending is null) return;
        var c = _pending;
        _pending = null;
        _sending = true;
        Redraw();
        try
        {
            var said = await _svc.ApplyAsync(Id, c);
            _confirmed = said;
            if (_pending is null) _shown = said;
            _note = "";
            _noteIsError = false;
        }
        catch (AcException e)
        {
            _pending = null;
            _shown = _confirmed;
            _note = e.Message;
            _noteIsError = true;
        }
        catch (Exception e)
        {
            Log.Error("card", e);
            _pending = null;
            _shown = _confirmed;
            _note = L.T("O pedido ao ar-condicionado falhou. Tente de novo.", "The request to the air conditioner failed. Try again.");
            _noteIsError = true;
        }
        finally
        {
            _sending = false;
        }
        Redraw();
        if (_pending is not null) _ = Pump();
    }

    double TempNow() => _draftTemp ?? _shown?.Target ?? 24;

    void QueueTemp(double v)
    {
        _draftTemp = Ac.Clamp(v);
        _redrawing = true;
        _temp.Value = _draftTemp.Value;
        _redrawing = false;
        _big.Text = Ac.Degrees(_draftTemp);
        Later(() =>
        {
            var t = _draftTemp;
            _draftTemp = null;
            if (t is { } x && x != _shown?.Target) Send(new Change { Temperature = x });
            else Redraw();
        });
    }

    void Later(Action f)
    {
        _onSend = f;
        _sendTimer.Stop();
        _sendTimer.Start();
    }

    static string TimeText(int minutes) => minutes == 0 ? L.T("Não", "Never") : Ac.Duration(minutes);

    // ── Drawing ────────────────────────────────────────────────────────────

    void Redraw()
    {
        _redrawing = true;
        try
        {
            var e = _shown;
            var on = e?.On == true;
            var busy = _sending || _pending is not null;

            var name = _unit.Device.Name;
            _name.Text = name;
            _power.IsChecked = on;
            _power.IsEnabled = e is not null;
            var action = on ? L.T($"Desligar {name}", $"Turn off {name}") : L.T($"Ligar {name}", $"Turn on {name}");
            _power.ToolTip = action;
            System.Windows.Automation.AutomationProperties.SetName(_power, action);
            _state.Text = e is null ? "—" : on ? L.T("Ligado", "On") : L.T("Desligado", "Off");
            _state.Foreground = on ? AcColors.Power : Ui.Brush("Dim");
            _sub.Text = e is null ? "" : on ? Ac.Activity(e) : e.OffInMinutes is { } n ? Ac.TurnsOffIn(n) : "";
            _sub.Visibility = _sub.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _room.Text = e?.Current is not null ? L.T($"Ambiente {Ac.Degrees(e.Current)}", $"Room {Ac.Degrees(e.Current)}") : "";

            _bannerBox.Visibility = e?.Fault == true ? Visibility.Visible : Visibility.Collapsed;
            _banner.Text = L.T("O aparelho avisou de uma falha. Veja no app ThinQ.", "The unit reported a fault. Check the ThinQ app.");

            _failure.Visibility = e is null ? Visibility.Visible : Visibility.Collapsed;
            _failureText.Text = _unit.Error ?? L.T("Não consegui ler este ar-condicionado.", "Couldn't read this air conditioner.");
            _controls.Visibility = e is null ? Visibility.Collapsed : Visibility.Visible;
            _scenesSection.Visibility = e is null ? Visibility.Collapsed : Visibility.Visible;
            _hint.Visibility = e is not null && !on ? Visibility.Visible : Visibility.Collapsed;
            _controls.Opacity = on ? 1 : 0.55;

            // Temperature
            var t = _draftTemp ?? e?.Target;
            _big.Text = Ac.Degrees(t);
            _big.Foreground = on ? AcColors.Temperature : Ui.Brush("Dim");
            _temp.Value = t ?? 24;
            foreach (var c in new UIElement[] { _minus, _plus, _temp }) c.IsEnabled = on;

            // Mode and fan speed: only what the unit accepts (and the current one, if it isn't listed)
            var caps = _unit.Capabilities;
            foreach (var (m, b) in _modes)
            {
                b.IsChecked = e?.Mode == m;
                b.IsEnabled = on;
                b.Visibility = caps.Modes.Contains(m) || e?.Mode == m ? Visibility.Visible : Visibility.Collapsed;
            }
            _modeGrid.Columns = Math.Min(3, Math.Max(1, _modes.Values.Count(b => b.Visibility == Visibility.Visible)));
            foreach (var (v, b) in _fans)
            {
                b.IsChecked = e?.FanSpeed == v;
                b.IsEnabled = on;
                b.Visibility = caps.FanSpeeds.Contains(v) || e?.FanSpeed == v ? Visibility.Visible : Visibility.Collapsed;
            }

            // Swing and light: a tile only if the unit lets it be switched
            _swing.IsChecked = e?.Swing == true;
            _swingSub.Text = e?.Swing == true ? L.T("Sobe e desce", "Up and down") : L.T("Parada", "Fixed");
            _swing.IsEnabled = on;
            _swing.Visibility = caps.Swing ? Visibility.Visible : Visibility.Collapsed;
            _light.IsChecked = e?.Light != false;
            _lightSub.Text = e?.Light == false ? L.T("Apagada", "Off") : L.T("Acesa", "On");
            _light.IsEnabled = on;
            _light.Visibility = caps.Light ? Visibility.Visible : Visibility.Collapsed;
            _tiles.Visibility = caps.Swing || caps.Light ? Visibility.Visible : Visibility.Collapsed;

            // Turn off after
            var current = _draftTimer ?? e?.OffInMinutes ?? 0;
            _chips.Children.Clear();
            var options = Ac.TimerOptionsMinutes.ToList();
            if (current > 0 && !options.Contains(current)) options.Add(current);
            foreach (var minutes in options)
            {
                var label = minutes == 0 ? TimeText(0) : Ac.TimerOptionsMinutes.Contains(minutes) ? Ac.Duration(minutes) : L.T($"faltam {Ac.Duration(minutes)}", $"{Ac.Duration(minutes)} left");
                var b = new ToggleButton { Style = Ui.Style("Chip"), Tag = AcColors.Timer, Content = label, IsChecked = minutes == current, IsEnabled = on };
                var m = minutes;
                b.Click += (_, _) =>
                {
                    b.IsChecked = m == current;
                    _draftTimer = null;
                    if (m != current) Send(new Change { OffAfterMinutes = m });
                };
                _chips.Children.Add(b);
            }
            _timer.Value = current;
            _timer.IsEnabled = on;
            _timerText.Text = TimeText(current);

            // Scenes
            var active = e is null ? null : Ac.ActiveScene(e, caps);
            foreach (var (s, b) in _scenes)
            {
                b.IsChecked = s == active;
                b.IsEnabled = !_sending;
            }

            _status.Text = _note;
            _status.Foreground = _noteIsError ? Ui.Brush("RedText") : Ui.Brush("Dim");
            _status.Visibility = _note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Opacity = busy ? 0.92 : 1;
        }
        finally
        {
            _redrawing = false;
        }
    }

    // ── Pieces ─────────────────────────────────────────────────────────────

    /// <summary>A block of controls with the label in the function's color (and something on the right, optional).</summary>
    static FrameworkElement Section(string label, Brush color, string icon, FrameworkElement? right, params FrameworkElement[] body)
    {
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        if (right is not null)
        {
            DockPanel.SetDock(right, Dock.Right);
            header.Children.Add(right);
        }
        var r = Ui.IconText(icon, label, 14);
        TextElement.SetForeground(r, color);
        TextElement.SetFontSize(r, 11);
        TextElement.SetFontWeight(r, FontWeights.SemiBold);
        header.Children.Add(r);
        var p = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
        p.Children.Add(header);
        foreach (var c in body) p.Children.Add(c);
        return p;
    }

    /// <summary>An on/off tile (swing, light), with the state in words.</summary>
    static (ToggleButton, TextBlock) Tile(string name, Brush color, string icon)
    {
        var sub = Ui.Text("", 11, color: Ui.Brush("Dim"));
        var text = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Ui.Text(name, 12, FontWeights.SemiBold));
        text.Children.Add(sub);
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(Ui.Icon(icon, 20));
        content.Children.Add(text);
        var b = new ToggleButton { Style = Ui.Style("Tile"), Tag = color, Content = content };
        System.Windows.Automation.AutomationProperties.SetName(b, name);
        return (b, sub);
    }
}
