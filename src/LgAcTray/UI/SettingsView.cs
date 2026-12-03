// The settings inside the panel: the LG token (tested before saving), the account region, start
// with Windows, the language and the keyboard shortcuts (recorded by pressing the combination).

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using LgAcTray.Services;
using LgAcTray.ThinQ;

namespace LgAcTray.UI;

public sealed class SettingsView : UserControl
{
    readonly AcService _svc;
    readonly AppConfig _config;
    readonly Func<List<Shortcut>, List<string>> _register;
    readonly Action _languageChanged;

    readonly TextBlock _tokenState, _tokenResult, _shortcutsResult;
    readonly PasswordBox _token;
    readonly Button _saveToken, _removeToken;
    readonly ComboBox _region, _language;
    readonly TextBox _country;
    readonly CheckBox _autostart;
    readonly StackPanel _rows;
    List<Shortcut> _draft = [];
    bool _loading;

    /// <summary>A shortcut field is waiting for keys (Esc belongs to it, not to the panel).</summary>
    public bool CapturingKeys { get; private set; }

    // Properties, not fields: the names come out in the language in use each time the view is built.
    static (string Url, string Name)[] Regions =>
    [
        ("https://api-aic.lgthinq.com", L.T("Américas (AIC)", "Americas (AIC)")),
        ("https://api-eic.lgthinq.com", L.T("Europa, Oriente Médio e África (EIC)", "Europe, Middle East and Africa (EIC)")),
        ("https://api-kic.lgthinq.com", L.T("Ásia e Pacífico (KIC)", "Asia Pacific (KIC)")),
    ];

    static (ShortcutAction Action, string Name)[] Actions =>
    [
        (ShortcutAction.Panel, L.T("Abrir o painel", "Open the panel")),
        (ShortcutAction.Toggle, L.T("Ligar / desligar", "Turn on / off")),
        (ShortcutAction.TurnOn, L.T("Ligar", "Turn on")),
        (ShortcutAction.TurnOff, L.T("Desligar", "Turn off")),
        (ShortcutAction.Sleep, L.T("Cena Dormir", "Sleep scene")),
        (ShortcutAction.QuickCool, L.T("Cena Gelar rápido", "Quick cool scene")),
        (ShortcutAction.Eco, L.T("Cena Econômico", "Eco scene")),
        (ShortcutAction.TempUp, L.T("Aumentar 1 °C", "Raise 1 °C")),
        (ShortcutAction.TempDown, L.T("Diminuir 1 °C", "Lower 1 °C")),
    ];

    /// <summary>The languages, with the config.json value. Português and English stay in their own language.</summary>
    static (string Value, string Name)[] Languages =>
    [
        ("auto", L.T("Automático (idioma do Windows)", "Automatic (Windows language)")),
        ("pt", "Português"),
        ("en", "English"),
    ];

