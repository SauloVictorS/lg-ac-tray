// The LG air conditioner through the ThinQ Connect API: only the pure part (no network). Reading the
// device list and the state, building the commands, the scenes and the phrases. Tested in
// tests/LgAcTray.Tests/AcTests.cs.
//
// The property names come from the RAC_0B0001_WW profile of the ThinQ Connect API:
// - power: operation.airConOperationMode (POWER_ON, POWER_OFF)
// - mode: airConJobMode.currentJobMode (COOL, HEAT, AIR_DRY, FAN, AUTO; each unit lists its own)
// - temperature: temperature.targetTemperature (16 to 30 °C, in 0.5 steps)
// - fan speed: airFlow.windStrength (LOW, MID, HIGH, AUTO)
// - swing: windDirection.rotateUpDown (bool)
// - display light: display.light (ON, OFF)
// - turn off after: sleepTimer (relativeHourToStop, relativeMinuteToStop; UNSET cancels)
//
// What each unit accepts comes from GET /devices/{id}/profile: every property has "mode" (r, w) and,
// for enums, "value": {"r": [...], "w": [...]}. Heat, for example, only exists on heat pumps, and
// some units show the display light but don't let it be switched (ReadProfile).
//
// What is known about how the API behaves (learned by the lg-ac-desktop project, MIT, which uses the
// same API): the unit beeps once per command, so changes go in a single body (Merge); codes 2208 and
// 2209 are transient (unit busy) and are worth a retry; sending "turn on" to a unit that is already
// on makes LG reject the whole command (2302); changing the mode makes the unit go back to the
// temperature and fan speed stored for that mode, so the mode goes first, on its own (Steps).

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace LgAcTray.ThinQ;

public sealed record Device(string Id, string Name);

/// <summary>In the order the UI shows them.</summary>
public enum Mode { Cool, Heat, Dry, Fan, Auto }

public enum FanSpeed { Low, Mid, High, Auto }

public enum Scene { Sleep, QuickCool, Eco }

/// <summary>What the unit accepts (from GET /devices/{id}/profile).</summary>
public sealed record Capabilities
{
    public IReadOnlyList<Mode> Modes { get; init; } = [Mode.Cool, Mode.Dry, Mode.Fan];
    public IReadOnlyList<FanSpeed> FanSpeeds { get; init; } = [FanSpeed.Low, FanSpeed.Mid, FanSpeed.High, FanSpeed.Auto];
    public bool Swing { get; init; } = true;
    public bool Light { get; init; } = true;

    /// <summary>The profile hasn't been read (or couldn't be): what every unit has.</summary>
    public static readonly Capabilities Unknown = new();
}

/// <summary>What the unit is doing now (from GET /devices/{id}/state).</summary>
public sealed record AcState
{
    public bool On { get; init; }
    public Mode? Mode { get; init; }
    public double? Target { get; init; }
    public double? Current { get; init; }
    public FanSpeed? FanSpeed { get; init; }
    public bool? Swing { get; init; }
    public bool? Light { get; init; }
    /// <summary>Minutes until it turns off by itself, if set.</summary>
    public int? OffInMinutes { get; init; }
    public bool Fault { get; init; }
}

/// <summary>What to change. A null field = leave it alone.</summary>
public sealed record Change
{
    /// <summary>true turns on, false turns off.</summary>
    public bool? Power { get; init; }
    public Mode? Mode { get; init; }
    public double? Temperature { get; init; }
    public FanSpeed? FanSpeed { get; init; }
    public bool? Swing { get; init; }
    public bool? Light { get; init; }
    /// <summary>Turn off by itself in N minutes; 0 cancels.</summary>
    public int? OffAfterMinutes { get; init; }

    public bool IsEmpty => this == new Change();

    /// <summary>This change with the other one on top (the other one wins).</summary>
    public Change With(Change o) => new()
    {
        Power = o.Power ?? Power,
        Mode = o.Mode ?? Mode,
        Temperature = o.Temperature ?? Temperature,
        FanSpeed = o.FanSpeed ?? FanSpeed,
        Swing = o.Swing ?? Swing,
        Light = o.Light ?? Light,
        OffAfterMinutes = o.OffAfterMinutes ?? OffAfterMinutes,
    };
}

