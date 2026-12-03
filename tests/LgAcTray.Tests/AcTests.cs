// The pure air conditioner logic (ThinQ/Ac.cs): no network, no device.

using System.Text.Json.Nodes;
using LgAcTray.Services;
using LgAcTray.ThinQ;

namespace LgAcTray.Tests;

[Collection(LanguageTests.Collection)]
public class AcTests
{
    // The phrases checked here are the Portuguese ones.
    public AcTests() => L.Current = UiLanguage.Pt;

    static List<Device> List() => Ac.Devices(JsonNode.Parse("""
        [
          { "deviceId": "q1", "deviceInfo": { "deviceType": "DEVICE_AIR_CONDITIONER", "alias": "Ar do Quarto" } },
          { "deviceId": "w1", "deviceInfo": { "deviceType": "DEVICE_WASHER", "alias": "Lavadora" } },
          { "deviceId": "e1", "deviceInfo": { "deviceType": "DEVICE_AIR_CONDITIONER", "alias": "Ar Escritório" } }
        ]
        """));

    [Fact]
    public void Only_the_accounts_air_conditioners()
    {
        Assert.Equal(["Ar do Quarto", "Ar Escritório"], List().Select(d => d.Name));
    }

    [Theory]
    [InlineData("quarto", "q1")]
    [InlineData("ar do quarto", "q1")]
    [InlineData("escritorio", "e1")]
    [InlineData("Ar Escritório", "e1")]
    [InlineData("e1", "e1")]
    [InlineData("todos", "q1,e1")]
    [InlineData("os dois", "q1,e1")]
    [InlineData("", "q1,e1")]
    [InlineData(null, "q1,e1")]
    public void Finds_by_name(string? request, string expected)
    {
        Assert.Equal(expected, string.Join(",", Ac.Pick(List(), request).Select(d => d.Id)));
    }

    [Fact]
    public void Unknown_name_lists_the_existing_ones()
    {
        var e = Assert.Throws<AcException>(() => Ac.Pick(List(), "sala"));
        Assert.Contains("\"Ar do Quarto\"", e.Message);
        Assert.Throws<AcException>(() => Ac.Pick([], null));
    }

    [Fact]
    public void Reads_the_state()
    {
        var e = Ac.ReadState(JsonNode.Parse("""
            {
              "runState": { "currentState": "NORMAL" },
              "airConJobMode": { "currentJobMode": "COOL" },
              "temperature": { "currentTemperature": 26, "targetTemperature": 21, "unit": "C" },
              "temperatureInUnits": [
                { "currentTemperature": 26, "targetTemperature": 21, "unit": "C" },
                { "currentTemperature": 78, "targetTemperature": 70, "unit": "F" }
              ],
              "airFlow": { "windStrength": "HIGH" },
              "windDirection": { "rotateUpDown": true },
              "operation": { "airConOperationMode": "POWER_OFF" }
            }
            """));
        Assert.False(e.On);
        Assert.Equal(26.0, e.Current);
        Assert.Equal(21.0, e.Target);
        Assert.Equal(Mode.Cool, e.Mode);
        Assert.Equal(FanSpeed.High, e.FanSpeed);
        Assert.True(e.Swing);
        Assert.Null(e.Light);
        Assert.Equal("Ar do Quarto: desligado (amb. 26 °C)", Ac.Summary("Ar do Quarto", e));
    }

    [Fact]
    public void Fahrenheit_temperature_uses_the_celsius_item()
    {
        var e = Ac.ReadState(JsonNode.Parse("""
            {
              "temperature": { "currentTemperature": 78, "targetTemperature": 70, "unit": "F" },
              "temperatureInUnits": [
                { "currentTemperature": 25.5, "targetTemperature": 21, "unit": "C" },
                { "currentTemperature": 78, "targetTemperature": 70, "unit": "F" }
              ]
            }
            """));
        Assert.Equal(21.0, e.Target);
        Assert.Equal(25.5, e.Current);
    }

    [Fact]
    public void Timer_light_and_fault()
    {
        var e = Ac.ReadState(JsonNode.Parse("""
            {
              "operation": { "airConOperationMode": "POWER_ON" },
              "display": { "light": "OFF" },
              "runState": { "currentState": "ERROR" },
              "sleepTimer": { "relativeStopTimer": "SET", "relativeHourToStop": 1, "relativeMinuteToStop": 27 }
            }
            """));
        Assert.False(e.Light);
        Assert.Equal(87, e.OffInMinutes);
        Assert.True(e.Fault);
    }