    /// <param name="languageChanged">Called after the language in use changed: the app rebuilds the UI.</param>
    public SettingsView(AcService svc, AppConfig config, Func<List<Shortcut>, List<string>> register, Action? languageChanged = null)
    {
        _svc = svc;
        _config = config;
        _register = register;
        _languageChanged = languageChanged ?? (() => { });
        Width = 420;
        HorizontalAlignment = HorizontalAlignment.Left;
        TextElement.SetFontSize(this, 12);

        var root = new StackPanel();

        // ── Token ──────────────────────────────────────────────────────────
        var tokenTitle = L.T("Token da LG ThinQ", "LG ThinQ token");
        root.Children.Add(Heading(tokenTitle));
        _tokenState = Ui.Text("", 12, FontWeights.SemiBold);
        root.Children.Add(_tokenState);
        root.Children.Add(Paragraph(L.T(
            "Crie um token pessoal (PAT) com a sua conta LG, com permissão para ver e controlar os aparelhos. Ele fica guardado no Gerenciador de Credenciais do Windows, nunca em arquivo.",
            "Create a personal access token (PAT) with your LG account, with permission to view and control devices. It is kept in the Windows Credential Manager, never in a file.")));
        var link = new Button { Style = Ui.Style("LinkButton"), Content = L.T("Abrir connect-pat.lgthinq.com", "Open connect-pat.lgthinq.com"), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        link.Click += (_, _) => Open("https://connect-pat.lgthinq.com");
        root.Children.Add(link);

        _token = new PasswordBox { Margin = new Thickness(0, 10, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(_token, tokenTitle);
        _token.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter) await SaveToken();
        };
        root.Children.Add(_token);
        _saveToken = new Button { Style = Ui.Style("PrimaryButton"), Content = L.T("Testar e salvar", "Test and save"), Margin = new Thickness(0, 0, 8, 0) };
        _saveToken.Click += async (_, _) => await SaveToken();
        _removeToken = new Button { Style = Ui.Style("Button"), Content = L.T("Remover token", "Remove token") };
        _removeToken.Click += async (_, _) =>
        {
            await _svc.SaveTokenAsync(null);
            _tokenResult!.Text = L.T("Token removido.", "Token removed.");
            _tokenResult.Foreground = Ui.Brush("Dim");
            Load();
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(_saveToken);
        buttons.Children.Add(_removeToken);
        root.Children.Add(buttons);
        _tokenResult = Paragraph("");
        root.Children.Add(_tokenResult);

        // ── Account ────────────────────────────────────────────────────────
        var accountTitle = L.T("Região da conta", "Account region");
        root.Children.Add(Heading(accountTitle));
        var account = new Grid();
        account.ColumnDefinitions.Add(new ColumnDefinition());
        account.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        _region = new ComboBox { Margin = new Thickness(0, 0, 8, 0) };
        foreach (var (_, name) in Regions) _region.Items.Add(name);
        System.Windows.Automation.AutomationProperties.SetName(_region, accountTitle);
        _country = new TextBox { MaxLength = 2, CharacterCasing = CharacterCasing.Upper, ToolTip = L.T("País da conta (duas letras, ex.: BR)", "Account country (two letters, e.g. US)") };
        System.Windows.Automation.AutomationProperties.SetName(_country, L.T("País da conta", "Account country"));
        Grid.SetColumn(_country, 1);
        account.Children.Add(_region);
        account.Children.Add(_country);
        root.Children.Add(account);
        root.Children.Add(Paragraph(L.T(
            "Brasil: Américas e BR. Mude só se a sua conta LG for de outro país.",
            "The region and two-letter country code of your LG account, e.g. Americas and US, or Europe and GB.")));
        _region.SelectionChanged += (_, _) => SaveAccount();
        _country.LostFocus += (_, _) => SaveAccount();

        // ── General ────────────────────────────────────────────────────────
        root.Children.Add(Heading(L.T("Geral", "General")));
        _autostart = new CheckBox { Style = Ui.Style("Switch"), Content = L.T("Iniciar com o Windows", "Start with Windows") };
        _autostart.Click += (_, _) =>
        {
            try { AutoStart.Enabled = _autostart.IsChecked == true; }
            catch (Exception e) { Log.Error("autostart", e); }
            _autostart.IsChecked = AutoStart.Enabled;
        };
        root.Children.Add(_autostart);

        // The language: the label is in both, for whoever landed on the language they can't read.
        var languageRow = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var languageLabel = Ui.Text("Idioma / Language", 12);
        languageLabel.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(languageLabel, Dock.Left);
        _language = new ComboBox();
        foreach (var (_, name) in Languages) _language.Items.Add(name);
        System.Windows.Automation.AutomationProperties.SetName(_language, "Idioma / Language");
        _language.SelectionChanged += (_, _) => SaveLanguage();
        languageRow.Children.Add(languageLabel);
        languageRow.Children.Add(_language);
        root.Children.Add(languageRow);

        // ── Shortcuts ──────────────────────────────────────────────────────
        root.Children.Add(Heading(L.T("Atalhos de teclado", "Keyboard shortcuts")));
        root.Children.Add(Paragraph(L.T(
            "Clique no campo e aperte a combinação (com Ctrl, Alt, Shift ou Win). Funcionam com qualquer janela em foco. Aparelho vazio = todos.",
            "Click the field and press the key combination (with Ctrl, Alt, Shift or Win). They work whichever window is in focus. \"All\" acts on every unit.")));
        _rows = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        root.Children.Add(_rows);
        var add = new Button { Style = Ui.Style("Button"), Content = Ui.IconText(Icons.Plus, L.T("Adicionar atalho", "Add shortcut"), 14), Margin = new Thickness(0, 0, 8, 0) };
        add.Click += (_, _) =>
        {
            _draft.Add(new Shortcut { Action = ShortcutAction.Toggle });
            DrawShortcuts();
        };
        var saveShortcuts = new Button { Style = Ui.Style("PrimaryButton"), Content = L.T("Salvar atalhos", "Save shortcuts") };
        saveShortcuts.Click += (_, _) => SaveShortcuts();
        var shortcutButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        shortcutButtons.Children.Add(add);
        shortcutButtons.Children.Add(saveShortcuts);
        root.Children.Add(shortcutButtons);
        _shortcutsResult = Paragraph("");
        root.Children.Add(_shortcutsResult);

        // ── Footer ─────────────────────────────────────────────────────────
        var folder = new Button { Style = Ui.Style("LinkButton"), Content = L.T("Abrir a pasta das configurações e do log", "Open the settings and log folder"), Margin = new Thickness(0, 18, 0, 4), HorizontalAlignment = HorizontalAlignment.Left };
        folder.Click += (_, _) =>
        {
            System.IO.Directory.CreateDirectory(AppConfig.Folder);
            Open(AppConfig.Folder);
        };
        root.Children.Add(folder);

        Content = root;
    }

    /// <summary>Reads what is saved again (each time the view opens).</summary>
    public void Load()
    {
        _loading = true;
        var has = _svc.HasToken;
        _tokenState.Text = has ? L.T("✓ Token salvo", "✓ Token saved") : L.T("Nenhum token salvo", "No token saved");
        _tokenState.Foreground = has ? AcColors.Power : Ui.Brush("RedText");
        _removeToken.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        _token.Password = "";
        var i = Array.FindIndex(Regions, r => r.Url == _config.BaseUrl);
        _region.SelectedIndex = i < 0 ? 0 : i;
        _country.Text = _config.Country;
        _autostart.IsChecked = AutoStart.Enabled;
        var j = Array.FindIndex(Languages, x => x.Value == _config.Language);
        _language.SelectedIndex = j < 0 ? 0 : j;
        _draft = _config.Shortcuts.Select(Copy).ToList();
        _shortcutsResult.Text = "";
        DrawShortcuts();
        _loading = false;
    }

    async Task SaveToken()
    {
        var t = _token.Password.Trim();
        if (t.Length == 0)
        {
            Result(_tokenResult, L.T("Cole o token no campo acima.", "Paste the token in the field above."), error: true);
            return;
        }
        _saveToken.IsEnabled = false;
        Result(_tokenResult, L.T("Testando com a LG…", "Testing with LG…"), error: false);
        try
        {
            var found = await _svc.TestTokenAsync(t);
            await _svc.SaveTokenAsync(t);
            var names = string.Join(", ", found.Select(d => d.Name));
            Result(_tokenResult, found.Count switch
            {
                0 => L.T("Token salvo, mas a conta não tem nenhum ar-condicionado.", "Token saved, but the account has no air conditioners."),
                1 => L.T($"Token salvo. Achei: {names}.", $"Token saved. Found: {names}."),
                _ => L.T($"Token salvo. Achei {found.Count}: {names}.", $"Token saved. Found {found.Count}: {names}."),
            }, error: false);
            Load();
        }
        catch (AcException e)
        {
            Result(_tokenResult, L.T($"Não salvei: {e.Message}", $"Not saved: {e.Message}"), error: true);
        }
        finally
        {
            _saveToken.IsEnabled = true;
        }
    }

    void SaveLanguage()
    {
        if (_loading) return;
        var value = Languages[Math.Max(0, _language.SelectedIndex)].Value;
        if (value == _config.Language) return;
        _config.Language = value;
        try { _config.Save(); }
        catch (Exception e) { Log.Error("save config", e); }
        var now = L.FromConfig(value);
        if (now == L.Current) return;
        L.Current = now;
        // After this click: the whole UI (this view included) is rebuilt in the new language.
        Dispatcher.BeginInvoke(_languageChanged);
    }

    void SaveAccount()
    {
        if (_loading) return;
        var url = Regions[Math.Max(0, _region.SelectedIndex)].Url;
        var country = _country.Text.Trim().ToUpperInvariant();
        if (country.Length != 2) country = _config.Country;
        if (url == _config.BaseUrl && country == _config.Country) return;
        _config.BaseUrl = url;
        _config.Country = country;
        _country.Text = country;
        try { _config.Save(); }
        catch (Exception e) { Log.Error("save config", e); }
        _ = _svc.SaveTokenAsync(CredentialStore.Get());
    }

    // ── Shortcuts ────────────────────────────────────────────────────────────

    static Shortcut Copy(Shortcut s) => new() { Keys = s.Keys, Action = s.Action, Device = s.Device };

    void DrawShortcuts()
    {
        _rows.Children.Clear();
        var devices = _svc.Units.Select(u => u.Device).ToList();
        var actions = Actions;
        foreach (var s in _draft)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var keys = new TextBox { Text = s.Keys.Length > 0 ? HotKeys.Display(s.Keys) : "", IsReadOnly = true, IsReadOnlyCaretVisible = false, Cursor = Cursors.Hand, ToolTip = L.T("Clique e aperte a combinação", "Click and press the key combination"), Margin = new Thickness(0, 0, 6, 0) };
            System.Windows.Automation.AutomationProperties.SetName(keys, L.T("Teclas do atalho", "Shortcut keys"));
            keys.GotKeyboardFocus += (_, _) =>
            {
                CapturingKeys = true;
                keys.Text = L.T("Aperte as teclas…", "Press the keys…");
                // The active shortcuts go off while recording: otherwise Windows grabs them before the field.
                _register([]);
            };
            keys.LostKeyboardFocus += (_, _) =>
            {
                CapturingKeys = false;
                _register(_config.Shortcuts);
                keys.Text = s.Keys.Length > 0 ? HotKeys.Display(s.Keys) : "";
            };
            keys.PreviewKeyDown += (_, e) =>
            {
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key == Key.Tab) return;
                e.Handled = true;
                if (key == Key.Escape || key == Key.Back || key == Key.Delete)
                {
                    s.Keys = key == Key.Escape ? s.Keys : "";
                    Keyboard.ClearFocus();
                    return;
                }
                var text = HotKeys.FromKeys(Keyboard.Modifiers, key);
                if (text is null) return;
                s.Keys = text;
                keys.Text = HotKeys.Display(text);
                _shortcutsResult.Text = "";
            };

            var action = new ComboBox { Margin = new Thickness(0, 0, 6, 0) };
            foreach (var (_, name) in actions) action.Items.Add(name);
            action.SelectedIndex = Math.Max(0, Array.FindIndex(actions, x => x.Action == s.Action));
            System.Windows.Automation.AutomationProperties.SetName(action, L.T("O que o atalho faz", "What the shortcut does"));

            var device = new ComboBox { Margin = new Thickness(0, 0, 6, 0) };
            device.Items.Add(L.T("Todos", "All"));
            foreach (var d in devices) device.Items.Add(d.Name);
            var idx = string.IsNullOrEmpty(s.Device) ? 0 : devices.FindIndex(x => x.Id == s.Device || x.Name == s.Device) + 1;
            if (idx == 0 && !string.IsNullOrEmpty(s.Device))
            {
                // A device that isn't in the list right now (not read yet): kept by name.
                device.Items.Add(s.Device);
                idx = device.Items.Count - 1;
            }
            device.SelectedIndex = idx;
            System.Windows.Automation.AutomationProperties.SetName(device, L.T("Aparelho do atalho", "Shortcut unit"));
            device.IsEnabled = s.Action != ShortcutAction.Panel;
            action.SelectionChanged += (_, _) =>
            {
                s.Action = actions[action.SelectedIndex].Action;
                device.IsEnabled = s.Action != ShortcutAction.Panel;
            };
            device.SelectionChanged += (_, _) =>
            {
                var i = device.SelectedIndex;
                s.Device = i <= 0 ? null : i <= devices.Count ? devices[i - 1].Id : (string)device.Items[i];
            };

            var remove = new Button { Style = Ui.Style("IconButton"), Content = Ui.Icon(Icons.Trash, 15), ToolTip = L.T("Remover atalho", "Remove shortcut") };
            remove.Click += (_, _) =>
            {
                _draft.Remove(s);
                DrawShortcuts();
            };

            Grid.SetColumn(action, 1);
            Grid.SetColumn(device, 2);
            Grid.SetColumn(remove, 3);
            row.Children.Add(keys);
            row.Children.Add(action);
            row.Children.Add(device);
            row.Children.Add(remove);
            _rows.Children.Add(row);
        }
        if (_draft.Count == 0) _rows.Children.Add(Ui.Text(L.T("Nenhum atalho.", "No shortcuts."), 12, color: Ui.Brush("Dim")));
    }

