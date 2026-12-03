// O cartão de um aparelho: ligar, temperatura, modo, vento, aleta, luz do visor, desligar sozinho
// e cenas, cada função na sua cor. Uma mudança aparece na hora na tela, vai ao aparelho em etapas
// (AcService → ThinQClient) e volta ao que o aparelho disse se ele recusar. As réguas mandam 600 ms
// depois do último movimento.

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
    static readonly TimeSpan EnviarApos = TimeSpan.FromMilliseconds(600);

    readonly AcService _svc;
    Unidade _u;
    Estado? _mostrado;
    Estado? _confirmado;
    Mudanca? _pendente;
    bool _enviando;
    double? _rascunhoTemp;
    int? _rascunhoTimer;
    string _nota = "";
    bool _notaErro;
    bool _desenhando;
    readonly DispatcherTimer _envio;
    Action? _aoEnviar;

    // Peças
    readonly ToggleButton _power;
    readonly TextBlock _nome, _estado, _sub, _ambiente, _grande, _timerTexto, _status, _dica, _banner, _falhaTexto;
    readonly Button _menos, _mais;
    readonly Slider _temp, _timer;
    readonly Dictionary<Modo, ToggleButton> _modos = [];
    readonly Dictionary<Vento, ToggleButton> _ventos = [];
    readonly Dictionary<Cena, ToggleButton> _cenas = [];
    readonly ToggleButton _aleta, _luz;
    readonly TextBlock _aletaSub, _luzSub;
    readonly WrapPanel _chips;
    readonly StackPanel _controles;
    readonly FrameworkElement _cenasSec, _falha;
    readonly Border _bannerBox;

    public string Id => _u.Aparelho.Id;

    public UnitCard(Unidade u, AcService svc)
    {
        _u = u;
        _svc = svc;
        _mostrado = _confirmado = u.Estado;
        _envio = new DispatcherTimer { Interval = EnviarApos };
        _envio.Tick += (_, _) =>
        {
            _envio.Stop();
            var f = _aoEnviar;
            _aoEnviar = null;
            f?.Invoke();
        };

        Background = Ui.Recurso("Card");
        BorderBrush = Ui.Recurso("Line");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(16);
        Padding = new Thickness(16);
        Width = 392;
        VerticalAlignment = VerticalAlignment.Top;
        TextElement.SetForeground(this, Ui.Recurso("Ink"));

        // ── Cabeçalho ──────────────────────────────────────────────────────
        _power = new ToggleButton { Style = Ui.Estilo("Power"), Content = Ui.Icone(Icones.Power, 24, 2) };
        _power.Click += (_, _) =>
        {
            var ligado = _mostrado?.Ligado == true;
            _power.IsChecked = ligado;
            Enviar(new Mudanca { Ligar = !ligado });
        };
        _nome = Ui.Texto("", 15, FontWeights.SemiBold);
        _nome.TextTrimming = TextTrimming.CharacterEllipsis;
        _estado = Ui.Texto("", 12, FontWeights.SemiBold);
        _sub = Ui.Texto("", 11, cor: Ui.Recurso("Dim"));
        _sub.TextWrapping = TextWrapping.Wrap;
        var id = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        id.Children.Add(_nome);
        id.Children.Add(_estado);
        id.Children.Add(_sub);
        var cab = new DockPanel();
        DockPanel.SetDock(_power, Dock.Left);
        cab.Children.Add(_power);
        cab.Children.Add(id);

        _banner = Ui.Texto("", 12, cor: Ui.Recurso("RedText"));
        _banner.TextWrapping = TextWrapping.Wrap;
        _bannerBox = new Border { Child = _banner, Background = new SolidColorBrush(Color.FromArgb(0x22, 0xF4, 0x50, 0x5E)), CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 12, 0, 0) };

        // ── Temperatura ────────────────────────────────────────────────────
        _ambiente = Ui.Texto("", 11, cor: Ui.Recurso("Dim"));
        _grande = new TextBlock { FontSize = 34, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _menos = new Button { Style = Ui.Estilo("RoundIconButton"), Content = Ui.Icone(Icones.Minus, 18, 2), ToolTip = "Diminuir a temperatura" };
        _mais = new Button { Style = Ui.Estilo("RoundIconButton"), Content = Ui.Icone(Icones.Plus, 18, 2), ToolTip = "Aumentar a temperatura" };
        _menos.Click += (_, _) => FilaTemp(Ar.Prender(TempAgora() - Ar.PassoC));
        _mais.Click += (_, _) => FilaTemp(Ar.Prender(TempAgora() + Ar.PassoC));
        var dial = new Grid { Margin = new Thickness(0, 4, 0, 2) };
        dial.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dial.ColumnDefinitions.Add(new ColumnDefinition());
        dial.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_grande, 1);
        Grid.SetColumn(_mais, 2);
        dial.Children.Add(_menos);
        dial.Children.Add(_grande);
        dial.Children.Add(_mais);
        _temp = new Slider { Style = Ui.Estilo("ColorSlider"), Minimum = Ar.MinC, Maximum = Ar.MaxC, TickFrequency = Ar.PassoC, SmallChange = Ar.PassoC, LargeChange = 1, Tag = ArCores.Temperatura };
        System.Windows.Automation.AutomationProperties.SetName(_temp, "Temperatura desejada");
        _temp.ValueChanged += (_, e) =>
        {
            if (_desenhando) return;
            FilaTemp(e.NewValue);
        };
        var tempSec = Secao("Temperatura desejada", ArCores.Temperatura, Icones.Thermometer, _ambiente, dial, _temp);

        // ── Modo ───────────────────────────────────────────────────────────
        var modos = new UniformGrid { Rows = 1, Margin = new Thickness(-3, 0, -3, 0) };
        foreach (var (m, ic, cor) in new[] { (Modo.Cool, Icones.Cool, ArCores.Cool), (Modo.Dry, Icones.Dry, ArCores.Dry), (Modo.Fan, Icones.Fan, ArCores.Fan) })
        {
            var b = new ToggleButton { Style = Ui.Estilo("Seg"), Tag = cor, Content = Ui.IconeTexto(ic, Ar.ModoPt(m)), Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(3, 0, 3, 0) };
            b.Click += (_, _) =>
            {
                b.IsChecked = _mostrado?.Modo == m;
                if (_mostrado?.Modo != m) Enviar(new Mudanca { Modo = m });
            };
            _modos[m] = b;
            modos.Children.Add(b);
        }
        var modoSec = Secao("Modo", ArCores.Cool, Icones.Cool, null, modos);

        // ── Vento ──────────────────────────────────────────────────────────
        var ventos = new UniformGrid { Rows = 1, Margin = new Thickness(-3, 0, -3, 0) };
        foreach (var v in new[] { Vento.Low, Vento.Mid, Vento.High, Vento.Auto })
        {
            var b = new ToggleButton { Style = Ui.Estilo("Seg"), Tag = ArCores.Vento, Content = Ar.VentoPt(v), Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(3, 0, 3, 0) };
            b.Click += (_, _) =>
            {
                b.IsChecked = _mostrado?.Vento == v;
                if (_mostrado?.Vento != v) Enviar(new Mudanca { Vento = v });
            };
            _ventos[v] = b;
            ventos.Children.Add(b);
        }
        var ventoSec = Secao("Velocidade do vento", ArCores.Vento, Icones.Fan, null, ventos);

        // ── Aleta e luz do visor ───────────────────────────────────────────
        (_aleta, _aletaSub) = Bloco("Aleta", ArCores.Aleta, Icones.Swing);
        _aleta.Click += (_, _) =>
        {
            _aleta.IsChecked = _mostrado?.Aleta == true;
            Enviar(new Mudanca { Aleta = !(_mostrado?.Aleta ?? false) });
        };
        (_luz, _luzSub) = Bloco("Luz do visor", ArCores.Luz, Icones.Display);
        _luz.Click += (_, _) =>
        {
            _luz.IsChecked = _mostrado?.Luz != false;
            Enviar(new Mudanca { Luz = !(_mostrado?.Luz ?? true) });
        };
        _aleta.Margin = new Thickness(3, 0, 3, 0);
        _luz.Margin = new Thickness(3, 0, 3, 0);
        var blocos = new UniformGrid { Rows = 1, Margin = new Thickness(-3, 16, -3, 0) };
        blocos.Children.Add(_aleta);
        blocos.Children.Add(_luz);

        // ── Desligar sozinho ───────────────────────────────────────────────
        _chips = new WrapPanel();
        _timerTexto = Ui.Texto("", 11, cor: Ui.Recurso("Dim"));
        _timer = new Slider { Style = Ui.Estilo("ColorSlider"), Minimum = 0, Maximum = Ar.MaxTimerMin, TickFrequency = 10, SmallChange = 10, LargeChange = 60, Tag = ArCores.Timer };
        System.Windows.Automation.AutomationProperties.SetName(_timer, "Outro tempo para desligar sozinho");
        _timer.ValueChanged += (_, e) =>
        {
            if (_desenhando) return;
            _rascunhoTimer = (int)e.NewValue;
            _timerTexto.Text = TempoTexto(_rascunhoTimer.Value);
            Depois(() =>
            {
                var n = _rascunhoTimer;
                _rascunhoTimer = null;
                if (n is { } m) Enviar(new Mudanca { DesligarEm = m });
            });
        };
        var outro = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
        DockPanel.SetDock(_timerTexto, Dock.Right);
        outro.Children.Add(_timerTexto);
        outro.Children.Add(Ui.Texto("Outro tempo", 11, cor: Ui.Recurso("Dim")));
        var timerSec = Secao("Desligar sozinho", ArCores.Timer, Icones.Timer, null, _chips, outro, _timer);

        _controles = new StackPanel();
        _controles.Children.Add(tempSec);
        _controles.Children.Add(modoSec);
        _controles.Children.Add(ventoSec);
        _controles.Children.Add(blocos);
        _controles.Children.Add(timerSec);

        // ── Cenas ──────────────────────────────────────────────────────────
        var cenas = new WrapPanel();
        foreach (var (c, ic) in new[] { (Cena.Dormir, Icones.Moon), (Cena.Gelar, Icones.Bolt), (Cena.Eco, Icones.Leaf) })
        {
            var b = new ToggleButton { Style = Ui.Estilo("Chip"), Tag = ArCores.Cool, Content = Ui.IconeTexto(ic, Ar.CenaPt(c), 14), ToolTip = Ar.CenaDica(c) };
            System.Windows.Automation.AutomationProperties.SetName(b, $"{Ar.CenaPt(c)}. {Ar.CenaDica(c)}");
            b.Click += (_, _) =>
            {
                b.IsChecked = _mostrado is { } e && Ar.CenaAtiva(e) == c;
                Enviar(Ar.DaCena(c));
            };
            _cenas[c] = b;
            cenas.Children.Add(b);
        }
        _cenasSec = Secao("Cenas", ArCores.Desligado, Icones.Bolt, null, cenas);

        _dica = Ui.Texto("Ligue o ar para ajustar.", 11, cor: Ui.Recurso("Dim"));
        _dica.Margin = new Thickness(0, 12, 0, 0);
        _status = Ui.Texto("", 11, cor: Ui.Recurso("Dim"));
        _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(0, 10, 0, 0);

        _falhaTexto = Ui.Texto("", 12, cor: Ui.Recurso("RedText"));
        _falhaTexto.TextWrapping = TextWrapping.Wrap;
        var tentar = new Button { Style = Ui.Estilo("Button"), Content = "Tentar de novo", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        tentar.Click += async (_, _) => await _svc.AtualizarAsync();
        var falha = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        falha.Children.Add(_falhaTexto);
        falha.Children.Add(tentar);
        _falha = falha;

        var raiz = new StackPanel();
        raiz.Children.Add(cab);
        raiz.Children.Add(_bannerBox);
        raiz.Children.Add(_controles);
        raiz.Children.Add(_dica);
        raiz.Children.Add(_cenasSec);
        raiz.Children.Add(_falha);
        raiz.Children.Add(_status);
        Child = raiz;

        Desenhar();
    }

    // ── O que vem do serviço ────────────────────────────────────────────────

    /// <summary>Uma leitura nova. Uma mudança a caminho mantém o que a tela mostra.</summary>
    public void Atualizar(Unidade u)
    {
        _u = u;
        if (!_enviando && _pendente is null)
        {
            _mostrado = _confirmado = u.Estado;
            if (!_notaErro) _nota = "";
        }
        Desenhar();
    }

    // ── Mudar ──────────────────────────────────────────────────────────────

    void Enviar(Mudanca c)
    {
        if (_mostrado is not null) _mostrado = Ar.Aplicar(_mostrado, c);
        _pendente = _pendente is null ? c : _pendente.Com(c);
        _nota = "Aplicando…";
        _notaErro = false;
        Desenhar();
        _ = Bombear();
    }

    async Task Bombear()
    {
        if (_enviando || _pendente is null) return;
        var c = _pendente;
        _pendente = null;
        _enviando = true;
        Desenhar();
        try
        {
            var dito = await _svc.AplicarAsync(Id, c);
            _confirmado = dito;
            if (_pendente is null) _mostrado = dito;
            _nota = "";
            _notaErro = false;
        }
        catch (ArException e)
        {
            _pendente = null;
            _mostrado = _confirmado;
            _nota = e.Message;
            _notaErro = true;
        }
        catch (Exception e)
        {
            Log.Erro("cartão", e);
            _pendente = null;
            _mostrado = _confirmado;
            _nota = "O pedido ao ar-condicionado falhou. Tente de novo.";
            _notaErro = true;
        }
        finally
        {
            _enviando = false;
        }
        Desenhar();
        if (_pendente is not null) _ = Bombear();
    }

    double TempAgora() => _rascunhoTemp ?? _mostrado?.Alvo ?? 24;

    void FilaTemp(double v)
    {
        _rascunhoTemp = Ar.Prender(v);
        _desenhando = true;
        _temp.Value = _rascunhoTemp.Value;
        _desenhando = false;
        _grande.Text = Ar.Graus(_rascunhoTemp);
        Depois(() =>
        {
            var t = _rascunhoTemp;
            _rascunhoTemp = null;
            if (t is { } x && x != _mostrado?.Alvo) Enviar(new Mudanca { Temperatura = x });
            else Desenhar();
        });
    }

    void Depois(Action f)
    {
        _aoEnviar = f;
        _envio.Stop();
        _envio.Start();
    }

    static string TempoTexto(int min) => min == 0 ? "Não" : Ar.Duracao(min);

    // ── Desenhar ───────────────────────────────────────────────────────────

    void Desenhar()
    {
        _desenhando = true;
        try
        {
            var e = _mostrado;
            var on = e?.Ligado == true;
            var ocupado = _enviando || _pendente is not null;

            _nome.Text = _u.Aparelho.Nome;
            _power.IsChecked = on;
            _power.IsEnabled = e is not null;
            var acao = on ? $"Desligar {_u.Aparelho.Nome}" : $"Ligar {_u.Aparelho.Nome}";
            _power.ToolTip = acao;
            System.Windows.Automation.AutomationProperties.SetName(_power, acao);
            _estado.Text = e is null ? "—" : on ? "Ligado" : "Desligado";
            _estado.Foreground = on ? ArCores.Power : Ui.Recurso("Dim");
            _sub.Text = e is null ? "" : on ? Ar.Fazendo(e) : e.DesligaEm is { } n ? $"desliga em {Ar.Duracao(n)}" : "";
            _sub.Visibility = _sub.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _ambiente.Text = e?.Atual is not null ? $"Ambiente {Ar.Graus(e.Atual)}" : "";

            _bannerBox.Visibility = e?.Erro == true ? Visibility.Visible : Visibility.Collapsed;
            _banner.Text = "O aparelho avisou de uma falha. Veja no app ThinQ.";

            _falha.Visibility = e is null ? Visibility.Visible : Visibility.Collapsed;
            _falhaTexto.Text = _u.Erro ?? "Não consegui ler este ar-condicionado.";
            _controles.Visibility = e is null ? Visibility.Collapsed : Visibility.Visible;
            _cenasSec.Visibility = e is null ? Visibility.Collapsed : Visibility.Visible;
            _dica.Visibility = e is not null && !on ? Visibility.Visible : Visibility.Collapsed;
            _controles.Opacity = on ? 1 : 0.55;

            // Temperatura
            var t = _rascunhoTemp ?? e?.Alvo;
            _grande.Text = Ar.Graus(t);
            _grande.Foreground = on ? ArCores.Temperatura : Ui.Recurso("Dim");
            _temp.Value = t ?? 24;
            foreach (var c in new UIElement[] { _menos, _mais, _temp }) c.IsEnabled = on;

            // Modo e vento
            foreach (var (m, b) in _modos)
            {
                b.IsChecked = e?.Modo == m;
                b.IsEnabled = on;
            }
            foreach (var (v, b) in _ventos)
            {
                b.IsChecked = e?.Vento == v;
                b.IsEnabled = on;
            }

            // Aleta e luz
            _aleta.IsChecked = e?.Aleta == true;
            _aletaSub.Text = e?.Aleta == true ? "Sobe e desce" : "Parada";
            _aleta.IsEnabled = on;
            _luz.IsChecked = e?.Luz != false;
            _luzSub.Text = e?.Luz == false ? "Apagada" : "Acesa";
            _luz.IsEnabled = on;

            // Desligar sozinho
            var atual = _rascunhoTimer ?? e?.DesligaEm ?? 0;
            _chips.Children.Clear();
            var opcoes = Ar.TimersMin.ToList();
            if (atual > 0 && !opcoes.Contains(atual)) opcoes.Add(atual);
            foreach (var min in opcoes)
            {
                var rotulo = min == 0 ? "Não" : Ar.TimersMin.Contains(min) ? Ar.Duracao(min) : $"faltam {Ar.Duracao(min)}";
                var b = new ToggleButton { Style = Ui.Estilo("Chip"), Tag = ArCores.Timer, Content = rotulo, IsChecked = min == atual, IsEnabled = on };
                var m = min;
                b.Click += (_, _) =>
                {
                    b.IsChecked = m == atual;
                    _rascunhoTimer = null;
                    if (m != atual) Enviar(new Mudanca { DesligarEm = m });
                };
                _chips.Children.Add(b);
            }
            _timer.Value = atual;
            _timer.IsEnabled = on;
            _timerTexto.Text = TempoTexto(atual);

            // Cenas
            var ativa = e is null ? null : Ar.CenaAtiva(e);
            foreach (var (c, b) in _cenas)
            {
                b.IsChecked = c == ativa;
                b.IsEnabled = !_enviando;
            }

            _status.Text = _nota;
            _status.Foreground = _notaErro ? Ui.Recurso("RedText") : Ui.Recurso("Dim");
            _status.Visibility = _nota.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Opacity = ocupado ? 0.92 : 1;
        }
        finally
        {
            _desenhando = false;
        }
    }

    // ── Peças ──────────────────────────────────────────────────────────────

    /// <summary>Um bloco de controles com o rótulo na cor da função (e algo à direita, opcional).</summary>
    static FrameworkElement Secao(string rotulo, Brush cor, string icone, FrameworkElement? direita, params FrameworkElement[] corpo)
    {
        var cab = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        if (direita is not null)
        {
            DockPanel.SetDock(direita, Dock.Right);
            cab.Children.Add(direita);
        }
        var r = Ui.IconeTexto(icone, rotulo, 14);
        TextElement.SetForeground(r, cor);
        TextElement.SetFontSize(r, 11);
        TextElement.SetFontWeight(r, FontWeights.SemiBold);
        cab.Children.Add(r);
        var p = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
        p.Children.Add(cab);
        foreach (var c in corpo) p.Children.Add(c);
        return p;
    }

    /// <summary>Um bloco liga/desliga (aleta, luz), com o estado em palavras.</summary>
    static (ToggleButton, TextBlock) Bloco(string nome, Brush cor, string icone)
    {
        var sub = Ui.Texto("", 11, cor: Ui.Recurso("Dim"));
        var texto = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        texto.Children.Add(Ui.Texto(nome, 12, FontWeights.SemiBold));
        texto.Children.Add(sub);
        var conteudo = new StackPanel { Orientation = Orientation.Horizontal };
        conteudo.Children.Add(Ui.Icone(icone, 20));
        conteudo.Children.Add(texto);
        var b = new ToggleButton { Style = Ui.Estilo("Tile"), Tag = cor, Content = conteudo };
        System.Windows.Automation.AutomationProperties.SetName(b, nome);
        return (b, sub);
    }
}
