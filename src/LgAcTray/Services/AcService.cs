// The state of the units, read from LG and kept here: the tray, the panel and the shortcuts read and
// change it through this service. Every public method is called on the UI thread (the Changed event
// also arrives on it).

using System.Net.Http;
using LgAcTray.ThinQ;

namespace LgAcTray.Services;

public sealed class Unit(Device device)
{
    public Device Device { get; } = device;
    /// <summary>Null while the unit hasn't answered: Error says why.</summary>
    public AcState? State { get; set; }
    public string? Error { get; set; }
    /// <summary>What it accepts (modes, light...). Unknown until the profile is read.</summary>
    public Capabilities Capabilities { get; set; } = Capabilities.Unknown;
    public bool ProfileRead { get; set; }
}

public sealed class AcService
{
    readonly AppConfig _config;
    ThinQClient _client;
    readonly Dictionary<string, SemaphoreSlim> _locks = [];
    List<Unit> _units = [];
    DateTime _listedAt = DateTime.MinValue;
    Task? _reading;
    CancellationTokenSource? _reread;

    static readonly TimeSpan ListMaxAge = TimeSpan.FromMinutes(10);
    static readonly TimeSpan RereadAfter = TimeSpan.FromSeconds(4);

    readonly HttpClient? _demo;

    /// <param name="demo">Uses the fake API (DemoApi): nothing leaves the machine, no token is read.</param>
    public AcService(AppConfig config, bool demo = false)
    {
        _config = config;
        if (demo) _demo = new HttpClient(new DemoApi());
        _client = NewClient();
    }

    public bool IsDemo => _demo is not null;

    ThinQClient NewClient() => _demo is not null
        ? new(() => "demo", "demo", "https://demo.invalid", "BR", _demo)
        : new(() => CredentialStore.Get(), _config.ClientId, _config.BaseUrl, _config.Country);

    public IReadOnlyList<Unit> Units => _units;
    /// <summary>The failure of the last list read (token, network), or null.</summary>
    public string? GeneralError { get; private set; }
    public DateTime ReadAt { get; private set; } = DateTime.MinValue;
    public bool IsReading => _reading is { IsCompleted: false };
    public bool HasToken => IsDemo || CredentialStore.Get() is not null;

    /// <summary>Something changed: the list, a state, a failure.</summary>
    public event Action? Changed;

    void Notify() => Changed?.Invoke();

    // ── Reading ──────────────────────────────────────────────────────────────

    /// <summary>Reads the list (if stale) and the state of each unit. One read at a time.</summary>
    public Task RefreshAsync(bool reloadList = false)
    {
        if (IsReading) return _reading!;
        _reading = ReadAsync(reloadList);
        Notify();
        return _reading;
    }

    async Task ReadAsync(bool reloadList)
    {
        try
        {
            if (!HasToken)
            {
                _units = [];
                GeneralError = L.T("Salve o token do ThinQ nas configurações para começar.", "Save your ThinQ token in Settings to get started.");
                return;
            }
            if (reloadList || _units.Count == 0 || DateTime.Now - _listedAt > ListMaxAge)
            {
                var list = await _client.ListAsync();
                _units = list.Select(d => _units.FirstOrDefault(u => u.Device.Id == d.Id) is { } old && old.Device == d ? old : new Unit(d)).ToList();
                _listedAt = DateTime.Now;
            }
            GeneralError = null;
            await Task.WhenAll(_units.Select(async u =>
            {
                if (!u.ProfileRead) await ReadProfileAsync(u);
                try
                {
                    u.State = await _client.StateAsync(u.Device);
                    u.Error = null;
                }
                catch (AcException e)
                {
                    u.State = null;
                    u.Error = e.Message;
                }
            }));
            ReadAt = DateTime.Now;
        }
        catch (AcException e)
        {
            GeneralError = e.Message;
            Log.Error("read", e);
        }
        catch (Exception e)
        {
            GeneralError = L.T("Algo deu errado ao ler os ares-condicionados.", "Something went wrong reading the air conditioners.");
            Log.Error("read", e);
        }
        finally
        {
            _reading = null;
            Notify();
        }
    }

