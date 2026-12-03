// O modo demonstração (LgAcTray.exe --demo): uma API ThinQ de mentira, dentro do app, com dois
// aparelhos inventados. Nada sai da máquina e nenhum ar de verdade é lido ou mudado.

using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;

namespace LgAcTray.ThinQ;

public sealed class DemoApi : HttpMessageHandler
{
    readonly Dictionary<string, JsonObject> _estados = new()
    {
        ["demo-quarto"] = JsonNode.Parse("""
            {
              "runState": { "currentState": "NORMAL" },
              "airConJobMode": { "currentJobMode": "COOL" },
              "operation": { "airConOperationMode": "POWER_ON" },
              "temperature": { "currentTemperature": 27, "targetTemperature": 23.5, "unit": "C" },
              "airFlow": { "windStrength": "MID" },
              "windDirection": { "rotateUpDown": true },
              "display": { "light": "OFF" },
              "sleepTimer": { "relativeStopTimer": "SET", "relativeHourToStop": 1, "relativeMinuteToStop": 27 }
            }
            """)!.AsObject(),
        ["demo-escritorio"] = JsonNode.Parse("""
            {
              "runState": { "currentState": "NORMAL" },
              "airConJobMode": { "currentJobMode": "AIR_DRY" },
              "operation": { "airConOperationMode": "POWER_OFF" },
              "temperature": { "currentTemperature": 28, "targetTemperature": 25, "unit": "C" },
              "airFlow": { "windStrength": "AUTO" },
              "windDirection": { "rotateUpDown": false },
              "display": { "light": "ON" },
              "sleepTimer": { "relativeStopTimer": "UNSET" }
            }
            """)!.AsObject(),
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        await Task.Delay(req.Method == HttpMethod.Post ? 500 : 200, ct);
        var caminho = req.RequestUri!.AbsolutePath.Trim('/').Split('/');
        lock (_estados)
        {
            if (caminho is ["devices"])
            {
                return Resposta(new JsonArray(
                    Aparelho("demo-quarto", "Ar do Quarto"),
                    Aparelho("demo-escritorio", "Ar Escritório")));
            }
            if (caminho is ["devices", var id, "state"] && _estados.TryGetValue(id, out var e))
                return Resposta(e.DeepClone());
            if (caminho is ["devices", var id2, "control"] && _estados.TryGetValue(id2, out var alvo))
            {
                var corpo = JsonNode.Parse(req.Content!.ReadAsStringAsync(ct).Result)!.AsObject();
                var desligado = alvo["operation"]!["airConOperationMode"]!.GetValue<string>() == "POWER_OFF";
                var liga = corpo["operation"]?["airConOperationMode"]?.GetValue<string>();
                // Como a LG: o mesmo estado de novo é recusado, e desligado só aceita ligar.
                if (liga is not null && (liga == "POWER_OFF") == desligado) return Erro("2302");
                if (desligado && liga is null) return Erro("2304");
                foreach (var (recurso, valores) in corpo)
                {
                    if (alvo[recurso] is not JsonObject r) alvo[recurso] = r = new JsonObject();
                    foreach (var (k, v) in valores!.AsObject()) r[k] = v?.DeepClone();
                }
                if (corpo["sleepTimer"] is JsonObject st && st["relativeHourToStop"] is not null)
                    alvo["sleepTimer"]!["relativeStopTimer"] = "SET";
                return Resposta(new JsonObject());
            }
        }
        return Erro("404", HttpStatusCode.NotFound);
    }

    static JsonObject Aparelho(string id, string nome) => new()
    {
        ["deviceId"] = id,
        ["deviceInfo"] = new JsonObject { ["deviceType"] = "DEVICE_AIR_CONDITIONER", ["alias"] = nome },
    };

    static HttpResponseMessage Resposta(JsonNode r) =>
        new(HttpStatusCode.OK) { Content = new StringContent(new JsonObject { ["response"] = r }.ToJsonString(), Encoding.UTF8, "application/json") };

    static HttpResponseMessage Erro(string codigo, HttpStatusCode status = HttpStatusCode.BadRequest) =>
        new(status) { Content = new StringContent(new JsonObject { ["error"] = new JsonObject { ["code"] = codigo } }.ToJsonString(), Encoding.UTF8, "application/json") };
}
