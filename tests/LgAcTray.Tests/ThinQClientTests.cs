// O cliente HTTP contra uma API ThinQ falsa (nada sai da máquina): cabeçalhos, erros, novas
// tentativas e as etapas de uma mudança.

using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using LgAcTray.ThinQ;

namespace LgAcTray.Tests;

public class ThinQClientTests
{
    /// <summary>Responde cada pedido com a função dada e guarda o que recebeu.</summary>
    sealed class ApiFalsa(Func<HttpRequestMessage, string?, (HttpStatusCode, string)> responder) : HttpMessageHandler
    {
        public readonly List<(HttpRequestMessage Req, string? Corpo)> Pedidos = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var corpo = req.Content is null ? null : await req.Content.ReadAsStringAsync(ct);
            Pedidos.Add((req, corpo));
            var (status, json) = responder(req, corpo);
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    static readonly Aparelho Quarto = new("q1", "Ar do Quarto");

    const string Desligado = """{"response":{"operation":{"airConOperationMode":"POWER_OFF"},"airConJobMode":{"currentJobMode":"COOL"}}}""";
    const string Ligado = """{"response":{"operation":{"airConOperationMode":"POWER_ON"},"airConJobMode":{"currentJobMode":"COOL"}}}""";
    const string Ok = """{"response":{}}""";

    static (ThinQClient, ApiFalsa) Cliente(Func<HttpRequestMessage, string?, (HttpStatusCode, string)> responder, string? token = "tk")
    {
        var api = new ApiFalsa(responder);
        var c = new ThinQClient(() => token, "cid-123", "https://api-aic.lgthinq.com", "BR", new HttpClient(api))
        {
            PausaEntreEtapas = TimeSpan.Zero,
            EsperasRepeticao = [TimeSpan.Zero, TimeSpan.Zero],
        };
        return (c, api);
    }

    [Fact]
    public async Task Manda_os_cabecalhos_da_lg()
    {
        var (c, api) = Cliente((_, _) => (HttpStatusCode.OK, """{"response":[{"deviceId":"q1","deviceInfo":{"deviceType":"DEVICE_AIR_CONDITIONER","alias":"Ar do Quarto"}}]}"""));
        var lista = await c.ListaAsync();
        Assert.Equal([Quarto], lista);
        var r = api.Pedidos[0].Req;
        Assert.Equal("https://api-aic.lgthinq.com/devices", r.RequestUri!.ToString());
        Assert.Equal("Bearer tk", r.Headers.Authorization!.ToString());
        Assert.Equal("BR", r.Headers.GetValues("x-country").Single());
        Assert.Equal("cid-123", r.Headers.GetValues("x-client-id").Single());
        Assert.Equal("OP", r.Headers.GetValues("x-service-phase").Single());
        Assert.Equal(22, r.Headers.GetValues("x-message-id").Single().Length);
        Assert.False(r.Headers.Contains("x-conditional-control"));
    }

    [Fact]
    public async Task Sem_token_nem_chama()
    {
        var (c, api) = Cliente((_, _) => (HttpStatusCode.OK, Ok), token: null);
        var e = await Assert.ThrowsAsync<ArException>(() => c.ListaAsync());
        Assert.Contains("token", e.Message);
        Assert.Empty(api.Pedidos);
    }

    [Fact]
    public async Task Erro_da_lg_vira_frase_com_codigo()
    {
        var (c, _) = Cliente((_, _) => (HttpStatusCode.Unauthorized, """{"error":{"code":"1103","message":"x"}}"""));
        var e = await Assert.ThrowsAsync<ArException>(() => c.ListaAsync());
        Assert.Equal("1103", e.Codigo);
        Assert.Contains("connect-pat.lgthinq.com", e.Message);
    }

    [Fact]
    public async Task Ligar_quem_ja_esta_ligado_nao_manda_ligar()
    {
        var (c, api) = Cliente((r, _) => (HttpStatusCode.OK, r.Method == HttpMethod.Get ? Ligado : Ok));
        await c.AplicarAsync(Quarto, new Mudanca { Ligar = true, Temperatura = 23 });
        var posts = api.Pedidos.Where(p => p.Req.Method == HttpMethod.Post).ToList();
        Assert.Single(posts);
        Assert.Equal("""{"temperature":{"targetTemperature":23}}""", posts[0].Corpo);
        Assert.Equal("true", posts[0].Req.Headers.GetValues("x-conditional-control").Single());
        Assert.EndsWith("/devices/q1/control", posts[0].Req.RequestUri!.ToString());
    }

    [Fact]
    public async Task Cena_partindo_do_desligado_vai_em_tres_etapas()
    {
        var (c, api) = Cliente((r, _) => (HttpStatusCode.OK, r.Method == HttpMethod.Get ? Desligado : Ok));
        await c.AplicarAsync(Quarto, Ar.DaCena(Cena.Eco));
        var posts = api.Pedidos.Where(p => p.Req.Method == HttpMethod.Post).Select(p => p.Corpo).ToList();
        Assert.Equal(
        [
            """{"operation":{"airConOperationMode":"POWER_ON"},"airConJobMode":{"currentJobMode":"COOL"}}""",
            """{"temperature":{"targetTemperature":26}}""",
            """{"airFlow":{"windStrength":"LOW"}}""",
        ], posts);
    }

    [Fact]
    public async Task Aparelho_ocupado_repete_ate_duas_vezes()
    {
        var tentativas = 0;
        var (c, api) = Cliente((_, _) => ++tentativas < 3
            ? (HttpStatusCode.BadRequest, """{"error":{"code":"2208"}}""")
            : (HttpStatusCode.OK, Ok));
        await c.AplicarAsync(Quarto, new Mudanca { Aleta = true });
        Assert.Equal(3, api.Pedidos.Count);

        // Ocupado na terceira também: desiste com a frase.
        var (c2, api2) = Cliente((_, _) => (HttpStatusCode.BadRequest, """{"error":{"code":"2209"}}"""));
        var e = await Assert.ThrowsAsync<ArException>(() => c2.AplicarAsync(Quarto, new Mudanca { Aleta = true }));
        Assert.Equal("2209", e.Codigo);
        Assert.Equal(3, api2.Pedidos.Count);
    }

    [Fact]
    public async Task Conjunto_recusado_vai_um_por_um()
    {
        var (c, api) = Cliente((_, corpo) =>
        {
            var n = JsonNode.Parse(corpo!)!.AsObject().Count;
            return n > 1 ? (HttpStatusCode.BadRequest, """{"error":{"code":"2305"}}""") : (HttpStatusCode.OK, Ok);
        });
        await c.AplicarAsync(Quarto, new Mudanca { Aleta = true, Luz = false });
        Assert.Equal(
        [
            """{"windDirection":{"rotateUpDown":true},"display":{"light":"OFF"}}""",
            """{"windDirection":{"rotateUpDown":true}}""",
            """{"display":{"light":"OFF"}}""",
        ], api.Pedidos.Select(p => p.Corpo));
    }

    [Fact]
    public async Task Sem_rede_diz_sem_internet()
    {
        var api = new ApiFalsa((_, _) => throw new HttpRequestException("down"));
        var c = new ThinQClient(() => "tk", "cid", "https://api-aic.lgthinq.com", "BR", new HttpClient(api));
        var e = await Assert.ThrowsAsync<ArException>(() => c.ListaAsync());
        Assert.Contains("internet", e.Message);
    }
}
