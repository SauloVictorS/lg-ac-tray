// The UI language (Localization.cs): choosing it from the configuration and the English phrases.
// The language is one for the whole app (static): the classes that check phrases share a collection
// and run one at a time, each one setting the language it expects.

using System.Globalization;
using System.Text.Json.Nodes;
using LgAcTray.ThinQ;

namespace LgAcTray.Tests;

[Collection(Collection)]
public class LanguageTests : IDisposable
{
    public const string Collection = "Language";

    public LanguageTests() => L.Current = UiLanguage.En;

    public void Dispose() => L.Current = UiLanguage.Pt;

    [Theory]
    [InlineData("pt", "en-US", UiLanguage.Pt)]
    [InlineData("en", "pt-BR", UiLanguage.En)]
    [InlineData(" EN ", "pt-BR", UiLanguage.En)]
    [InlineData("auto", "pt-BR", UiLanguage.Pt)]
    [InlineData("auto", "pt-PT", UiLanguage.Pt)]
    [InlineData("auto", "en-US", UiLanguage.En)]
    [InlineData("auto", "es-ES", UiLanguage.En)]
    [InlineData(null, "pt-BR", UiLanguage.Pt)]
    [InlineData("xx", "de-DE", UiLanguage.En)]
    public void Picks_from_the_configuration_or_from_Windows(string? config, string windows, UiLanguage expected)
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(windows);
            Assert.Equal(expected, L.FromConfig(config));
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    [Fact]
    public void Text_in_the_language_in_use()
    {
        Assert.Equal("Turn on", L.T("Ligar", "Turn on"));
        Assert.Equal("Air conditioner", L.App);
        L.Current = UiLanguage.Pt;
        Assert.Equal("Ligar", L.T("Ligar", "Turn on"));
        Assert.Equal("Ar-condicionado", L.App);
    }

    [Fact]
    public void Degrees_with_a_dot_in_English()
    {
        Assert.Equal("23.5 °C", Ac.Degrees(23.5));
        Assert.Equal("24 °C", Ac.Degrees(24));
    }

    [Fact]
    public void State_in_English()
    {
        var e = new AcState { On = true, Mode = Mode.Dry, Target = 22.5, Current = 27, FanSpeed = FanSpeed.Auto, OffInMinutes = 45 };
        Assert.Equal("Drying, 22.5 °C · auto fan · turns off in 45 min", Ac.Activity(e));
        Assert.Equal("Bedroom: on, 22.5 °C (room 27 °C)", Ac.Summary("Bedroom", e));
        Assert.Equal("Bedroom: off (room 27 °C) — fault", Ac.Summary("Bedroom", e with { On = false, Fault = true }));
        Assert.Equal("Cooling to 18 °C", Ac.Activity(new AcState { On = true, Mode = Mode.Cool, Target = 18 }));
    }

    [Fact]
    public void Names_in_English()
    {
        Assert.Equal(["Cool", "Dry", "Fan"], new[] { Mode.Cool, Mode.Dry, Mode.Fan }.Select(Ac.ModeName));
        Assert.Equal(["Low", "Medium", "High", "Auto"], new[] { FanSpeed.Low, FanSpeed.Mid, FanSpeed.High, FanSpeed.Auto }.Select(Ac.FanName));
        Assert.Equal(["Sleep", "Quick cool", "Eco"], new[] { Scene.Sleep, Scene.QuickCool, Scene.Eco }.Select(Ac.SceneName));
    }

    [Fact]
    public void LG_errors_in_English()
    {
        Assert.Equal("LG rejected the ThinQ token: create a new one at connect-pat.lgthinq.com.", Ac.ApiError(401, JsonNode.Parse("""{"error":{"code":"1103"}}""")));
        Assert.Equal("The unit is off: turn it on first.", Ac.ApiError(400, JsonNode.Parse("""{"error":{"code":"2304"}}""")));
        Assert.Equal("LG rejected the request (401).", Ac.ApiError(401, null));
        Assert.Equal("LG responded 500 9999 boom", Ac.ApiError(500, JsonNode.Parse("""{"error":{"code":"9999","message":"boom"}}""")));
        Assert.Equal("The unit goes from 16 to 30 °C.", Assert.Throws<AcException>(() => Ac.Temperature(40)).Message);
    }

    [Fact]
    public void Unknown_name_in_English()
    {
        var list = new List<Device> { new("b1", "Bedroom AC"), new("o1", "Office AC") };
        var e = Assert.Throws<AcException>(() => Ac.Pick(list, "kitchen"));
        Assert.Equal("No air conditioner named \"kitchen\". The account has \"Bedroom AC\", \"Office AC\".", e.Message);
        // "AC" and "both" also work to find the units.
        Assert.Equal("b1", Ac.Pick(list, "bedroom ac").Single().Id);
        Assert.Equal(2, Ac.Pick(list, "both").Count);
    }

    [Fact]
    public void Unit_without_a_name_gets_the_app_name()
    {
        var list = Ac.Devices(JsonNode.Parse("""[{ "deviceId": "x", "deviceInfo": { "deviceType": "DEVICE_AIR_CONDITIONER" } }]"""));
        Assert.Equal("Air conditioner", list.Single().Name);
    }
}
