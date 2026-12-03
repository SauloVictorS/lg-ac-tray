// O estado dos ares, lido da LG e guardado aqui: a bandeja, o painel e os atalhos leem e mudam por
// este serviço. Todos os métodos públicos são chamados na thread da interface (o evento Mudou
// também chega nela).

using System.Net.Http;
using LgAcTray.ThinQ;

namespace LgAcTray.Services;

public sealed class Unidade(Aparelho aparelho)
{
    public Aparelho Aparelho { get; } = aparelho;
    /// <summary>Nulo enquanto o aparelho não respondeu: Erro diz o porquê.</summary>
    public Estado? Estado { get; set; }
    public string? Erro { get; set; }
}

public sealed class AcService
{
    readonly AppConfig _config;
    ThinQClient _client;
    readonly Dictionary<string, SemaphoreSlim> _travas = [];
    List<Unidade> _unidades = [];
    DateTime _listaEm = DateTime.MinValue;
    Task? _lendo;
    CancellationTokenSource? _releitura;

    static readonly TimeSpan ListaVale = TimeSpan.FromMinutes(10);
    static readonly TimeSpan ReleituraApos = TimeSpan.FromSeconds(4);

    readonly HttpClient? _demo;

    /// <param name="demo">Usa a API de mentira (DemoApi): nada sai da máquina, nenhum token é lido.</param>
    public AcService(AppConfig config, bool demo = false)
    {
        _config = config;
        if (demo) _demo = new HttpClient(new DemoApi());
        _client = NovoCliente();
    }

    public bool Demo => _demo is not null;

    ThinQClient NovoCliente() => _demo is not null
        ? new(() => "demo", "demo", "https://demo.invalid", "BR", _demo)
        : new(() => CredentialStore.Get(), _config.ClientId, _config.BaseUrl, _config.Pais);

    public IReadOnlyList<Unidade> Unidades => _unidades;
    /// <summary>A falha da última leitura da lista (token, rede), ou nulo.</summary>
    public string? ErroGeral { get; private set; }
    public DateTime LidoEm { get; private set; } = DateTime.MinValue;
    public bool Lendo => _lendo is { IsCompleted: false };
    public bool TemToken => Demo || CredentialStore.Get() is not null;

    /// <summary>Algo mudou: a lista, um estado, uma falha.</summary>
    public event Action? Mudou;

    void Avisar() => Mudou?.Invoke();

    // ── Ler ──────────────────────────────────────────────────────────────────

    /// <summary>Lê a lista (se velha) e o estado de cada aparelho. Uma leitura por vez.</summary>
    public Task AtualizarAsync(bool listaNova = false)
    {
        if (Lendo) return _lendo!;
        _lendo = LerAsync(listaNova);
        Avisar();
        return _lendo;
    }

    async Task LerAsync(bool listaNova)
    {
        try
        {
            if (!TemToken)
            {
                _unidades = [];
                ErroGeral = "Salve o token do ThinQ nas configurações para começar.";
                return;
            }
            if (listaNova || _unidades.Count == 0 || DateTime.Now - _listaEm > ListaVale)
            {
                var lista = await _client.ListaAsync();
                _unidades = lista.Select(a => _unidades.FirstOrDefault(u => u.Aparelho.Id == a.Id) is { } velho && velho.Aparelho == a ? velho : new Unidade(a)).ToList();
                _listaEm = DateTime.Now;
            }
            ErroGeral = null;
            await Task.WhenAll(_unidades.Select(async u =>
            {
                try
                {
                    u.Estado = await _client.EstadoAsync(u.Aparelho);
                    u.Erro = null;
                }
                catch (ArException e)
                {
                    u.Estado = null;
                    u.Erro = e.Message;
                }
            }));
            LidoEm = DateTime.Now;
        }
        catch (ArException e)
        {
            ErroGeral = e.Message;
            Log.Erro("leitura", e);
        }
        catch (Exception e)
        {
            ErroGeral = "Algo deu errado ao ler os ares-condicionados.";
            Log.Erro("leitura", e);
        }
        finally
        {
            _lendo = null;
            Avisar();
        }
    }

