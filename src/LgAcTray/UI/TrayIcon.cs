// O ícone da bandeja: clique esquerdo abre o painel; o direito abre o menu rápido (ligar e
// desligar cada aparelho, cenas, temperatura). A dica mostra o estado de cada um, e o ícone muda:
// azul com algum ligado, só o floco com todos desligados, ponto âmbar quando algo precisa de atenção.

using System.Drawing;
using System.Windows.Forms;
using LgAcTray.Services;
using LgAcTray.ThinQ;

namespace LgAcTray.UI;

public sealed class TrayIcon : IDisposable
{
    readonly NotifyIcon _icone;
    readonly AcService _svc;
    readonly Action<bool> _abrirPainel;
    readonly Action _sair;
    Icon? _atual;
    (IconeEstado, bool, int)? _desenhado;

    public TrayIcon(AcService svc, Action<bool> abrirPainel, Action alternarPainel, Action sair)
    {
        _svc = svc;
        _abrirPainel = abrirPainel;
        _sair = sair;
        var menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true };
        menu.Opening += (_, e) =>
        {
            MontarMenu(menu);
            // Um menu vazio chega aqui já cancelado: montado agora, ele abre.
            e.Cancel = false;
        };
        _icone = new NotifyIcon { ContextMenuStrip = menu, Text = "Ar-condicionado" };
        _icone.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) alternarPainel();
        };
        _icone.BalloonTipClicked += (_, _) => _abrirPainel(false);
        _svc.Mudou += Atualizar;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, _) => Atualizar();
        Atualizar();
        _icone.Visible = true;
    }

    /// <summary>A dica e o ícone a partir do estado guardado.</summary>
    public void Atualizar()
    {
        _icone.Text = _svc.Dica();
        var u = _svc.Unidades;
        var estado =
            !_svc.TemToken || (_svc.ErroGeral is not null && u.Count == 0) || u.Any(x => x.Estado?.Erro == true || (x.Estado is null && x.Erro is not null)) ? IconeEstado.Atencao
            : u.Any(x => x.Estado?.Ligado == true) ? IconeEstado.Ligado
            : IconeEstado.Desligado;
        var clara = IconRenderer.BarraClara();
        var px = SystemInformation.SmallIconSize.Width;
        if (_desenhado == (estado, clara, px)) return;
        _desenhado = (estado, clara, px);
        var novo = IconRenderer.Icone(px, estado, clara);
        _icone.Icon = novo;
        _atual?.Dispose();
        _atual = novo;
    }

    /// <summary>Um aviso do Windows (resultado de um atalho, falha de um comando do menu).</summary>
    public void Avisar(string texto, bool ok)
    {
        if (string.IsNullOrWhiteSpace(texto)) return;
        _icone.ShowBalloonTip(4000, ok ? "Ar-condicionado" : "Ar-condicionado — não deu certo", texto, ok ? ToolTipIcon.None : ToolTipIcon.Warning);
    }

    // ── O menu ──────────────────────────────────────────────────────────────

    void MontarMenu(ContextMenuStrip menu)
    {
        menu.Items.Clear();
        menu.Renderer = IconRenderer.BarraClara() ? new ToolStripProfessionalRenderer() : new MenuEscuro();
        var u = _svc.Unidades;
        // Os submenus abrem para dentro da tela: com a escala do Windows, o Forms erra o espaço que
        // sobra na borda e, sozinho, abriria o submenu fora da tela.
        var tela = Screen.FromPoint(Control.MousePosition).Bounds;
        var lado = Control.MousePosition.X > tela.Left + tela.Width / 2 ? ToolStripDropDownDirection.Left : ToolStripDropDownDirection.Right;

        if (!_svc.TemToken)
        {
            menu.Items.Add(Item("Configurar o token da LG…", () => _abrirPainel(true), negrito: true));
            menu.Items.Add(new ToolStripSeparator());
        }
        else if (u.Count == 0)
        {
            menu.Items.Add(new ToolStripMenuItem(_svc.Lendo ? "Conectando…" : _svc.ErroGeral ?? "Nenhum ar-condicionado") { Enabled = false });
            menu.Items.Add(new ToolStripSeparator());
        }

        foreach (var un in u)
        {
            var e = un.Estado;
            var titulo = e is null ? $"{un.Aparelho.Nome} — sem resposta"
                : e.Ligado ? $"{un.Aparelho.Nome} — ligado, {Ar.Graus(e.Alvo)}"
                : $"{un.Aparelho.Nome} — desligado";
            var sub = new ToolStripMenuItem(titulo) { DropDownDirection = lado };
            var id = un.Aparelho.Id;
            if (e is not null)
            {
                sub.DropDownItems.Add(Item(e.Ligado ? "Desligar" : "Ligar", () => Executar(e.Ligado ? Acao.Desligar : Acao.Ligar, id), negrito: true));
                sub.DropDownItems.Add(new ToolStripSeparator());
                var ativa = Ar.CenaAtiva(e);
                foreach (var (c, a) in new[] { (Cena.Dormir, Acao.Dormir), (Cena.Gelar, Acao.Gelar), (Cena.Eco, Acao.Eco) })
                {
                    var it = Item($"{Ar.CenaPt(c)}  ({Ar.CenaDica(c)})", () => Executar(a, id));
                    it.Checked = ativa == c;
                    sub.DropDownItems.Add(it);
                }
                sub.DropDownItems.Add(new ToolStripSeparator());
                var temp = new ToolStripMenuItem("Temperatura") { Enabled = e.Ligado, DropDownDirection = lado };
                for (var t = 18; t <= 28; t++)
                {
                    var graus = (double)t;
                    var it = Item($"{t} °C", () => Temperatura(id, graus));
                    it.Checked = e.Alvo == graus;
                    temp.DropDownItems.Add(it);
                }
                sub.DropDownItems.Add(temp);
            }
            else
            {
                sub.DropDownItems.Add(new ToolStripMenuItem(un.Erro ?? "Sem resposta") { Enabled = false });
            }
            menu.Items.Add(sub);
        }

        if (u.Count > 1)
        {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Item("Ligar todos", () => Executar(Acao.Ligar, null)));
            menu.Items.Add(Item("Desligar todos", () => Executar(Acao.Desligar, null)));
        }
        if (u.Count > 0) menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Abrir o painel", () => _abrirPainel(false)));
        menu.Items.Add(Item("Atualizar", () => _ = _svc.AtualizarAsync(listaNova: true)));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Configurações…", () => _abrirPainel(true)));
        var auto = Item("Iniciar com o Windows", () =>
        {
            try { AutoStart.Ligado = !AutoStart.Ligado; }
            catch (Exception ex) { Log.Erro("autostart", ex); }
        });
        auto.Checked = AutoStart.Ligado;
        menu.Items.Add(auto);
        menu.Items.Add(Item("Sair", _sair));
    }

    async void Executar(Acao acao, string? id)
    {
        var (texto, ok) = await _svc.ExecutarAsync(acao, id);
        if (!ok) Avisar(texto, ok: false);
    }

    async void Temperatura(string id, double graus)
    {
        try
        {
            await _svc.AplicarAsync(id, new Mudanca { Temperatura = graus });
        }
        catch (ArException e)
        {
            Avisar(e.Message, ok: false);
        }
    }

    static ToolStripMenuItem Item(string texto, Action acao, bool negrito = false)
    {
        var it = new ToolStripMenuItem(texto);
        if (negrito) it.Font = new Font(it.Font, FontStyle.Bold);
        it.Click += (_, _) => acao();
        return it;
    }

    public void Dispose()
    {
        _svc.Mudou -= Atualizar;
        _icone.Visible = false;
        _icone.Dispose();
        _atual?.Dispose();
    }

    /// <summary>O menu nas cores do painel quando o Windows está no tema escuro.</summary>
    sealed class MenuEscuro : ToolStripProfessionalRenderer
    {
        public MenuEscuro() : base(new Cores()) => RoundedEdges = false;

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

    sealed class Cores : ProfessionalColorTable
    {
        static readonly Color Fundo = Color.FromArgb(0x1B, 0x1D, 0x21);
        static readonly Color Realce = Color.FromArgb(0x2A, 0x2D, 0x33);
        static readonly Color Linha = Color.FromArgb(0x33, 0x36, 0x3C);
        public override Color ToolStripDropDownBackground => Fundo;
        public override Color ImageMarginGradientBegin => Fundo;
        public override Color ImageMarginGradientMiddle => Fundo;
        public override Color ImageMarginGradientEnd => Fundo;
        public override Color MenuBorder => Linha;
        public override Color MenuItemBorder => Realce;
        public override Color MenuItemSelected => Realce;
        public override Color MenuItemSelectedGradientBegin => Realce;
        public override Color MenuItemSelectedGradientEnd => Realce;
        public override Color SeparatorDark => Linha;
        public override Color SeparatorLight => Fundo;
        public override Color CheckBackground => Fundo;
        public override Color CheckSelectedBackground => Realce;
        public override Color CheckPressedBackground => Realce;
    }
}
