// The client for LG's official ThinQ Connect API, with the user's personal access token (PAT).
// Four calls: GET /devices, GET /devices/{id}/profile, GET /devices/{id}/state and
// POST /devices/{id}/control.
// Documentation: https://smartsolution.developer.lge.com/en/apiManage/thinq_connect

using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace LgAcTray.ThinQ;

public sealed class ThinQClient(Func<string?> token, string clientId, string baseUrl, string country, HttpClient? http = null)
{
    readonly HttpClient _http = http ?? Http;

    /// <summary>
    /// The app's public key that LG gives every ThinQ Connect client (the same as in the official
    /// pythinqconnect SDK, const.py). It is not a user secret.
    /// </summary>
    const string LgPublicApiKey = "v6GFvkweNo7DK7yD3ylIZ9w52aKBU0eJ7wLXkSR3";

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>The pause between the steps of a change, so the unit can switch modes.</summary>
    public TimeSpan StepPause { get; init; } = TimeSpan.FromMilliseconds(2500);

    /// <summary>The waits before retrying a command the unit hasn't accepted yet (2208, 2209).</summary>
    public TimeSpan[] RetryDelays { get; init; } = [TimeSpan.FromMilliseconds(1500), TimeSpan.FromMilliseconds(3000)];

    public async Task<List<Device>> ListAsync(CancellationToken ct = default) =>
        Ac.Devices(await CallAsync("devices", null, ct));

    public async Task<AcState> StateAsync(Device d, CancellationToken ct = default) =>
        Ac.ReadState(await CallAsync($"devices/{d.Id}/state", null, ct));

    /// <summary>The unit's profile, as LG sends it (Ac.ReadProfile reads it): what it accepts.</summary>
    public Task<JsonNode?> ProfileAsync(Device d, CancellationToken ct = default) =>
        CallAsync($"devices/{d.Id}/profile", null, ct);

    /// <summary>
    /// The change in steps (Ac.Steps, from the state read right now): no repeated "turn on", and the
    /// mode before the temperature and the fan speed, with a pause for the unit to switch modes.
    /// </summary>
    public async Task ApplyAsync(Device d, Change m, CancellationToken ct = default)
    {
        bool? on = null;
        if (m.Power is not null)
        {
            try { on = (await StateAsync(d, ct)).On; }
            catch (AcException) { /* without the state, send it as requested */ }
        }
        var steps = Ac.Steps(m, on);
        for (var i = 0; i < steps.Count; i++)
        {
            if (i > 0) await Task.Delay(StepPause, ct);
            await ApplyStepAsync(d, steps[i], ct);
        }
    }

    /// <summary>
    /// One step in a single command (one beep). If the unit rejects the set (some don't accept
    /// several settings at once), sends them one by one, in the safe order.
    /// </summary>
    async Task ApplyStepAsync(Device d, Change m, CancellationToken ct)
    {
        var parts = Ac.Commands(m);
        if (parts.Count == 0) return;
        if (parts.Count == 1)
        {
            await SendAsync(d, parts[0], ct);
            return;
        }
        try
        {
            await SendAsync(d, Ac.Merge(parts), ct);
        }
        catch (AcException e) when (!Ac.IsTransient(e.Code) && e.Code != "")
        {
            foreach (var p in parts) await SendAsync(d, p, ct);
        }
    }

    /// <summary>One command, retried after 1.5 s and 3 s if the unit is still busy (2208, 2209).</summary>
    async Task SendAsync(Device d, JsonObject body, CancellationToken ct)
    {
        var path = $"devices/{d.Id}/control";
        for (var i = 0; ; i++)
        {
            try
            {
                await CallAsync(path, body, ct);
                return;
            }
            catch (AcException e) when (Ac.IsTransient(e.Code) && i < RetryDelays.Length)
            {
                await Task.Delay(RetryDelays[i], ct);
            }
        }
    }

    /// <summary>One call: GET without a body, POST with a body (control). Returns the "response".</summary>
    async Task<JsonNode?> CallAsync(string path, JsonObject? body, CancellationToken ct)
    {
        var tk = token();
        if (string.IsNullOrWhiteSpace(tk))
            throw new AcException(L.T("O token do ThinQ não está salvo: crie em connect-pat.lgthinq.com e salve nas configurações.", "The ThinQ token isn't saved: create one at connect-pat.lgthinq.com and save it in Settings."));

        using var req = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, $"{baseUrl.TrimEnd('/')}/{path}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tk);
        req.Headers.Add("x-country", country);
        req.Headers.Add("x-message-id", MessageId());
        req.Headers.Add("x-client-id", clientId);
        req.Headers.Add("x-api-key", LgPublicApiKey);
        req.Headers.Add("x-service-phase", "OP");
        if (body is not null)
        {
            req.Headers.Add("x-conditional-control", "true");
            req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new AcException(L.T("Não consegui falar com a LG ThinQ (sem internet?).", "Couldn't reach LG ThinQ (no internet?)."));
        }
        using (resp)
        {
            JsonNode? v = null;
            try { v = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct)); }
            catch (System.Text.Json.JsonException) { }
            var status = (int)resp.StatusCode;
            if (status is >= 200 and < 300) return v?["response"];
            var code = v?["error"]?["code"] is JsonValue c && c.TryGetValue<string>(out var s) ? s : "";
            throw new AcException(Ac.ApiError(status, v), code);
        }
    }

    /// <summary>The x-message-id: 16 random bytes as base64url without "=" (22 characters), one per call.</summary>
    static string MessageId() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>A new x-client-id (UUID). Stored once per installation: LG blocks those who create too many clients.</summary>
    public static string NewClientId() => Guid.NewGuid().ToString();
}