    /// <summary>Lê de novo daqui a pouco: o aparelho demora a mostrar o que fez.</summary>
    void AgendarReleitura()
    {
        _releitura?.Cancel();
        var cts = _releitura = new CancellationTokenSource();
        _ = Task.Delay(ReleituraApos, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) _ = AtualizarAsync();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ── Mudar ────────────────────────────────────────────────────────────────

    SemaphoreSlim Trava(string id)
    {
        if (!_travas.TryGetValue(id, out var t)) _travas[id] = t = new SemaphoreSlim(1, 1);
        return t;
    }

    /// <summary>Manda a mudança em etapas e devolve o estado lido depois. Uma mudança por aparelho por vez.</summary>
    public async Task<Estado> AplicarAsync(string id, Mudanca m)
    {
        if (m.Vazia) throw new ArException("Nada para mudar.");
        var u = _unidades.FirstOrDefault(x => x.Aparelho.Id == id) ?? throw new ArException("Esse ar-condicionado não está mais na conta.");
        var trava = Trava(id);
        await trava.WaitAsync();
        try
        {
            await _client.AplicarAsync(u.Aparelho, m);
            try
            {
                u.Estado = await _client.EstadoAsync(u.Aparelho);
            }
            catch (ArException)
            {
                // Mandou, mas não leu: fica o que se espera que ele tenha feito.
                if (u.Estado is not null) u.Estado = Ar.Aplicar(u.Estado, m);
            }
            u.Erro = null;
            Log.Info($"{u.Aparelho.Nome}: {Descrever(m)}");
            return u.Estado ?? new Estado();
        }
        catch (ArException e)
        {
            Log.Erro($"{u.Aparelho.Nome}: {Descrever(m)}", e);
            throw;
        }
        finally
        {
            trava.Release();
            Avisar();
            AgendarReleitura();
        }
    }

    /// <summary>
    /// Uma ação do menu ou de um atalho, em um aparelho (id ou nome) ou em todos (vazio). Devolve as
    /// linhas do resultado, uma por aparelho, e se tudo deu certo.
    /// </summary>
    public async Task<(string Texto, bool Ok)> ExecutarAsync(Acao acao, string? aparelho)
    {
        try
        {
            if (_unidades.Count == 0 || _unidades.All(u => u.Estado is null)) await AtualizarAsync();
            if (ErroGeral is not null && _unidades.Count == 0) return (ErroGeral, false);
            var escolhidos = Ar.Escolher(_unidades.Select(u => u.Aparelho).ToList(), aparelho)
                .Select(a => _unidades.First(u => u.Aparelho.Id == a.Id)).ToList();

            // Alternar: se algum dos escolhidos está ligado, desliga todos; senão, liga todos.
            var algumLigado = escolhidos.Any(u => u.Estado?.Ligado == true);
            var resultados = await Task.WhenAll(escolhidos.Select(async u =>
            {
                var m = acao switch
                {
                    Acao.Alternar => new Mudanca { Ligar = !algumLigado },
                    Acao.Ligar => new Mudanca { Ligar = true },
                    Acao.Desligar => new Mudanca { Ligar = false },
                    Acao.Dormir => Ar.DaCena(Cena.Dormir),
                    Acao.Gelar => Ar.DaCena(Cena.Gelar),
                    Acao.Eco => Ar.DaCena(Cena.Eco),
                    Acao.Mais => new Mudanca { Temperatura = Ar.Prender((u.Estado?.Alvo ?? 24) + 1) },
                    Acao.Menos => new Mudanca { Temperatura = Ar.Prender((u.Estado?.Alvo ?? 24) - 1) },
                    _ => new Mudanca(),
                };
                if (m.Vazia) return (Texto: "", Ok: true);
                try
                {
                    var e = await AplicarAsync(u.Aparelho.Id, m);
                    return (Texto: Ar.Resumo(u.Aparelho.Nome, e), Ok: true);
                }
                catch (ArException e)
                {
                    return (Texto: $"{u.Aparelho.Nome}: {e.Message}", Ok: false);
                }
            }));
            return (string.Join("\n", resultados.Select(r => r.Texto).Where(t => t.Length > 0)), resultados.All(r => r.Ok));
        }
        catch (ArException e)
        {
            return (e.Message, false);
        }
    }

    // ── O token ──────────────────────────────────────────────────────────────

    /// <summary>Testa o token com a lista de aparelhos, sem guardar nada. Devolve os ares achados.</summary>
    public async Task<List<Aparelho>> TestarTokenAsync(string token)
    {
        if (Demo) throw new ArException("No modo demonstração o token não é usado.");
        var teste = new ThinQClient(() => token, _config.ClientId, _config.BaseUrl, _config.Pais);
        return await teste.ListaAsync();
    }

    public async Task SalvarTokenAsync(string? token)
    {
        if (Demo) throw new ArException("No modo demonstração o token não é usado.");
        if (string.IsNullOrWhiteSpace(token)) CredentialStore.Delete();
        else CredentialStore.Set(token.Trim());
        _client = NovoCliente();
        _unidades = [];
        _listaEm = DateTime.MinValue;
        Avisar();
        await AtualizarAsync(listaNova: true);
    }

    // ── Texto ────────────────────────────────────────────────────────────────

    /// <summary>A dica da bandeja (o Windows corta em 127 caracteres).</summary>
    public string Dica()
    {
        string s;
        if (ErroGeral is not null && _unidades.Count == 0) s = $"Ar-condicionado — {ErroGeral}";
        else if (_unidades.Count == 0) s = "Ar-condicionado";
        else s = string.Join("\n", _unidades.Select(u => u.Estado is { } e ? Ar.Resumo(u.Aparelho.Nome, e) : $"{u.Aparelho.Nome}: sem resposta"));
        if (Demo) s = "[Demonstração] " + s;
        return s.Length <= 127 ? s : s[..126] + "…";
    }

    static string Descrever(Mudanca m)
    {
        var p = new List<string>();
        if (m.Ligar is { } l) p.Add(l ? "ligar" : "desligar");
        if (m.Modo is { } mo) p.Add($"modo {Ar.ModoApi(mo)}");
        if (m.Temperatura is { } t) p.Add($"{t} °C");
        if (m.Vento is { } v) p.Add($"vento {Ar.VentoApi(v)}");
        if (m.Aleta is { } a) p.Add($"aleta {(a ? "on" : "off")}");
        if (m.Luz is { } lz) p.Add($"luz {(lz ? "on" : "off")}");
        if (m.DesligarEm is { } n) p.Add($"timer {n} min");
        return string.Join(", ", p);
    }
}