    [Fact]
    public void Reads_heat_and_auto()
    {
        Assert.Equal(Mode.Heat, Ac.ReadState(JsonNode.Parse("""{ "airConJobMode": { "currentJobMode": "HEAT" } }""")).Mode);
        Assert.Equal(Mode.Auto, Ac.ModeFromApi("AUTO"));
        Assert.Equal("""{"airConJobMode":{"currentJobMode":"HEAT"}}""", Ac.Commands(new Change { Mode = Mode.Heat })[0].ToJsonString());
        Assert.Equal("Aquecendo até 26 °C · vento médio", Ac.Activity(new AcState { On = true, Mode = Mode.Heat, Target = 26, FanSpeed = FanSpeed.Mid }));
    }

    [Fact]
    public void Reads_what_the_unit_accepts_from_the_profile()
    {
        var c = Ac.ReadProfile(JsonNode.Parse("""
            {
              "property": {
                "airConJobMode": { "currentJobMode": { "type": "enum", "mode": ["r", "w"], "value": { "r": ["COOL", "HEAT", "AIR_DRY", "FAN", "AIR_CLEAN"], "w": ["FAN", "HEAT", "COOL", "AIR_DRY", "AIR_CLEAN"] } } },
                "airFlow": { "windStrength": { "type": "enum", "mode": ["r", "w"], "value": { "r": ["LOW", "MID", "HIGH"], "w": ["LOW", "MID", "HIGH"] } } },
                "windDirection": { "rotateUpDown": { "type": "boolean", "mode": ["r", "w"] } },
                "display": { "light": { "type": "enum", "mode": ["r"], "value": { "r": ["ON", "OFF"] } } }
              }
            }
            """));
        // Unknown modes (AIR_CLEAN) are left out; the order is the UI's.
        Assert.Equal([Mode.Cool, Mode.Heat, Mode.Dry, Mode.Fan], c.Modes);
        Assert.Equal([FanSpeed.Low, FanSpeed.Mid, FanSpeed.High], c.FanSpeeds);
        Assert.True(c.Swing);
        // Shown, but read only: no switch.
        Assert.False(c.Light);
    }

    [Fact]
    public void A_profile_without_modes_is_not_trusted()
    {
        Assert.Same(Capabilities.Unknown, Ac.ReadProfile(null));
        Assert.Same(Capabilities.Unknown, Ac.ReadProfile(JsonNode.Parse("""{ "property": { "display": {} } }""")));
        // Units with several parts send the property as a list: the first one counts.
        var c = Ac.ReadProfile(JsonNode.Parse("""{ "property": [ { "airConJobMode": { "currentJobMode": { "mode": ["w"], "value": { "w": ["COOL"] } } } } ] }"""));
        Assert.Equal([Mode.Cool], c.Modes);
        Assert.False(c.Light);
        Assert.False(c.Swing);
        Assert.Equal(Capabilities.Unknown.FanSpeeds, c.FanSpeeds);
    }

    [Fact]
    public void Leaves_out_what_the_unit_doesnt_accept()
    {
        var c = new Capabilities { Modes = [Mode.Cool], Light = false, FanSpeeds = [FanSpeed.Low, FanSpeed.High] };
        var sleep = Ac.Fit(Ac.FromScene(Scene.Sleep), c);
        Assert.Null(sleep.Light);
        Assert.False(sleep.Swing);
        Assert.Equal(FanSpeed.Low, sleep.FanSpeed);
        Assert.True(Ac.Fit(new Change { Mode = Mode.Heat, FanSpeed = FanSpeed.Mid }, c).IsEmpty);
        // The sleep scene shows as active with the display on, since this unit can't switch it.
        var e = Ac.Apply(new AcState { On = true, Light = true }, sleep);
        Assert.Equal(Scene.Sleep, Ac.ActiveScene(e, c));
        Assert.Null(Ac.ActiveScene(e));
    }

    [Theory]
    [InlineData(22.0, 22.0)]
    [InlineData(22.3, 22.5)]
    [InlineData(22.2, 22.0)]
    [InlineData(16.0, 16.0)]
    [InlineData(30.0, 30.0)]
    public void Temperature_on_the_step(double requested, double expected)
    {
        Assert.Equal(expected, Ac.Temperature(requested));
    }

    [Theory]
    [InlineData(15.5)]
    [InlineData(31.0)]
    [InlineData(double.NaN)]
    public void Temperature_out_of_range(double t)
    {
        Assert.Throws<AcException>(() => Ac.Temperature(t));
    }