public static class Ac
{
    public const double MinC = 16.0;
    public const double MaxC = 30.0;
    public const double StepC = 0.5;
    /// <summary>Up to 24 h, like the ThinQ app.</summary>
    public const int MaxTimerMinutes = 24 * 60;
    /// <summary>The "turn off after" minutes the UI offers (0 is "Never").</summary>
    public static readonly int[] TimerOptionsMinutes = [0, 30, 60, 120, 240, 480];

    // ── The device list ──────────────────────────────────────────────────────

    /// <summary>The air conditioners in the GET /devices response.</summary>
    public static List<Device> Devices(JsonNode? list)
    {
        var r = new List<Device>();
        if (list is not JsonArray arr) return r;
        foreach (var d in arr)
        {
            if (Str(d?["deviceInfo"]?["deviceType"]) != "DEVICE_AIR_CONDITIONER") continue;
            var id = Str(d?["deviceId"]);
            if (string.IsNullOrEmpty(id)) continue;
            var name = Str(d?["deviceInfo"]?["alias"]);
            r.Add(new Device(id, string.IsNullOrWhiteSpace(name) ? L.App : name));
        }
        return r;
    }

    /// <summary>Lowercase and without accents, to compare names.</summary>
    public static string Normalize(string s)
    {
        var d = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    // Device names are written by the user, in Portuguese or English: both sets of words count.
    static readonly string[] StopWords = ["ar", "o", "a", "do", "da", "de", "condicionado", "ar-condicionado", "the", "air", "conditioner", "ac"];
    static readonly string[] AllWords = ["all", "todos", "todos os dois", "os dois", "ambos", "both", "os ares", "tudo", "everything"];

    static List<string> Words(string s) =>
        System.Text.RegularExpressions.Regex.Split(Normalize(s), @"[^\p{L}\p{Nd}-]+")
            .Where(w => w.Length > 0 && !StopWords.Contains(w))
            .ToList();

    /// <summary>
    /// Which devices the request means: by name ("bedroom", "Office AC"), "all" / "both", or the
    /// only one there is. Empty with more than one: all of them (shortcuts and the menu act on all).
    /// </summary>
    public static List<Device> Pick(IReadOnlyList<Device> list, string? request)
    {
        if (list.Count == 0) throw new AcException(L.T("Nenhum ar-condicionado na conta ThinQ.", "No air conditioners on the ThinQ account."));
        var p = request?.Trim();
        if (string.IsNullOrEmpty(p)) return list.ToList();
        var n = Normalize(p);
        if (AllWords.Contains(n)) return list.ToList();
        var said = Words(p);
        var found = list.Where(a =>
        {
            if (a.Id == p || Normalize(a.Name) == n) return true;
            var ofName = Words(a.Name);
            return said.Count > 0 && said.All(w => ofName.Any(x => x.StartsWith(w) || w.StartsWith(x)));
        }).ToList();
        if (found.Count == 0)
        {
            var names = string.Join(", ", list.Select(a => $"\"{a.Name}\""));
            throw new AcException(L.T($"Nenhum ar-condicionado chamado \"{p}\". A conta tem {names}.", $"No air conditioner named \"{p}\". The account has {names}."));
        }
        return found;
    }

    // ── The state ────────────────────────────────────────────────────────────

    public static AcState ReadState(JsonNode? v)
    {
        var st = v?["sleepTimer"];
        int? offIn = Str(st?["relativeStopTimer"]) == "SET"
            ? Int(st?["relativeHourToStop"]) * 60 + Int(st?["relativeMinuteToStop"])
            : null;
        // Celsius: the temperature block, or the C item of temperatureInUnits.
        JsonNode? inC = (v?["temperatureInUnits"] as JsonArray)?.FirstOrDefault(t => Str(t?["unit"]) == "C");
        var t = Str(v?["temperature"]?["unit"]) == "C" || inC is null ? v?["temperature"] : inC;
        var light = Str(v?["display"]?["light"]);
        return new AcState
        {
            On = Str(v?["operation"]?["airConOperationMode"]) == "POWER_ON",
            Mode = ModeFromApi(Str(v?["airConJobMode"]?["currentJobMode"])),
            Target = Num(t?["targetTemperature"]),
            Current = Num(t?["currentTemperature"]),
            FanSpeed = FanFromApi(Str(v?["airFlow"]?["windStrength"])),
            Swing = Bool(v?["windDirection"]?["rotateUpDown"]),
            Light = light is null ? null : light == "ON",
            OffInMinutes = offIn,
            Fault = Str(v?["runState"]?["currentState"]) == "ERROR",
        };
    }

    public static Mode? ModeFromApi(string? m) => m switch
    {
        "COOL" => ThinQ.Mode.Cool,
        "HEAT" => ThinQ.Mode.Heat,
        "FAN" => ThinQ.Mode.Fan,
        "AIR_DRY" => ThinQ.Mode.Dry,
        "AUTO" => ThinQ.Mode.Auto,
        _ => null,
    };

    public static string ModeToApi(Mode m) => m switch
    {
        ThinQ.Mode.Cool => "COOL",
        ThinQ.Mode.Heat => "HEAT",
        ThinQ.Mode.Fan => "FAN",
        ThinQ.Mode.Auto => "AUTO",
        _ => "AIR_DRY",
    };

    // ── The profile ──────────────────────────────────────────────────────────

    /// <summary>
    /// What the unit accepts, from the GET /devices/{id}/profile response: the modes and fan speeds it
    /// lets be written, and whether the swing and the display light can be switched. A profile without
    /// any known mode is not trusted (Unknown).
    /// </summary>
    public static Capabilities ReadProfile(JsonNode? profile)
    {
        var p = profile?["property"];
        if (p is JsonArray a) p = a.FirstOrDefault();
        if (p is not JsonObject) return Capabilities.Unknown;
        var modes = Writable(p["airConJobMode"]?["currentJobMode"])
            .Select(ModeFromApi).OfType<Mode>().Distinct().Order().ToList();
        if (modes.Count == 0) return Capabilities.Unknown;
        var fans = Writable(p["airFlow"]?["windStrength"])
            .Select(FanFromApi).OfType<FanSpeed>().Distinct().Order().ToList();
        var light = Writable(p["display"]?["light"]);
        return new Capabilities
        {
            Modes = modes,
            FanSpeeds = fans.Count > 0 ? fans : Capabilities.Unknown.FanSpeeds,
            Swing = IsWritable(p["windDirection"]?["rotateUpDown"]),
            Light = light.Contains("ON") && light.Contains("OFF"),
        };
    }

    static bool IsWritable(JsonNode? prop) =>
        prop?["mode"] is JsonArray m && m.Any(x => Str(x) == "w");

    /// <summary>The values an enum property accepts in a command (empty if it can't be written).</summary>
    static List<string> Writable(JsonNode? prop) =>
        IsWritable(prop) && prop?["value"]?["w"] is JsonArray w
            ? w.Select(Str).OfType<string>().ToList()
            : [];

    /// <summary>The change without what the unit doesn't accept (a scene asks for a dark display, say).</summary>
    public static Change Fit(Change m, Capabilities c) => m with
    {
        Mode = m.Mode is { } x && !c.Modes.Contains(x) ? null : m.Mode,
        FanSpeed = m.FanSpeed is { } f && !c.FanSpeeds.Contains(f) ? null : m.FanSpeed,
        Swing = c.Swing ? m.Swing : null,
        Light = c.Light ? m.Light : null,
    };

    public static FanSpeed? FanFromApi(string? v) => v switch
    {
        "LOW" => ThinQ.FanSpeed.Low,
        "MID" => ThinQ.FanSpeed.Mid,
        "HIGH" => ThinQ.FanSpeed.High,
        "AUTO" => ThinQ.FanSpeed.Auto,
        _ => null,
    };

    public static string FanToApi(FanSpeed v) => v switch
    {
        ThinQ.FanSpeed.Low => "LOW",
        ThinQ.FanSpeed.Mid => "MID",
        ThinQ.FanSpeed.High => "HIGH",
        _ => "AUTO",
    };

    /// <summary>The temperature within the range and on the unit's step; out of range is rejected.</summary>
    public static double Temperature(double t)
    {
        if (!double.IsFinite(t) || t < MinC || t > MaxC)
            throw new AcException(L.T($"O ar vai de {MinC:0} a {MaxC:0} °C.", $"The unit goes from {MinC:0} to {MaxC:0} °C."));
        return Math.Round(t / StepC, MidpointRounding.AwayFromZero) * StepC;
    }

    /// <summary>Clamps to the range and the step (for the − and + buttons).</summary>
    public static double Clamp(double t) =>
        Math.Clamp(Math.Round(t / StepC, MidpointRounding.AwayFromZero) * StepC, MinC, MaxC);

    // ── The scenes ───────────────────────────────────────────────────────────

    /// <summary>
    /// Sleep: 25 °C, low fan, swing stopped, display off and turns off in 8 h. Quick cool: the
    /// coldest, high fan, swing on. Eco: 26 °C and low fan. All of them turn on and cool.
    /// </summary>
    public static Change FromScene(Scene s)
    {
        var b = new Change { Power = true, Mode = ThinQ.Mode.Cool };
        return s switch
        {
            Scene.Sleep => b with { Temperature = 25, FanSpeed = ThinQ.FanSpeed.Low, Swing = false, Light = false, OffAfterMinutes = 8 * 60 },
            Scene.QuickCool => b with { Temperature = MinC, FanSpeed = ThinQ.FanSpeed.High, Swing = true },
            _ => b with { Temperature = 26, FanSpeed = ThinQ.FanSpeed.Low },
        };
    }

    /// <summary>The scene whose values the unit has now, or null.</summary>
    public static Scene? ActiveScene(AcState e, Capabilities? c = null)
    {
        if (!e.On) return null;
        foreach (var s in new[] { Scene.Sleep, Scene.QuickCool, Scene.Eco })
        {
            var w = Fit(FromScene(s), c ?? Capabilities.Unknown);
            if (e.Mode == w.Mode && e.Target == w.Temperature && e.FanSpeed == w.FanSpeed
                && (w.Swing is null || e.Swing == w.Swing) && (w.Light is null || e.Light == w.Light))
                return s;
        }
        return null;
    }

    /// <summary>The state after the change, as the unit should end up (the UI answers before it does).</summary>
    public static AcState Apply(AcState s, Change m) => s with
    {
        On = m.Power ?? s.On,
        Mode = m.Mode ?? s.Mode,
        Target = m.Temperature is { } t ? Clamp(t) : s.Target,
        FanSpeed = m.FanSpeed ?? s.FanSpeed,
        Swing = m.Swing ?? s.Swing,
        Light = m.Light ?? s.Light,
        OffInMinutes = m.OffAfterMinutes is { } n ? (n > 0 ? n : null) : s.OffInMinutes,
    };

    // ── The commands ─────────────────────────────────────────────────────────

    /// <summary>
    /// The POST /devices/{id}/control bodies, one per property, in the right order: turn on before
    /// changing the rest (when off, the API rejects it), turn off last.
    /// </summary>
    public static List<JsonObject> Commands(Change m)
    {
        var v = new List<JsonObject>();
        if (m.Power == true) v.Add(Obj("operation", "airConOperationMode", "POWER_ON"));
        if (m.Mode is { } mode) v.Add(Obj("airConJobMode", "currentJobMode", ModeToApi(mode)));
        if (m.Temperature is { } t) v.Add(Obj("temperature", "targetTemperature", t));
        if (m.FanSpeed is { } w) v.Add(Obj("airFlow", "windStrength", FanToApi(w)));
        if (m.Swing is { } a) v.Add(Obj("windDirection", "rotateUpDown", a));
        if (m.Light is { } l) v.Add(Obj("display", "light", l ? "ON" : "OFF"));
        if (m.OffAfterMinutes is { } n)
        {
            v.Add(n == 0
                ? Obj("sleepTimer", "relativeStopTimer", "UNSET")
                : new JsonObject { ["sleepTimer"] = new JsonObject { ["relativeHourToStop"] = n / 60, ["relativeMinuteToStop"] = n % 60 } });
        }
        if (m.Power == false) v.Add(Obj("operation", "airConOperationMode", "POWER_OFF"));
        return v;
    }

    /// <summary>
    /// The change in steps, the way the unit accepts it:
    /// - "turn on" to a unit that is already on (or "turn off" to one already off) is dropped;
    /// - with a mode change plus temperature or fan speed: the mode goes first, on its own (with the
    ///   "turn on", if any); then the temperature and the rest; the fan speed in a step of its own;
    ///   the "turn off" last.
    /// </summary>
    public static List<Change> Steps(Change m, bool? onNow)
    {
        if (m.Power is not null && m.Power == onNow) m = m with { Power = null };
        var restAfterMode = m.Temperature is not null || m.FanSpeed is not null;
        if (m.Mode is null || !restAfterMode) return m.IsEmpty ? [] : [m];
        var first = new Change { Power = m.Power == true ? true : null, Mode = m.Mode };
        var middle = m with { Power = null, Mode = null, FanSpeed = null };
        var fan = new Change { FanSpeed = m.FanSpeed };
        var turnOff = new Change { Power = m.Power == false ? false : null };
        return new[] { first, middle, fan, turnOff }.Where(e => !e.IsEmpty).ToList();
    }

    /// <summary>The commands in a single body ({resource: {key: value}} merged): one beep instead of several.</summary>
    public static JsonObject Merge(IEnumerable<JsonObject> parts)
    {
        var all = new JsonObject();
        foreach (var p in parts)
            foreach (var (resource, values) in p)
            {
                if (all[resource] is not JsonObject target) all[resource] = target = new JsonObject();
                if (values is JsonObject vs)
                    foreach (var (k, x) in vs) target[k] = x?.DeepClone();
            }
        return all;
    }

    /// <summary>The unit got the command but didn't do it (2208) or was slow (2209): worth retrying.</summary>
    public static bool IsTransient(string? code) => code is "2208" or "2209";

    /// <summary>The ThinQ API errors as phrases (the codes from the official SDK).</summary>
    public static string ApiError(int status, JsonNode? body)
    {
        var code = Str(body?["error"]?["code"]) ?? "";
        return code switch
        {
            "1103" or "1102" or "1218" or "1302" => L.T("A LG recusou o token do ThinQ: crie um novo em connect-pat.lgthinq.com.", "LG rejected the ThinQ token: create a new one at connect-pat.lgthinq.com."),
            "1306" => L.T("A LG limita as chamadas: espere um minuto e tente de novo.", "LG is limiting requests: wait a minute and try again."),
            "1307" => L.T("A LG diz que o país não combina com a conta.", "LG says the country doesn't match the account."),
            "1308" => L.T("O token não tem permissão para controlar este aparelho: crie um que permita controlar dispositivos.", "The token isn't allowed to control this unit: create one with permission to control devices."),
            "1222" => L.T("O aparelho está sem conexão: veja o Wi-Fi dele no app ThinQ.", "The unit is offline: check its Wi-Fi in the ThinQ app."),
            "2201" => L.T("Este aparelho não tem essa função.", "This unit doesn't have that feature."),
            "2207" => L.T("O aparelho não aceita esse comando (pelo menos não agora, neste modo).", "The unit doesn't accept that command (at least not now, in this mode)."),
            "2208" => L.T("O aparelho não aceitou o comando, mesmo tentando de novo: tente em instantes.", "The unit didn't accept the command, even after retrying: try again in a moment."),
            "2209" => L.T("O aparelho está respondendo devagar: tente em instantes.", "The unit is responding slowly: try again in a moment."),
            "2301" => L.T("O controle remoto está desligado neste aparelho: ligue no app ThinQ.", "Remote control is disabled on this unit: enable it in the ThinQ app."),
            "2302" => L.T("O aparelho já está nesse estado.", "The unit is already in that state."),
            "2303" => L.T("O aparelho está com defeito: veja no app ThinQ.", "The unit has a fault: check the ThinQ app."),
            "2304" => L.T("O aparelho está desligado: ligue primeiro.", "The unit is off: turn it on first."),
            "2305" => L.T("Não dá nesse modo.", "Not available in this mode."),
            _ when status == 401 => L.T("A LG recusou o pedido (401).", "LG rejected the request (401)."),
            _ => $"{L.T("A LG respondeu", "LG responded")} {status} {code} {Str(body?["error"]?["message"])}".Trim(),
        };
    }

    // ── The words ────────────────────────────────────────────────────────────

    public static string ModeName(Mode m) => m switch
    {
        ThinQ.Mode.Cool => L.T("Resfriar", "Cool"),
        ThinQ.Mode.Heat => L.T("Aquecer", "Heat"),
        ThinQ.Mode.Dry => L.T("Desumidificar", "Dry"),
        ThinQ.Mode.Auto => L.T("Automático", "Auto"),
        _ => L.T("Ventilar", "Fan"),
    };

    public static string FanName(FanSpeed v) => v switch
    {
        ThinQ.FanSpeed.Low => L.T("Baixo", "Low"),
        ThinQ.FanSpeed.Mid => L.T("Médio", "Medium"),
        ThinQ.FanSpeed.High => L.T("Alto", "High"),
        _ => L.T("Automático", "Auto"),
    };

    public static string SceneName(Scene s) => s switch
    {
        Scene.Sleep => L.T("Dormir", "Sleep"),
        Scene.QuickCool => L.T("Gelar rápido", "Quick cool"),
        _ => L.T("Econômico", "Eco"),
    };

    public static string SceneHint(Scene s) => s switch
    {
        Scene.Sleep => L.T("25 °C, vento baixo, visor apagado, desliga em 8 h", "25 °C, low fan, display off, turns off in 8 h"),
        Scene.QuickCool => L.T("O mais frio, vento alto, aleta mexendo", "Coldest setting, high fan, swing on"),
        _ => L.T("26 °C, vento baixo", "26 °C, low fan"),
    };

    /// <summary>"23,5 °C" (or "23.5 °C" in English), "24 °C", "—".</summary>
    public static string Degrees(double? t)
    {
        if (t is not { } v || !double.IsFinite(v)) return "—";
        var r = Math.Round(v * 2, MidpointRounding.AwayFromZero) / 2;
        if (r % 1 == 0) return $"{r:0} °C";
        var s = r.ToString("0.0", CultureInfo.InvariantCulture);
        return (L.En ? s : s.Replace('.', ',')) + " °C";
    }

    /// <summary>"1 h 30 min", "45 min", "8 h".</summary>
    public static string Duration(int minutes) => (minutes / 60, minutes % 60) switch
    {
        (0, var m) => $"{m} min",
        (var h, 0) => $"{h} h",
        var (h, m) => $"{h} h {m} min",
    };

    /// <summary>The line under "On": what the unit is doing now.</summary>
    public static string Activity(AcState e)
    {
        var p = new List<string>();
        if (e.Mode == ThinQ.Mode.Fan) p.Add(L.T("Só ventilando", "Fan only"));
        else if (e.Mode == ThinQ.Mode.Dry) p.Add(e.Target is null ? L.T("Desumidificando", "Drying") : L.T($"Desumidificando, {Degrees(e.Target)}", $"Drying, {Degrees(e.Target)}"));
        else if (e.Mode == ThinQ.Mode.Heat) p.Add(e.Target is null ? L.T("Aquecendo", "Heating") : L.T($"Aquecendo até {Degrees(e.Target)}", $"Heating to {Degrees(e.Target)}"));
        else if (e.Mode == ThinQ.Mode.Auto) p.Add(e.Target is null ? L.T("Automático", "Auto") : L.T($"Automático, {Degrees(e.Target)}", $"Auto, {Degrees(e.Target)}"));
        else p.Add(e.Target is null ? L.T("Resfriando", "Cooling") : L.T($"Resfriando até {Degrees(e.Target)}", $"Cooling to {Degrees(e.Target)}"));
        if (e.FanSpeed is { } v)
        {
            var fan = FanName(v).ToLowerInvariant();
            p.Add(L.T($"vento {fan}", $"{fan} fan"));
        }
        if (e.OffInMinutes is { } n) p.Add(TurnsOffIn(n));
        return string.Join(" · ", p);
    }

    /// <summary>"turns off in 1 h 30 min".</summary>
    public static string TurnsOffIn(int minutes) => L.T($"desliga em {Duration(minutes)}", $"turns off in {Duration(minutes)}");

    /// <summary>A short line about the unit (tray tooltip and notifications).</summary>
    public static string Summary(string name, AcState e)
    {
        var s = $"{name}: {(e.On ? L.T("ligado", "on") : L.T("desligado", "off"))}";
        if (e.On && e.Target is not null) s += $", {Degrees(e.Target)}";
        if (e.Current is not null) s += L.T($" (amb. {Degrees(e.Current)})", $" (room {Degrees(e.Current)})");
        if (e.Fault) s += L.T(" — com falha", " — fault");
        return s;
    }

    // ── JSON ─────────────────────────────────────────────────────────────────

    static JsonObject Obj(string resource, string key, JsonNode value) =>
        new() { [resource] = new JsonObject { [key] = value } };

    static string? Str(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    static double? Num(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

    static int Int(JsonNode? n) => (int)(Num(n) ?? 0);

    static bool? Bool(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
}

/// <summary>An error with a phrase for the user.</summary>
public sealed class AcException(string message, string code = "") : Exception(message)
{
    public string Code { get; } = code;
}
