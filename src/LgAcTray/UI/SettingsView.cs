// As configurações dentro do painel: o token da LG (testado antes de salvar), a região da conta,
// iniciar com o Windows e os atalhos de teclado (gravados apertando a combinação).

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
    readonly Func<List<Atalho>, List<string>> _registrar;

    readonly TextBlock _tokenEstado, _tokenResultado, _atalhosResultado;
    readonly PasswordBox _token;
    readonly Button _salvarToken, _removerToken;
    readonly ComboBox _regiao;
    readonly TextBox _pais;
    readonly CheckBox _autostart;
    readonly StackPanel _linhas;
    List<Atalho> _rascunho = [];
    bool _carregando;

    /// <summary>Um campo de atalho está esperando as teclas (o Esc é dele, não do painel).</summary>
    public bool CapturandoTecla { get; private set; }

    static readonly (string Url, string Nome)[] Regioes =
    [
        ("https://api-aic.lgthinq.com", "Américas (AIC)"),
        ("https://api-eic.lgthinq.com", "Europa, Oriente Médio e África (EIC)"),
        ("https://api-kic.lgthinq.com", "Ásia e Pacífico (KIC)"),
    ];

    static readonly (Acao Acao, string Nome)[] Acoes =
    [
        (Acao.Painel, "Abrir o painel"),
        (Acao.Alternar, "Ligar / desligar"),
        (Acao.Ligar, "Ligar"),
        (Acao.Desligar, "Desligar"),
        (Acao.Dormir, "Cena Dormir"),
        (Acao.Gelar, "Cena Gelar rápido"),
        (Acao.Eco, "Cena Econômico"),
        (Acao.Mais, "Aumentar 1 °C"),
        (Acao.Menos, "Diminuir 1 °C"),
    ];

    public SettingsView(AcService svc, AppConfig config, Func<List<Atalho>, List<string>> registrar)
    {
        _svc = svc;
        _config = config;
        _registrar = registrar;
        Width = 420;
        HorizontalAlignment = HorizontalAlignment.Left;
        TextElement.SetFontSize(this, 12);

        var raiz = new StackPanel();

        // ── Token ──────────────────────────────────────────────────────────
        raiz.Children.Add(Titulo("Token da LG ThinQ"));
        _tokenEstado = Ui.Texto("", 12, FontWeights.SemiBold);
        raiz.Children.Add(_tokenEstado);
        var ajuda = Paragrafo("Crie um token pessoal (PAT) com a sua conta LG, com permissão para ver e controlar os aparelhos. Ele fica guardado no Gerenciador de Credenciais do Windows, nunca em arquivo.");
        raiz.Children.Add(ajuda);
        var link = new Button { Style = Ui.Estilo("LinkButton"), Content = "Abrir connect-pat.lgthinq.com", Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        link.Click += (_, _) => Abrir("https://connect-pat.lgthinq.com");
        raiz.Children.Add(link);

        _token = new PasswordBox { Margin = new Thickness(0, 10, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(_token, "Token da LG ThinQ");
        _token.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter) await SalvarToken();
        };
        raiz.Children.Add(_token);
        _salvarToken = new Button { Style = Ui.Estilo("PrimaryButton"), Content = "Testar e salvar", Margin = new Thickness(0, 0, 8, 0) };
        _salvarToken.Click += async (_, _) => await SalvarToken();
        _removerToken = new Button { Style = Ui.Estilo("Button"), Content = "Remover token" };
        _removerToken.Click += async (_, _) =>
        {
            await _svc.SalvarTokenAsync(null);
            _tokenResultado!.Text = "Token removido.";
            _tokenResultado.Foreground = Ui.Recurso("Dim");
            Carregar();
        };
        var botoes = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        botoes.Children.Add(_salvarToken);
        botoes.Children.Add(_removerToken);
        raiz.Children.Add(botoes);
        _tokenResultado = Paragrafo("");
        raiz.Children.Add(_tokenResultado);

        // ── Conta ──────────────────────────────────────────────────────────
        raiz.Children.Add(Titulo("Região da conta"));
        var conta = new Grid();
        conta.ColumnDefinitions.Add(new ColumnDefinition());
        conta.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        _regiao = new ComboBox { Margin = new Thickness(0, 0, 8, 0) };
        foreach (var (_, nome) in Regioes) _regiao.Items.Add(nome);
        System.Windows.Automation.AutomationProperties.SetName(_regiao, "Região da conta");
        _pais = new TextBox { MaxLength = 2, CharacterCasing = CharacterCasing.Upper, ToolTip = "País da conta (duas letras, ex.: BR)" };
        System.Windows.Automation.AutomationProperties.SetName(_pais, "País da conta");
        Grid.SetColumn(_pais, 1);
        conta.Children.Add(_regiao);
        conta.Children.Add(_pais);
        raiz.Children.Add(conta);
        raiz.Children.Add(Paragrafo("Brasil: Américas e BR. Mude só se a sua conta LG for de outro país."));
        _regiao.SelectionChanged += (_, _) => SalvarConta();
        _pais.LostFocus += (_, _) => SalvarConta();

        // ── Geral ──────────────────────────────────────────────────────────
        raiz.Children.Add(Titulo("Geral"));
        _autostart = new CheckBox { Style = Ui.Estilo("Switch"), Content = "Iniciar com o Windows" };
        _autostart.Click += (_, _) =>
        {
            try { AutoStart.Ligado = _autostart.IsChecked == true; }
            catch (Exception e) { Log.Erro("autostart", e); }
            _autostart.IsChecked = AutoStart.Ligado;
        };
        raiz.Children.Add(_autostart);

        // ── Atalhos ────────────────────────────────────────────────────────
        raiz.Children.Add(Titulo("Atalhos de teclado"));
        raiz.Children.Add(Paragrafo("Clique no campo e aperte a combinação (com Ctrl, Alt, Shift ou Win). Funcionam com qualquer janela em foco. Aparelho vazio = todos."));
        _linhas = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        raiz.Children.Add(_linhas);
        var adicionar = new Button { Style = Ui.Estilo("Button"), Content = Ui.IconeTexto(Icones.Plus, "Adicionar atalho", 14), Margin = new Thickness(0, 0, 8, 0) };
        adicionar.Click += (_, _) =>
        {
            _rascunho.Add(new Atalho { Acao = Acao.Alternar });
            DesenharAtalhos();
        };
        var salvarAtalhos = new Button { Style = Ui.Estilo("PrimaryButton"), Content = "Salvar atalhos" };
        salvarAtalhos.Click += (_, _) => SalvarAtalhos();
        var b2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        b2.Children.Add(adicionar);
        b2.Children.Add(salvarAtalhos);
        raiz.Children.Add(b2);
        _atalhosResultado = Paragrafo("");
        raiz.Children.Add(_atalhosResultado);

        // ── Rodapé ─────────────────────────────────────────────────────────
        var pasta = new Button { Style = Ui.Estilo("LinkButton"), Content = "Abrir a pasta das configurações e do log", Margin = new Thickness(0, 18, 0, 4), HorizontalAlignment = HorizontalAlignment.Left };
        pasta.Click += (_, _) =>
        {
            System.IO.Directory.CreateDirectory(AppConfig.Pasta);
            Abrir(AppConfig.Pasta);
        };
        raiz.Children.Add(pasta);

        Content = raiz;
    }

    /// <summary>Lê de novo o que está salvo (cada vez que a tela abre).</summary>
    public void Carregar()
    {
        _carregando = true;
        var tem = _svc.TemToken;
        _tokenEstado.Text = tem ? "✓ Token salvo" : "Nenhum token salvo";
        _tokenEstado.Foreground = tem ? ArCores.Power : Ui.Recurso("RedText");
        _removerToken.Visibility = tem ? Visibility.Visible : Visibility.Collapsed;
        _token.Password = "";
        var i = Array.FindIndex(Regioes, r => r.Url == _config.BaseUrl);
        _regiao.SelectedIndex = i < 0 ? 0 : i;
        _pais.Text = _config.Pais;
        _autostart.IsChecked = AutoStart.Ligado;
        _rascunho = _config.Atalhos.Select(a => new Atalho { Teclas = a.Teclas, Acao = a.Acao, Aparelho = a.Aparelho }).ToList();
        _atalhosResultado.Text = "";
        DesenharAtalhos();
        _carregando = false;
    }

    async Task SalvarToken()
    {
        var t = _token.Password.Trim();
        if (t.Length == 0)
        {
            Resultado(_tokenResultado, "Cole o token no campo acima.", erro: true);
            return;
        }
        _salvarToken.IsEnabled = false;
        Resultado(_tokenResultado, "Testando com a LG…", erro: false);
        try
        {
            var achados = await _svc.TestarTokenAsync(t);
            await _svc.SalvarTokenAsync(t);
            Resultado(_tokenResultado, achados.Count switch
            {
                0 => "Token salvo, mas a conta não tem nenhum ar-condicionado.",
                1 => $"Token salvo. Achei: {achados[0].Nome}.",
                _ => $"Token salvo. Achei {achados.Count}: {string.Join(", ", achados.Select(a => a.Nome))}.",
            }, erro: false);
            Carregar();
        }
        catch (ArException e)
        {
            Resultado(_tokenResultado, $"Não salvei: {e.Message}", erro: true);
        }
        finally
        {
            _salvarToken.IsEnabled = true;
        }
    }

    void SalvarConta()
    {
        if (_carregando) return;
        var url = Regioes[Math.Max(0, _regiao.SelectedIndex)].Url;
        var pais = _pais.Text.Trim().ToUpperInvariant();
        if (pais.Length != 2) pais = _config.Pais;
        if (url == _config.BaseUrl && pais == _config.Pais) return;
        _config.BaseUrl = url;
        _config.Pais = pais;
        _pais.Text = pais;
        try { _config.Salvar(); }
        catch (Exception e) { Log.Erro("salvar config", e); }
        _ = _svc.SalvarTokenAsync(CredentialStore.Get());
    }

    // ── Atalhos ──────────────────────────────────────────────────────────────

    void DesenharAtalhos()
    {
        _linhas.Children.Clear();
        var aparelhos = _svc.Unidades.Select(u => u.Aparelho).ToList();
        foreach (var a in _rascunho)
        {
            var linha = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            linha.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            linha.ColumnDefinitions.Add(new ColumnDefinition());
            linha.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
            linha.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var teclas = new TextBox { Text = a.Teclas.Length > 0 ? HotKeys.Exibir(a.Teclas) : "", IsReadOnly = true, IsReadOnlyCaretVisible = false, Cursor = Cursors.Hand, ToolTip = "Clique e aperte a combinação", Margin = new Thickness(0, 0, 6, 0) };
            System.Windows.Automation.AutomationProperties.SetName(teclas, "Teclas do atalho");
            teclas.GotKeyboardFocus += (_, _) =>
            {
                CapturandoTecla = true;
                teclas.Text = "Aperte as teclas…";
                // Os atalhos ativos saem do ar enquanto grava: senão o Windows os pega antes do campo.
                _registrar([]);
            };
            teclas.LostKeyboardFocus += (_, _) =>
            {
                CapturandoTecla = false;
                _registrar(_config.Atalhos);
                teclas.Text = a.Teclas.Length > 0 ? HotKeys.Exibir(a.Teclas) : "";
            };
            teclas.PreviewKeyDown += (_, e) =>
            {
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key == Key.Tab) return;
                e.Handled = true;
                if (key == Key.Escape || key == Key.Back || key == Key.Delete)
                {
                    a.Teclas = key == Key.Escape ? a.Teclas : "";
                    Keyboard.ClearFocus();
                    return;
                }
                var texto = HotKeys.DeTeclas(Keyboard.Modifiers, key);
                if (texto is null) return;
                a.Teclas = texto;
                teclas.Text = HotKeys.Exibir(texto);
                _atalhosResultado.Text = "";
            };

            var acao = new ComboBox { Margin = new Thickness(0, 0, 6, 0) };
            foreach (var (_, nome) in Acoes) acao.Items.Add(nome);
            acao.SelectedIndex = Math.Max(0, Array.FindIndex(Acoes, x => x.Acao == a.Acao));
            System.Windows.Automation.AutomationProperties.SetName(acao, "O que o atalho faz");

            var aparelho = new ComboBox { Margin = new Thickness(0, 0, 6, 0) };
            aparelho.Items.Add("Todos");
            foreach (var ap in aparelhos) aparelho.Items.Add(ap.Nome);
            var idx = string.IsNullOrEmpty(a.Aparelho) ? 0 : aparelhos.FindIndex(x => x.Id == a.Aparelho || x.Nome == a.Aparelho) + 1;
            if (idx == 0 && !string.IsNullOrEmpty(a.Aparelho))
            {
                // Um aparelho que não está na lista agora (sem leitura ainda): mantém pelo nome.
                aparelho.Items.Add(a.Aparelho);
                idx = aparelho.Items.Count - 1;
            }
            aparelho.SelectedIndex = idx;
            System.Windows.Automation.AutomationProperties.SetName(aparelho, "Aparelho do atalho");
            aparelho.IsEnabled = a.Acao != Acao.Painel;
            acao.SelectionChanged += (_, _) =>
            {
                a.Acao = Acoes[acao.SelectedIndex].Acao;
                aparelho.IsEnabled = a.Acao != Acao.Painel;
            };
            aparelho.SelectionChanged += (_, _) =>
            {
                var i = aparelho.SelectedIndex;
                a.Aparelho = i <= 0 ? null : i <= aparelhos.Count ? aparelhos[i - 1].Id : (string)aparelho.Items[i];
            };

            var remover = new Button { Style = Ui.Estilo("IconButton"), Content = Ui.Icone(Icones.Trash, 15), ToolTip = "Remover atalho" };
            remover.Click += (_, _) =>
            {
                _rascunho.Remove(a);
                DesenharAtalhos();
            };

            Grid.SetColumn(acao, 1);
            Grid.SetColumn(aparelho, 2);
            Grid.SetColumn(remover, 3);
            linha.Children.Add(teclas);
            linha.Children.Add(acao);
            linha.Children.Add(aparelho);
            linha.Children.Add(remover);
            _linhas.Children.Add(linha);
        }
        if (_rascunho.Count == 0) _linhas.Children.Add(Ui.Texto("Nenhum atalho.", 12, cor: Ui.Recurso("Dim")));
    }

    void SalvarAtalhos()
    {
        var validos = _rascunho.Where(a => a.Teclas.Length > 0).ToList();
        var repetidos = validos.GroupBy(a => a.Teclas, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => HotKeys.Exibir(g.Key)).ToList();
        if (repetidos.Count > 0)
        {
            Resultado(_atalhosResultado, $"Combinação repetida: {string.Join(", ", repetidos)}.", erro: true);
            return;
        }
        var falhas = _registrar(validos);
        _config.Atalhos = validos;
        _rascunho = validos.Select(a => new Atalho { Teclas = a.Teclas, Acao = a.Acao, Aparelho = a.Aparelho }).ToList();
        try { _config.Salvar(); }
        catch (Exception e)
        {
            Log.Erro("salvar config", e);
            Resultado(_atalhosResultado, "Não consegui salvar o arquivo de configurações.", erro: true);
            return;
        }
        DesenharAtalhos();
        Resultado(_atalhosResultado, falhas.Count == 0 ? "Atalhos salvos." : string.Join("\n", falhas), erro: falhas.Count > 0);
    }

    // ── Peças ────────────────────────────────────────────────────────────────

    static TextBlock Titulo(string texto) =>
        new() { Text = texto, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 18, 0, 6) };

    static TextBlock Paragrafo(string texto) =>
        new() { Text = texto, FontSize = 11.5, Foreground = Ui.Recurso("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };

    static void Resultado(TextBlock t, string texto, bool erro)
    {
        t.Text = texto;
        t.Foreground = erro ? Ui.Recurso("RedText") : Ui.Recurso("Dim");
    }

    static void Abrir(string alvo)
    {
        try { Process.Start(new ProcessStartInfo(alvo) { UseShellExecute = true }); }
        catch (Exception e) { Log.Erro("abrir", e); }
    }
}