    [Fact]
    public void Turns_on_first_and_off_last()
    {
        var c = Ac.Commands(new Change { Power = true, Temperature = 22, Mode = Mode.Cool, FanSpeed = FanSpeed.Auto });
        Assert.Equal("""{"operation":{"airConOperationMode":"POWER_ON"}}""", c[0].ToJsonString());
        Assert.Equal("""{"airConJobMode":{"currentJobMode":"COOL"}}""", c[1].ToJsonString());
        Assert.Equal("""{"temperature":{"targetTemperature":22}}""", c[2].ToJsonString());
        Assert.Equal("""{"airFlow":{"windStrength":"AUTO"}}""", c[3].ToJsonString());
        var off = Ac.Commands(new Change { Power = false, Swing = false });
        Assert.Equal("""{"operation":{"airConOperationMode":"POWER_OFF"}}""", off[^1].ToJsonString());
        Assert.True(new Change().IsEmpty);
    }

    [Fact]
    public void Half_degree_goes_as_a_decimal()
    {
        var c = Ac.Commands(new Change { Temperature = 23.5 });
        Assert.Equal("""{"temperature":{"targetTemperature":23.5}}""", c[0].ToJsonString());
    }

    [Fact]
    public void Scenes_and_a_single_command()
    {
        var m = Ac.FromScene(Scene.Sleep);
        Assert.Equal((true, Mode.Cool, 25.0, FanSpeed.Low, false, false, 480), (m.Power, m.Mode, m.Temperature, m.FanSpeed, m.Swing, m.Light, m.OffAfterMinutes));
        Assert.Equal(Ac.MinC, Ac.FromScene(Scene.QuickCool).Temperature);

        // Everything in a single body, with the timer in hours and minutes.
        var merged = Ac.Merge(Ac.Commands(new Change { Power = true, Temperature = 23, Light = false, OffAfterMinutes = 90 }));
        Assert.Equal(
            """{"operation":{"airConOperationMode":"POWER_ON"},"temperature":{"targetTemperature":23},"display":{"light":"OFF"},"sleepTimer":{"relativeHourToStop":1,"relativeMinuteToStop":30}}""",
            merged.ToJsonString());
        Assert.Equal("""{"sleepTimer":{"relativeStopTimer":"UNSET"}}""", Ac.Commands(new Change { OffAfterMinutes = 0 })[0].ToJsonString());
        Assert.True(Ac.IsTransient("2208") && Ac.IsTransient("2209") && !Ac.IsTransient("2304"));
    }

    [Fact]
    public void Steps_the_way_the_unit_accepts_them()
    {
        var eco = Ac.FromScene(Scene.Eco);

        // Already on: no "turn on"; with a mode and a temperature change: the mode first, on its own.
        var e = Ac.Steps(eco, onNow: true);
        Assert.Equal(3, e.Count);
        Assert.Equal(new Change { Mode = Mode.Cool }, e[0]);
        Assert.Equal(new Change { Temperature = 26 }, e[1]);
        // The fan speed, on its own, after the temperature.
        Assert.Equal(new Change { FanSpeed = FanSpeed.Low }, e[2]);

        // Off: turns on together with the mode, in the first step.
        e = Ac.Steps(eco, onNow: false);
        Assert.Equal(new Change { Power = true, Mode = Mode.Cool }, e[0]);
        Assert.Null(e[1].Power);

        // Only the mode, or no mode: a single step.
        Assert.Single(Ac.Steps(new Change { Mode = Mode.Fan }, true));
        Assert.Single(Ac.Steps(new Change { Temperature = 22 }, true));

        // Turning off a unit that is already off: nothing to send.
        Assert.Empty(Ac.Steps(new Change { Power = false }, false));

        // Turning off with a mode change: the "turn off" goes last.
        e = Ac.Steps(new Change { Power = false, Mode = Mode.Cool, Temperature = 24 }, true);
        Assert.Null(e[0].Power);
        Assert.Null(e[1].Power);
        Assert.Equal(new Change { Power = false }, e[^1]);

        // Unknown state: sends the "turn on" as requested.
        Assert.Equal(true, Ac.Steps(new Change { Power = true }, null)[0].Power);
    }

    [Fact]
    public void Change_on_top_of_another()
    {
        var a = new Change { Temperature = 22, FanSpeed = FanSpeed.Low };
        var b = new Change { Temperature = 24, Swing = true };
        Assert.Equal(new Change { Temperature = 24, FanSpeed = FanSpeed.Low, Swing = true }, a.With(b));
    }

