// The settings in %APPDATA%\LgAcTray\config.json: the installation's client id, the shortcuts, the
// account region and the language. Nothing secret here (the token lives in the Credential Manager).
// Files written by older versions (with Portuguese keys) are migrated when loaded.

using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using LgAcTray.ThinQ;

namespace LgAcTray.Services;

/// <summary>What a shortcut (or menu item) does.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ShortcutAction>))]
public enum ShortcutAction
{
    Panel,
    Toggle,
    TurnOn,
    TurnOff,
    Sleep,
    QuickCool,
    Eco,
    TempUp,
    TempDown,
}

public sealed class Shortcut
{
    /// <summary>The keys, like "Ctrl+Alt+A" (names from the System.Windows.Input.Key enum).</summary>
    public string Keys { get; set; } = "";
    public ShortcutAction Action { get; set; }
    /// <summary>The device id or name; empty = all.</summary>
    public string? Device { get; set; }
}

public sealed class AppConfig
{
    /// <summary>The Focus value that shows every card side by side.</summary>
    public const string AllDevices = "all";

    public string ClientId { get; set; } = "";
    /// <summary>ThinQ account region: AIC (Americas), EIC (Europe), KIC (Asia).</summary>
    public string BaseUrl { get; set; } = "https://api-aic.lgthinq.com";
    public string Country { get; set; } = "BR";
    /// <summary>How often the state is read in the background.</summary>
    public int RefreshIntervalSeconds { get; set; } = 120;
    /// <summary>The device the panel shows (AllDevices shows the cards side by side).</summary>
    public string Focus { get; set; } = AllDevices;
    /// <summary>The UI language: "auto" (the Windows one), "pt" or "en".</summary>
    public string Language { get; set; } = "auto";
    public List<Shortcut> Shortcuts { get; set; } =
    [
        new() { Keys = "Ctrl+Alt+A", Action = ShortcutAction.Panel },
        new() { Keys = "Ctrl+Alt+Shift+A", Action = ShortcutAction.TurnOff },
    ];

    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LgAcTray");

    static string FilePath => Path.Combine(Folder, "config.json");

    public static AppConfig Load()
    {
        AppConfig c;
        var migrated = false;
        try
        {
            c = File.Exists(FilePath) ? Parse(File.ReadAllText(FilePath), out migrated) : new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Error("config.json unreadable; using the defaults", e);
            c = new();
        }
        if (string.IsNullOrWhiteSpace(c.ClientId))
        {
            c.ClientId = ThinQClient.NewClientId();
            migrated = true;
        }
        if (migrated) c.Save();
        c.RefreshIntervalSeconds = Math.Clamp(c.RefreshIntervalSeconds, 30, 3600);
        return c;
    }

    /// <summary>Reads the file's text, migrating the keys of older versions (migrated says so).</summary>
    internal static AppConfig Parse(string json, out bool migrated)
    {
        migrated = false;
        if (JsonNode.Parse(json) is not JsonObject o) return new();
        migrated = MigrateLegacy(o);
        return o.Deserialize<AppConfig>(Opts) ?? new();
    }

    // Older versions wrote the keys and the shortcut actions in Portuguese.
    static readonly Dictionary<string, string> LegacyKeys = new()
    {
        ["pais"] = "country",
        ["intervaloSegundos"] = "refreshIntervalSeconds",
        ["foco"] = "focus",
        ["idioma"] = "language",
        ["atalhos"] = "shortcuts",
    };

    static readonly Dictionary<string, string> LegacyShortcutKeys = new()
    {
        ["teclas"] = "keys",
        ["acao"] = "action",
        ["aparelho"] = "device",
    };

    static readonly Dictionary<string, ShortcutAction> LegacyActions = new()
    {
        ["Painel"] = ShortcutAction.Panel,
        ["Alternar"] = ShortcutAction.Toggle,
        ["Ligar"] = ShortcutAction.TurnOn,
        ["Desligar"] = ShortcutAction.TurnOff,
        ["Dormir"] = ShortcutAction.Sleep,
        ["Gelar"] = ShortcutAction.QuickCool,
        ["Eco"] = ShortcutAction.Eco,
        ["Mais"] = ShortcutAction.TempUp,
        ["Menos"] = ShortcutAction.TempDown,
    };

    static bool MigrateLegacy(JsonObject o)
    {
        var changed = Rename(o, LegacyKeys);
        if (o["focus"] is JsonValue f && f.TryGetValue<string>(out var focus) && focus == "todos")
        {
            o["focus"] = AllDevices;
            changed = true;
        }
        if (o["shortcuts"] is JsonArray list)
        {
            foreach (var s in list.OfType<JsonObject>())
            {
                changed |= Rename(s, LegacyShortcutKeys);
                if (s["action"] is JsonValue a && a.TryGetValue<string>(out var action) && LegacyActions.TryGetValue(action, out var now) && now.ToString() != action)
                {
                    s["action"] = now.ToString();
                    changed = true;
                }
            }
        }
        return changed;
    }

    static bool Rename(JsonObject o, Dictionary<string, string> keys)
    {
        var changed = false;
        foreach (var (old, now) in keys)
        {
            if (!o.TryGetPropertyValue(old, out var value)) continue;
            o.Remove(old);
            if (!o.ContainsKey(now)) o[now] = value;
            changed = true;
        }
        return changed;
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Opts));
        File.Move(tmp, FilePath, overwrite: true);
    }
}
