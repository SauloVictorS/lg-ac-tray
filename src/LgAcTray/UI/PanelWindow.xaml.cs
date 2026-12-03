// O painel: abre perto do ícone da bandeja (ou no canto da tela, por atalho), mostra um cartão por
// aparelho e as configurações, e some quando perde o foco ou com Esc.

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
    readonly Dictionary<string, UnitCard> _cartoes = [];
    POINT? _ancora;
    DateTime _escondidoEm = DateTime.MinValue;
    bool _naConfig;

    static readonly TimeSpan LeituraVelha = TimeSpan.FromSeconds(30);

    public PanelWindow(AcService svc, AppConfig config, SettingsView settings)
    {
        InitializeComponent();
        _svc = svc;
        _config = config;
        _settings = settings;
        Config.Content = settings;

        BtnVoltar.Content = Ui.Icone(Icones.Back, 16);
        BtnAtualizar.Content = Ui.Icone(Icones.Refresh, 16);
        BtnConfig.Content = Ui.Icone(Icones.Gear, 16);
        BtnFechar.Content = Ui.Icone(Icones.Close, 15);
        BtnAtualizar.Click += async (_, _) => await _svc.AtualizarAsync(listaNova: true);
        BtnConfig.Click += (_, _) => MostrarConfig(!_naConfig);
        BtnVoltar.Click += (_, _) => MostrarConfig(false);
        BtnFechar.Click += (_, _) => Esconder();
        BtnTentar.Click += async (_, _) => await _svc.AtualizarAsync(listaNova: true);
        BtnAbrirConfig.Click += (_, _) => MostrarConfig(true);

        _svc.Mudou += Desenhar;
        Deactivated += (_, _) => Esconder();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !_settings.CapturandoTecla)
            {
                if (_naConfig) MostrarConfig(false);
                else Esconder();
                e.Handled = true;
            }
        };
        SizeChanged += (_, _) => { if (IsVisible) Posicionar(); };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Posicionar);
        SourceInitialized += (_, _) => Cantos();
        Desenhar();
    }

    // ── Mostrar e esconder ──────────────────────────────────────────────────

    /// <summary>O clique no ícone: abre perto do cursor ou fecha se já está aberto.</summary>
    public void Alternar(bool perto)
    {
        // O clique no ícone tira o foco do painel antes de chegar aqui: não reabrir na hora.
        if (IsVisible || DateTime.Now - _escondidoEm < TimeSpan.FromMilliseconds(350))
        {
            Esconder();
            return;
        }
        Mostrar(perto);
    }

    public void Mostrar(bool perto, bool config = false)
    {
        _ancora = perto && GetCursorPos(out var p) ? p : null;
        MostrarConfig(config || !_svc.TemToken);
        if (!IsVisible)
        {
            Left = -32000;
            Top = -32000;
            Show();
            UpdateLayout();
        }
        Posicionar();
        Activate();
        Focus();
        if (!_naConfig && (DateTime.Now - _svc.LidoEm > LeituraVelha || _svc.Unidades.Count == 0)) _ = _svc.AtualizarAsync();
    }

    public void Esconder()
    {
        if (!IsVisible) return;
        Hide();
        _escondidoEm = DateTime.Now;
        // Escondido, o app fica o dia todo na bandeja: devolve ao Windows a memória que a tela usou.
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

    void MostrarConfig(bool sim)
    {
        _naConfig = sim;
        if (sim) _settings.Carregar();
        Desenhar();
    }

    // ── Desenhar ──────────────────────────────────────────────────────────

    void Desenhar()
    {
        Titulo.Text = _naConfig ? "Configurações" : _svc.Demo ? "Ar-condicionado (demonstração)" : "Ar-condicionado";
        BtnVoltar.Visibility = _naConfig ? Visibility.Visible : Visibility.Collapsed;
        BtnAtualizar.Visibility = _naConfig ? Visibility.Collapsed : Visibility.Visible;
        BtnAtualizar.IsEnabled = !_svc.Lendo;
        BtnConfig.Visibility = _naConfig ? Visibility.Collapsed : Visibility.Visible;
        Config.Visibility = _naConfig ? Visibility.Visible : Visibility.Collapsed;
        Cartoes.Visibility = _naConfig ? Visibility.Collapsed : Visibility.Visible;

        var unidades = _svc.Unidades;

        // Os cartões: um por aparelho, reaproveitados entre leituras (guardam o que está a caminho).
        foreach (var id in _cartoes.Keys.Except(unidades.Select(u => u.Aparelho.Id)).ToList()) _cartoes.Remove(id);
        foreach (var u in unidades)
        {
            if (_cartoes.TryGetValue(u.Aparelho.Id, out var c)) c.Atualizar(u);
            else _cartoes[u.Aparelho.Id] = new UnitCard(u, _svc);
        }
        if (_config.Foco != "todos" && !_cartoes.ContainsKey(_config.Foco)) _config.Foco = "todos";
        Cartoes.Children.Clear();
        var primeiro = true;
        foreach (var u in unidades)
        {
            if (_config.Foco != "todos" && u.Aparelho.Id != _config.Foco) continue;
            var c = _cartoes[u.Aparelho.Id];
            c.Margin = new Thickness(primeiro ? 0 : 10, 0, 0, 0);
            primeiro = false;
            Cartoes.Children.Add(c);
        }

        // A troca de aparelho: só com mais de um.
        Troca.Children.Clear();
        if (!_naConfig && unidades.Count > 1)
        {
            void Opcao(string id, string rotulo, bool? ligado)
            {
                var b = new ToggleButton { Style = Ui.Estilo("Seg"), Height = 30, Margin = new Thickness(0, 0, 4, 0), IsChecked = _config.Foco == id, Tag = Ui.Recurso("Accent") };
                var conteudo = new StackPanel { Orientation = Orientation.Horizontal };
                if (ligado is { } l)
                {
                    conteudo.Children.Add(new System.Windows.Shapes.Ellipse
                    {
                        Width = 7,
                        Height = 7,
                        Margin = new Thickness(0, 0, 6, 0),
                        Fill = l ? ArCores.Power : Ui.Recurso("Dim4"),
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                }
                conteudo.Children.Add(new TextBlock { Text = rotulo, VerticalAlignment = VerticalAlignment.Center });
                b.Content = conteudo;
                System.Windows.Automation.AutomationProperties.SetName(b, ligado is null ? rotulo : $"{rotulo} ({(ligado == true ? "ligado" : "desligado")})");
                b.Click += (_, _) =>
                {
                    _config.Foco = id;
                    TrySalvar();
                    Desenhar();
                };
                Troca.Children.Add(b);
            }
            foreach (var u in unidades) Opcao(u.Aparelho.Id, NomeCurto(u.Aparelho.Nome), u.Estado?.Ligado ?? false);
            Opcao("todos", "Os dois", null);
            if (unidades.Count > 2) ((TextBlock)((StackPanel)((ToggleButton)Troca.Children[^1]).Content).Children[0]).Text = "Todos";
        }

        // A mensagem: conectando, falha geral ou nenhum aparelho.
        string? titulo = null, texto = null;
        var podeTentar = true;
        if (!_naConfig && unidades.Count == 0)
        {
            if (_svc.Lendo) (titulo, texto, podeTentar) = ("Conectando aos ares-condicionados…", "", false);
            else if (!_svc.TemToken) (titulo, texto, podeTentar) = ("Falta o token da LG ThinQ", "Crie um token pessoal em connect-pat.lgthinq.com e salve nas configurações.", false);
            else if (_svc.ErroGeral is { } e) (titulo, texto) = ("Não consegui ler os ares-condicionados", e);
            else (titulo, texto) = ("Nenhum ar-condicionado na conta", "A conta ThinQ deste token não tem ar-condicionado.");
        }
        else if (!_naConfig && _svc.ErroGeral is { } e2)
        {
            (titulo, texto) = ("Não consegui atualizar", e2);
        }
        Mensagem.Visibility = titulo is null ? Visibility.Collapsed : Visibility.Visible;
        MensagemTitulo.Text = titulo ?? "";
        MensagemTexto.Text = texto ?? "";
        MensagemTexto.Visibility = string.IsNullOrEmpty(texto) ? Visibility.Collapsed : Visibility.Visible;
        BtnTentar.Visibility = podeTentar ? Visibility.Visible : Visibility.Collapsed;
        BtnAbrirConfig.Visibility = !_svc.TemToken || (_svc.ErroGeral?.Contains("token", StringComparison.OrdinalIgnoreCase) ?? false) ? Visibility.Visible : Visibility.Collapsed;
    }

    static string NomeCurto(string nome)
    {
        // "Ar do Quarto" → "Quarto"; o nome inteiro fica na dica e no cartão.
        foreach (var prefixo in new[] { "Ar-condicionado ", "Ar condicionado ", "Ar do ", "Ar da ", "Ar de ", "Ar " })
            if (nome.StartsWith(prefixo, StringComparison.OrdinalIgnoreCase) && nome.Length > prefixo.Length) return nome[prefixo.Length..];
        return nome;
    }

    void TrySalvar()
    {
        try { _config.Salvar(); }
        catch (Exception e) { Log.Erro("salvar config", e); }
    }

    // ── Posição (em pixels físicos, no monitor do cursor) ───────────────────────

    void Posicionar()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var ponto = _ancora ?? (GetCursorPos(out var c) ? c : new POINT());
        var mon = MonitorFromPoint(ponto, MonitorDefaultToNearest);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref info)) return;
        var escala = GetDpiForMonitor(mon, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1.0;
        var work = info.rcWork;
        var tela = info.rcMonitor;

        // Não passar da altura da área útil: o conteúdo rola.
        var maxAlt = (work.Bottom - work.Top) / escala - 24;
        Rolagem.MaxHeight = Math.Max(200, maxAlt - 80);

        var w = (int)Math.Ceiling(ActualWidth * escala);
        var h = (int)Math.Ceiling(ActualHeight * escala);
        var m = (int)(12 * escala);
        int x, y;
        if (_ancora is null)
        {
            // Por atalho: o canto perto do relógio.
            x = work.Right - w - m;
            y = work.Bottom - h - m;
        }
        else if (work.Top > tela.Top)
        {
            x = Prender(ponto.X - w / 2, work.Left + m, work.Right - w - m);
            y = work.Top + m;
        }
        else if (work.Left > tela.Left)
        {
            x = work.Left + m;
            y = Prender(ponto.Y - h / 2, work.Top + m, work.Bottom - h - m);
        }
        else if (work.Right < tela.Right)
        {
            x = work.Right - w - m;
            y = Prender(ponto.Y - h / 2, work.Top + m, work.Bottom - h - m);
        }
        else
        {
            x = Prender(ponto.X - w / 2, work.Left + m, work.Right - w - m);
            y = work.Bottom - h - m;
        }
        SetWindowPos(hwnd, HwndTopmost, x, y, 0, 0, SwpNoSize | SwpNoActivate);
    }

    static int Prender(int v, int min, int max) => max < min ? min : Math.Clamp(v, min, max);

    /// <summary>Cantos arredondados e borda discreta do Windows 11 (no 10, nada muda).</summary>
    void Cantos()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int redondo = 2;
        DwmSetWindowAttribute(hwnd, 33, ref redondo, sizeof(int));
        int borda = 0x00332D2A; // COLORREF (BGR) de #2A2D33
        DwmSetWindowAttribute(hwnd, 34, ref borda, sizeof(int));
        int escuro = 1;
        DwmSetWindowAttribute(hwnd, 20, ref escuro, sizeof(int));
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