    /// <summary>
    /// Once per unit: what it accepts. The profile goes to the log as LG sent it (it says nothing
    /// about the user), to understand a unit that refuses something. A failure is tried again on the
    /// next read; meanwhile the unit gets the controls every unit has.
    /// </summary>
    async Task ReadProfileAsync(Unit u)
    {
        try
        {
            var raw = await _client.ProfileAsync(u.Device);
            u.Capabilities = Ac.ReadProfile(raw);
            u.ProfileRead = true;
            var c = u.Capabilities;
            Log.Info($"{u.Device.Name}: modes {string.Join("/", c.Modes.Select(Ac.ModeToApi))}, fan {string.Join("/", c.FanSpeeds.Select(Ac.FanToApi))}, swing {c.Swing}, light {c.Light}");
            Log.Info($"{u.Device.Name} profile: {raw?.ToJsonString()}");
        }
        catch (AcException e)
        {
            Log.Error($"{u.Device.Name}: profile", e);
        }
    }

    /// <summary>Reads again in a moment: the unit takes a while to show what it did.</summary>
    void ScheduleReread()
    {
        _reread?.Cancel();
        var cts = _reread = new CancellationTokenSource();
        _ = Task.Delay(RereadAfter, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) _ = RefreshAsync();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ── Changing ─────────────────────────────────────────────────────────────

    SemaphoreSlim Lock(string id)
    {
        if (!_locks.TryGetValue(id, out var l)) _locks[id] = l = new SemaphoreSlim(1, 1);
        return l;
    }

    /// <summary>Sends the change in steps and returns the state read afterwards. One change per unit at a time.</summary>
    public async Task<AcState> ApplyAsync(string id, Change m)
    {
        var u = _units.FirstOrDefault(x => x.Device.Id == id) ?? throw new AcException(L.T("Esse ar-condicionado não está mais na conta.", "That air conditioner is no longer on the account."));
        m = Ac.Fit(m, u.Capabilities);
        if (m.IsEmpty) throw new AcException(L.T("Nada para mudar.", "Nothing to change."));
        var l = Lock(id);
        await l.WaitAsync();
        try
        {
            await _client.ApplyAsync(u.Device, m);
            try
            {
                u.State = await _client.StateAsync(u.Device);
            }
            catch (AcException)
            {
                // Sent, but not read back: keep what it is expected to have done.
                if (u.State is not null) u.State = Ac.Apply(u.State, m);
            }
            u.Error = null;
            Log.Info($"{u.Device.Name}: {Describe(m)}");
            return u.State ?? new AcState();
        }
        catch (AcException e)
        {
            Log.Error($"{u.Device.Name}: {Describe(m)}", e);
            throw;
        }
        finally
        {
            l.Release();
            Notify();
            ScheduleReread();
        }
    }

    /// <summary>
    /// An action from the menu or a shortcut, on one unit (id or name) or on all of them (empty).
    /// Returns the result lines, one per unit, and whether everything worked.
    /// </summary>
    public async Task<(string Text, bool Ok)> RunAsync(ShortcutAction action, string? device)
    {
        try
        {
            if (_units.Count == 0 || _units.All(u => u.State is null)) await RefreshAsync();
            if (GeneralError is not null && _units.Count == 0) return (GeneralError, false);
            var chosen = Ac.Pick(_units.Select(u => u.Device).ToList(), device)
                .Select(d => _units.First(u => u.Device.Id == d.Id)).ToList();

            // Toggle: if any of the chosen units is on, turn them all off; otherwise turn them all on.
            var anyOn = chosen.Any(u => u.State?.On == true);
            var results = await Task.WhenAll(chosen.Select(async u =>
            {
                var m = action switch
                {
                    ShortcutAction.Toggle => new Change { Power = !anyOn },
                    ShortcutAction.TurnOn => new Change { Power = true },
                    ShortcutAction.TurnOff => new Change { Power = false },
                    ShortcutAction.Sleep => Ac.FromScene(Scene.Sleep),
                    ShortcutAction.QuickCool => Ac.FromScene(Scene.QuickCool),
                    ShortcutAction.Eco => Ac.FromScene(Scene.Eco),
                    ShortcutAction.TempUp => new Change { Temperature = Ac.Clamp((u.State?.Target ?? 24) + 1) },
                    ShortcutAction.TempDown => new Change { Temperature = Ac.Clamp((u.State?.Target ?? 24) - 1) },
                    _ => new Change(),
                };
                if (m.IsEmpty) return (Text: "", Ok: true);
                try
                {
                    var e = await ApplyAsync(u.Device.Id, m);
                    return (Text: Ac.Summary(u.Device.Name, e), Ok: true);
                }
                catch (AcException e)
                {
                    return (Text: $"{u.Device.Name}: {e.Message}", Ok: false);
                }
            }));
            return (string.Join("\n", results.Select(r => r.Text).Where(t => t.Length > 0)), results.All(r => r.Ok));
        }
        catch (AcException e)
        {
            return (e.Message, false);
        }
    }

    // ── The token ────────────────────────────────────────────────────────────

    static string NoTokenInDemo => L.T("No modo demonstração o token não é usado.", "The token isn't used in demo mode.");

    /// <summary>Tests the token with the device list, without storing anything. Returns the units found.</summary>
    public async Task<List<Device>> TestTokenAsync(string token)
    {
        if (IsDemo) throw new AcException(NoTokenInDemo);
        var test = new ThinQClient(() => token, _config.ClientId, _config.BaseUrl, _config.Country);
        return await test.ListAsync();
    }

    public async Task SaveTokenAsync(string? token)
    {
        if (IsDemo) throw new AcException(NoTokenInDemo);
        if (string.IsNullOrWhiteSpace(token)) CredentialStore.Delete();
        else CredentialStore.Set(token.Trim());
        _client = NewClient();
        _units = [];
        _listedAt = DateTime.MinValue;
        Notify();
        await RefreshAsync(reloadList: true);
    }

    // ── Text ─────────────────────────────────────────────────────────────────

    /// <summary>The tray tooltip (Windows cuts it at 127 characters).</summary>
    public string Tooltip()
    {
        string s;
        if (GeneralError is not null && _units.Count == 0) s = $"{L.App} — {GeneralError}";
        else if (_units.Count == 0) s = L.App;
        else s = string.Join("\n", _units.Select(u => u.State is { } e ? Ac.Summary(u.Device.Name, e) : $"{u.Device.Name}: {L.T("sem resposta", "not responding")}"));
        if (IsDemo) s = L.T("[Demonstração] ", "[Demo] ") + s;
        return s.Length <= 127 ? s : s[..126] + "…";
    }

    /// <summary>The change for the log (always in English, with the API values).</summary>
    static string Describe(Change m)
    {
        var p = new List<string>();
        if (m.Power is { } on) p.Add(on ? "turn on" : "turn off");
        if (m.Mode is { } mode) p.Add($"mode {Ac.ModeToApi(mode)}");
        if (m.Temperature is { } t) p.Add($"{t} °C");
        if (m.FanSpeed is { } v) p.Add($"fan {Ac.FanToApi(v)}");
        if (m.Swing is { } a) p.Add($"swing {(a ? "on" : "off")}");
        if (m.Light is { } l) p.Add($"light {(l ? "on" : "off")}");
        if (m.OffAfterMinutes is { } n) p.Add($"timer {n} min");
        return string.Join(", ", p);
    }
}