    [Fact]
    public void UI_answers_before_the_unit()
    {
        var s = new AcState { On = false, Mode = Mode.Dry, Target = 25 };
        var e = Ac.Apply(s, Ac.FromScene(Scene.Eco));
        Assert.True(e.On);
        Assert.Equal(Mode.Cool, e.Mode);
        Assert.Equal(26.0, e.Target);
        Assert.Equal(Scene.Eco, Ac.ActiveScene(e));
        Assert.Null(Ac.Apply(e with { OffInMinutes = 30 }, new Change { OffAfterMinutes = 0 }).OffInMinutes);
        Assert.Null(Ac.ActiveScene(e with { On = false }));
    }

    [Fact]
    public void LG_errors_as_phrases()
    {
        Assert.Contains("connect-pat.lgthinq.com", Ac.ApiError(401, JsonNode.Parse("""{"error":{"code":"1103"}}""")));
        Assert.Contains("desligado", Ac.ApiError(400, JsonNode.Parse("""{"error":{"code":"2304"}}""")));
        Assert.Contains("não aceita esse comando", Ac.ApiError(400, JsonNode.Parse("""{"error":{"code":"2207","message":"Invalid command error"}}""")));
        Assert.Equal("A LG recusou o pedido (401).", Ac.ApiError(401, null));
        Assert.Equal("A LG respondeu 500 9999 boom", Ac.ApiError(500, JsonNode.Parse("""{"error":{"code":"9999","message":"boom"}}""")));
    }

    [Theory]
    [InlineData(23.5, "23,5 °C")]
    [InlineData(24.0, "24 °C")]
    [InlineData(null, "—")]
    public void Degrees(double? t, string expected) => Assert.Equal(expected, Ac.Degrees(t));

    [Theory]
    [InlineData(45, "45 min")]
    [InlineData(480, "8 h")]
    [InlineData(87, "1 h 27 min")]
    public void Duration(int minutes, string expected) => Assert.Equal(expected, Ac.Duration(minutes));

    [Fact]
    public void Activity_in_words()
    {
        var e = new AcState { On = true, Mode = Mode.Dry, Target = 22.5, FanSpeed = FanSpeed.Auto, OffInMinutes = 45 };
        Assert.Equal("Desumidificando, 22,5 °C · vento automático · desliga em 45 min", Ac.Activity(e));
    }

    [Fact]
    public void Clamps_to_the_range()
    {
        Assert.Equal(16.0, Ac.Clamp(10));
        Assert.Equal(30.0, Ac.Clamp(40));
        Assert.Equal(22.5, Ac.Clamp(22.4));
    }
}

public class ShortcutTests
{
    [Theory]
    [InlineData("Ctrl+Alt+A", true)]
    [InlineData("Ctrl + Shift + 1", true)]
    [InlineData("Win+F5", true)]
    [InlineData("A", false)]
    [InlineData("Ctrl+Alt", false)]
    [InlineData("Ctrl+Bogus", false)]
    [InlineData("Ctrl+A+B", false)]
    [InlineData("", false)]
    public void Parses_the_shortcut(string text, bool valid)
    {
        Assert.Equal(valid, HotKeys.TryParse(text, out _, out _));
    }

    [Fact]
    public void Records_the_pressed_shortcut()
    {
        Assert.Equal("Ctrl+Alt+A", HotKeys.FromKeys(System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Alt, System.Windows.Input.Key.A));
        Assert.Equal("Ctrl+1", HotKeys.FromKeys(System.Windows.Input.ModifierKeys.Control, System.Windows.Input.Key.D1));
        Assert.Null(HotKeys.FromKeys(System.Windows.Input.ModifierKeys.None, System.Windows.Input.Key.A));
        Assert.Null(HotKeys.FromKeys(System.Windows.Input.ModifierKeys.Control, System.Windows.Input.Key.LeftCtrl));
        Assert.True(HotKeys.TryParse(HotKeys.FromKeys(System.Windows.Input.ModifierKeys.Control, System.Windows.Input.Key.D1), out _, out var k));
        Assert.Equal(System.Windows.Input.Key.D1, k);
    }
}

public class IconTests
{
    [Fact]
    public void Every_icon_is_a_stroke_WPF_understands()
    {
        foreach (var p in UI.Icons.All)
        {
            var g = System.Windows.Media.Geometry.Parse(p);
            Assert.False(g.IsEmpty(), p);
        }
    }
}