    void SaveShortcuts()
    {
        var valid = _draft.Where(s => s.Keys.Length > 0).ToList();
        var duplicates = valid.GroupBy(s => s.Keys, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => HotKeys.Display(g.Key)).ToList();
        if (duplicates.Count > 0)
        {
            var list = string.Join(", ", duplicates);
            Result(_shortcutsResult, L.T($"Combinação repetida: {list}.", $"Duplicate combination: {list}."), error: true);
            return;
        }
        var failures = _register(valid);
        _config.Shortcuts = valid;
        _draft = valid.Select(Copy).ToList();
        try { _config.Save(); }
        catch (Exception e)
        {
            Log.Error("save config", e);
            Result(_shortcutsResult, L.T("Não consegui salvar o arquivo de configurações.", "Couldn't save the settings file."), error: true);
            return;
        }
        DrawShortcuts();
        Result(_shortcutsResult, failures.Count == 0 ? L.T("Atalhos salvos.", "Shortcuts saved.") : string.Join("\n", failures), error: failures.Count > 0);
    }

    // ── Pieces ───────────────────────────────────────────────────────────────

    static TextBlock Heading(string text) =>
        new() { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 18, 0, 6) };

    static TextBlock Paragraph(string text) =>
        new() { Text = text, FontSize = 11.5, Foreground = Ui.Brush("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };

    static void Result(TextBlock t, string text, bool error)
    {
        t.Text = text;
        t.Foreground = error ? Ui.Brush("RedText") : Ui.Brush("Dim");
    }

    static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception e) { Log.Error("open", e); }
    }
}
