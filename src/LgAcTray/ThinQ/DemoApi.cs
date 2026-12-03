// Demo mode (LgAcTray.exe --demo): a fake ThinQ API, inside the app, with two made-up units.
// Nothing leaves the machine and no real air conditioner is read or changed.

using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;

namespace LgAcTray.ThinQ;

public sealed class DemoApi : HttpMessageHandler
{
    readonly Dictionary<string, JsonObject> _states = new()
    {
        ["demo-bedroom"] = JsonNode.Parse("""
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
        ["demo-office"] = JsonNode.Parse("""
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

    /// <summary>What each unit accepts: the bedroom one is a heat pump; the office one only cools and doesn't let the display be switched.</summary>
    static JsonNode Profile(string id) => JsonNode.Parse(id == "demo-bedroom" ? """
        {
          "property": {
            "airConJobMode": { "currentJobMode": { "type": "enum", "mode": ["r", "w"], "value": { "r": ["COOL", "HEAT", "AIR_DRY", "FAN", "AUTO"], "w": ["COOL", "HEAT", "AIR_DRY", "FAN", "AUTO"] } } },
            "airFlow": { "windStrength": { "type": "enum", "mode": ["r", "w"], "value": { "r": ["LOW", "MID", "HIGH", "AUTO"], "w": ["LOW", "MID", "HIGH", "AUTO"] } } },
            "windDirection": { "rotateUpDown": { "type": "boolean", "mode": ["r", "w"], "value": { "r": [true, false], "w": [true, false] } } },
            "display": { "light": { "type": "enum", "mode": ["r", "w"], "value": { "r": ["ON", "OFF"], "w": ["ON", "OFF"] } } }
          }
        }
        """ : """
        {
          "property": {
            "airConJobMode": { "currentJobMode": { "type": "enum", "mode": ["r", "w"], "value": { "r": ["COOL", "AIR_DRY", "FAN"], "w": ["COOL", "AIR_DRY", "FAN"] } } },
            "airFlow": { "windStrength": { "type": "enum", "mode": ["r", "w"], "value": { "r": ["LOW", "MID", "HIGH", "AUTO"], "w": ["LOW", "MID", "HIGH", "AUTO"] } } },
            "windDirection": { "rotateUpDown": { "type": "boolean", "mode": ["r", "w"], "value": { "r": [true, false], "w": [true, false] } } },
            "display": { "light": { "type": "enum", "mode": ["r"], "value": { "r": ["ON", "OFF"] } } }
          }
        }
        """)!;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        await Task.Delay(req.Method == HttpMethod.Post ? 500 : 200, ct);
        var path = req.RequestUri!.AbsolutePath.Trim('/').Split('/');
        lock (_states)
        {
            if (path is ["devices"])
            {
                return Response(new JsonArray(
                    Device("demo-bedroom", L.T("Ar do Quarto", "Bedroom AC")),
                    Device("demo-office", L.T("Ar Escritório", "Office AC"))));
            }
            if (path is ["devices", var pid, "profile"] && _states.ContainsKey(pid))
                return Response(Profile(pid));
            if (path is ["devices", var id, "state"] && _states.TryGetValue(id, out var e))
                return Response(e.DeepClone());
            if (path is ["devices", var id2, "control"] && _states.TryGetValue(id2, out var target))
            {
                var body = JsonNode.Parse(req.Content!.ReadAsStringAsync(ct).Result)!.AsObject();
                var off = target["operation"]!["airConOperationMode"]!.GetValue<string>() == "POWER_OFF";
                var power = body["operation"]?["airConOperationMode"]?.GetValue<string>();
                // Like LG: the same state again is rejected, and when off only "turn on" is accepted.
                if (power is not null && (power == "POWER_OFF") == off) return Error("2302");
                if (off && power is null) return Error("2304");
                foreach (var (resource, values) in body)
                {
                    if (target[resource] is not JsonObject r) target[resource] = r = new JsonObject();
                    foreach (var (k, v) in values!.AsObject()) r[k] = v?.DeepClone();
                }
                if (body["sleepTimer"] is JsonObject st && st["relativeHourToStop"] is not null)
                    target["sleepTimer"]!["relativeStopTimer"] = "SET";
                return Response(new JsonObject());
            }
        }
        return Error("404", HttpStatusCode.NotFound);
    }

    static JsonObject Device(string id, string name) => new()
    {
        ["deviceId"] = id,
        ["deviceInfo"] = new JsonObject { ["deviceType"] = "DEVICE_AIR_CONDITIONER", ["alias"] = name },
    };

    static HttpResponseMessage Response(JsonNode r) =>
        new(HttpStatusCode.OK) { Content = new StringContent(new JsonObject { ["response"] = r }.ToJsonString(), Encoding.UTF8, "application/json") };

    static HttpResponseMessage Error(string code, HttpStatusCode status = HttpStatusCode.BadRequest) =>
        new(status) { Content = new StringContent(new JsonObject { ["error"] = new JsonObject { ["code"] = code } }.ToJsonString(), Encoding.UTF8, "application/json") };
}
