// O cliente da API oficial LG ThinQ Connect, com o token pessoal (PAT) do usuário.
// Três chamadas: GET /devices, GET /devices/{id}/state e POST /devices/{id}/control.
// Documentação: https://smartsolution.developer.lge.com/en/apiManage/thinq_connect

using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace LgAcTray.ThinQ;

public sealed class ThinQClient(Func<string?> token, string clientId, string baseUrl, string pais, HttpClient? http = null)
{
    readonly HttpClient _http = http ?? Http;

    /// <summary>
    /// A chave pública do app que a LG dá a todo cliente do ThinQ Connect (a mesma do SDK oficial
    /// pythinqconnect, const.py). Não é segredo do usuário.
    /// </summary>
    const string ChavePublicaLg = "v6GFvkweNo7DK7yD3ylIZ9w52aKBU0eJ7wLXkSR3";

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>A pausa entre as etapas de uma mudança, para o aparelho trocar de modo.</summary>
    public TimeSpan PausaEntreEtapas { get; init; } = TimeSpan.FromMilliseconds(2500);

    /// <summary>As esperas antes de repetir um comando que o aparelho não aceitou ainda (2208, 2209).</summary>
    public TimeSpan[] EsperasRepeticao { get; init; } = [TimeSpan.FromMilliseconds(1500), TimeSpan.FromMilliseconds(3000)];

    public async Task<List<Aparelho>> ListaAsync(CancellationToken ct = default) =>
        Ar.Aparelhos(await ChamarAsync("devices", null, ct));

    public async Task<Estado> EstadoAsync(Aparelho a, CancellationToken ct = default) =>
        Ar.LerEstado(await ChamarAsync($"devices/{a.Id}/state", null, ct));

    /// <summary>
    /// A mudança em etapas (Ar.Etapas, a partir do estado lido agora): sem "ligar" repetido, e o modo
    /// antes da temperatura e do vento, com uma pausa para o aparelho trocar de modo.
    /// </summary>
    public async Task AplicarAsync(Aparelho a, Mudanca m, CancellationToken ct = default)
    {
        bool? ligado = null;
        if (m.Ligar is not null)
        {
            try { ligado = (await EstadoAsync(a, ct)).Ligado; }
            catch (ArException) { /* sem o estado, manda como pedido */ }
        }
        var etapas = Ar.Etapas(m, ligado);
        for (var i = 0; i < etapas.Count; i++)
        {
            if (i > 0) await Task.Delay(PausaEntreEtapas, ct);
            await AplicarEtapaAsync(a, etapas[i], ct);
        }
    }

    /// <summary>
    /// Uma etapa num comando só (um apito). Se o aparelho recusar o conjunto (alguns não aceitam
    /// vários ajustes de uma vez), manda um por um, na ordem segura.
    /// </summary>
    async Task AplicarEtapaAsync(Aparelho a, Mudanca m, CancellationToken ct)
    {
        var partes = Ar.Comandos(m);
        if (partes.Count == 0) return;
        if (partes.Count == 1)
        {
            await EnviarAsync(a, partes[0], ct);
            return;
        }
        try
        {
            await EnviarAsync(a, Ar.Junto(partes), ct);
        }
        catch (ArException e) when (!Ar.Passageiro(e.Codigo) && e.Codigo != "")
        {
            foreach (var p in partes) await EnviarAsync(a, p, ct);
        }
    }

    /// <summary>Um comando, repetido depois de 1,5 s e 3 s se o aparelho ainda estiver ocupado (2208, 2209).</summary>
    async Task EnviarAsync(Aparelho a, JsonObject corpo, CancellationToken ct)
    {
        var caminho = $"devices/{a.Id}/control";
        for (var i = 0; ; i++)
        {
            try
            {
                await ChamarAsync(caminho, corpo, ct);
                return;
            }
            catch (ArException e) when (Ar.Passageiro(e.Codigo) && i < EsperasRepeticao.Length)
            {
                await Task.Delay(EsperasRepeticao[i], ct);
            }
        }
    }

    /// <summary>Uma chamada: GET sem corpo, POST com corpo (controle). Devolve a "response".</summary>
    async Task<JsonNode?> ChamarAsync(string caminho, JsonObject? corpo, CancellationToken ct)
    {
        var tk = token();
        if (string.IsNullOrWhiteSpace(tk))
            throw new ArException("O token do ThinQ não está salvo: crie em connect-pat.lgthinq.com e salve nas configurações.");

        using var req = new HttpRequestMessage(corpo is null ? HttpMethod.Get : HttpMethod.Post, $"{baseUrl.TrimEnd('/')}/{caminho}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tk);
        req.Headers.Add("x-country", pais);
        req.Headers.Add("x-message-id", MessageId());
        req.Headers.Add("x-client-id", clientId);
        req.Headers.Add("x-api-key", ChavePublicaLg);
        req.Headers.Add("x-service-phase", "OP");
        if (corpo is not null)
        {
            req.Headers.Add("x-conditional-control", "true");
            req.Content = new StringContent(corpo.ToJsonString(), Encoding.UTF8, "application/json");
        }

        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new ArException("Não consegui falar com a LG ThinQ (sem internet?).");
        }
        using (resp)
        {
            JsonNode? v = null;
            try { v = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct)); }
            catch (System.Text.Json.JsonException) { }
            var status = (int)resp.StatusCode;
            if (status is >= 200 and < 300) return v?["response"];
            var codigo = v?["error"]?["code"] is JsonValue c && c.TryGetValue<string>(out var s) ? s : "";
            throw new ArException(Ar.ErroDaApi(status, v), codigo);
        }
    }

    /// <summary>O x-message-id: 16 bytes aleatórios em base64url sem "=" (22 caracteres), um por chamada.</summary>
    static string MessageId() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Um x-client-id novo (UUID). Guardado uma vez por instalação: a LG bloqueia quem cria clientes demais.</summary>
    public static string NovoClientId() => Guid.NewGuid().ToString();
}
