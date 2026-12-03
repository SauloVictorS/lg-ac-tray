// The HTTP client against a fake ThinQ API (nothing leaves the machine): headers, errors, retries
// and the steps of a change.

using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using LgAcTray.ThinQ;

namespace LgAcTray.Tests;

[Collection(LanguageTests.Collection)]
public class ThinQClientTests
{
    public ThinQClientTests() => L.Current = UiLanguage.Pt;

    /// <summary>Answers each request with the given function and keeps what it received.</summary>
    sealed class FakeApi(Func<HttpRequestMessage, string?, (HttpStatusCode, string)> respond) : HttpMessageHandler
    {
        public readonly List<(HttpRequestMessage Req, string? Body)> Requests = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content is null ? null : await req.Content.ReadAsStringAsync(ct);
            Requests.Add((req, body));
            var (status, json) = respond(req, body);
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    static readonly Device Bedroom = new("q1", "Ar do Quarto");

    const string Off = """{"response":{"operation":{"airConOperationMode":"POWER_OFF"},"airConJobMode":{"currentJobMode":"COOL"}}}""";
    const string On = """{"response":{"operation":{"airConOperationMode":"POWER_ON"},"airConJobMode":{"currentJobMode":"COOL"}}}""";
    const string Ok = """{"response":{}}""";

    static (ThinQClient, FakeApi) Client(Func<HttpRequestMessage, string?, (HttpStatusCode, string)> respond, string? token = "tk")
    {
        var api = new FakeApi(respond);
        var c = new ThinQClient(() => token, "cid-123", "https://api-aic.lgthinq.com", "BR", new HttpClient(api))
        {
            StepPause = TimeSpan.Zero,
            RetryDelays = [TimeSpan.Zero, TimeSpan.Zero],
        };
        return (c, api);
    }

    [Fact]
    public async Task Sends_LGs_headers()
    {
        var (c, api) = Client((_, _) => (HttpStatusCode.OK, """{"response":[{"deviceId":"q1","deviceInfo":{"deviceType":"DEVICE_AIR_CONDITIONER","alias":"Ar do Quarto"}}]}"""));
        var list = await c.ListAsync();
        Assert.Equal([Bedroom], list);
        var r = api.Requests[0].Req;
        Assert.Equal("https://api-aic.lgthinq.com/devices", r.RequestUri!.ToString());
        Assert.Equal("Bearer tk", r.Headers.Authorization!.ToString());
        Assert.Equal("BR", r.Headers.GetValues("x-country").Single());
        Assert.Equal("cid-123", r.Headers.GetValues("x-client-id").Single());
        Assert.Equal("OP", r.Headers.GetValues("x-service-phase").Single());
        Assert.Equal(22, r.Headers.GetValues("x-message-id").Single().Length);
        Assert.False(r.Headers.Contains("x-conditional-control"));
    }

    [Fact]
    public async Task Without_a_token_it_doesnt_even_call()
    {
        var (c, api) = Client((_, _) => (HttpStatusCode.OK, Ok), token: null);
        var e = await Assert.ThrowsAsync<AcException>(() => c.ListAsync());
        Assert.Contains("token", e.Message);
        Assert.Empty(api.Requests);
    }

    [Fact]
    public async Task LG_error_becomes_a_phrase_with_the_code()
    {
        var (c, _) = Client((_, _) => (HttpStatusCode.Unauthorized, """{"error":{"code":"1103","message":"x"}}"""));
        var e = await Assert.ThrowsAsync<AcException>(() => c.ListAsync());
        Assert.Equal("1103", e.Code);
        Assert.Contains("connect-pat.lgthinq.com", e.Message);
    }

    [Fact]
    public async Task Turning_on_a_unit_already_on_doesnt_send_turn_on()
    {
        var (c, api) = Client((r, _) => (HttpStatusCode.OK, r.Method == HttpMethod.Get ? On : Ok));
        await c.ApplyAsync(Bedroom, new Change { Power = true, Temperature = 23 });
        var posts = api.Requests.Where(p => p.Req.Method == HttpMethod.Post).ToList();
        Assert.Single(posts);
        Assert.Equal("""{"temperature":{"targetTemperature":23}}""", posts[0].Body);
        Assert.Equal("true", posts[0].Req.Headers.GetValues("x-conditional-control").Single());
        Assert.EndsWith("/devices/q1/control", posts[0].Req.RequestUri!.ToString());
    }

    [Fact]
    public async Task Scene_from_off_goes_in_three_steps()
    {
        var (c, api) = Client((r, _) => (HttpStatusCode.OK, r.Method == HttpMethod.Get ? Off : Ok));
        await c.ApplyAsync(Bedroom, Ac.FromScene(Scene.Eco));
        var posts = api.Requests.Where(p => p.Req.Method == HttpMethod.Post).Select(p => p.Body).ToList();
        Assert.Equal(
        [
            """{"operation":{"airConOperationMode":"POWER_ON"},"airConJobMode":{"currentJobMode":"COOL"}}""",
            """{"temperature":{"targetTemperature":26}}""",
            """{"airFlow":{"windStrength":"LOW"}}""",
        ], posts);
    }

    [Fact]
    public async Task Busy_unit_is_retried_up_to_twice()
    {
        var attempts = 0;
        var (c, api) = Client((_, _) => ++attempts < 3
            ? (HttpStatusCode.BadRequest, """{"error":{"code":"2208"}}""")
            : (HttpStatusCode.OK, Ok));
        await c.ApplyAsync(Bedroom, new Change { Swing = true });
        Assert.Equal(3, api.Requests.Count);

        // Still busy on the third try: gives up with the phrase.
        var (c2, api2) = Client((_, _) => (HttpStatusCode.BadRequest, """{"error":{"code":"2209"}}"""));
        var e = await Assert.ThrowsAsync<AcException>(() => c2.ApplyAsync(Bedroom, new Change { Swing = true }));
        Assert.Equal("2209", e.Code);
        Assert.Equal(3, api2.Requests.Count);
    }

    [Fact]
    public async Task Rejected_set_goes_one_by_one()
    {
        var (c, api) = Client((_, body) =>
        {
            var n = JsonNode.Parse(body!)!.AsObject().Count;
            return n > 1 ? (HttpStatusCode.BadRequest, """{"error":{"code":"2305"}}""") : (HttpStatusCode.OK, Ok);
        });
        await c.ApplyAsync(Bedroom, new Change { Swing = true, Light = false });
        Assert.Equal(
        [
            """{"windDirection":{"rotateUpDown":true},"display":{"light":"OFF"}}""",
            """{"windDirection":{"rotateUpDown":true}}""",
            """{"display":{"light":"OFF"}}""",
        ], api.Requests.Select(p => p.Body));
    }

    [Fact]
    public async Task Without_network_says_no_internet()
    {
        var api = new FakeApi((_, _) => throw new HttpRequestException("down"));
        var c = new ThinQClient(() => "tk", "cid", "https://api-aic.lgthinq.com", "BR", new HttpClient(api));
        var e = await Assert.ThrowsAsync<AcException>(() => c.ListAsync());
        Assert.Contains("internet", e.Message);
    }
}
