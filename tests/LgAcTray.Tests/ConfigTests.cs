// The config.json (Services/AppConfig.cs): the current format and the migration of files written
// by older versions, with Portuguese keys.

using LgAcTray.Services;

namespace LgAcTray.Tests;

public class ConfigTests
{
    [Fact]
    public void Migrates_a_file_from_an_older_version()
    {
        var c = AppConfig.Parse("""
            {
              "clientId": "cid-1",
              "baseUrl": "https://api-eic.lgthinq.com",
              "pais": "PT",
              "intervaloSegundos": 300,
              "foco": "todos",
              "idioma": "en",
              "atalhos": [
                { "teclas": "Ctrl+Alt+A", "acao": "Painel" },
                { "teclas": "Ctrl+Alt+Shift+A", "acao": "Desligar", "aparelho": "q1" },
                { "teclas": "Ctrl+Alt+Up", "acao": "Mais" },
                { "teclas": "Ctrl+Alt+G", "acao": "Gelar" }
              ]
            }
            """, out var migrated);
        Assert.True(migrated);
        Assert.Equal(("cid-1", "https://api-eic.lgthinq.com", "PT", 300, AppConfig.AllDevices, "en"),
            (c.ClientId, c.BaseUrl, c.Country, c.RefreshIntervalSeconds, c.Focus, c.Language));
        Assert.Equal(
            [("Ctrl+Alt+A", ShortcutAction.Panel, null), ("Ctrl+Alt+Shift+A", ShortcutAction.TurnOff, "q1"), ("Ctrl+Alt+Up", ShortcutAction.TempUp, null), ("Ctrl+Alt+G", ShortcutAction.QuickCool, null)],
            c.Shortcuts.Select(s => (s.Keys, s.Action, s.Device)));
    }

    [Fact]
    public void Current_format_needs_no_migration()
    {
        var c = AppConfig.Parse("""
            {
              "clientId": "cid-2",
              "country": "US",
              "focus": "q1",
              "language": "pt",
              "shortcuts": [ { "keys": "Ctrl+Alt+E", "action": "Eco", "device": "Office" } ]
            }
            """, out var migrated);
        Assert.False(migrated);
        Assert.Equal(("cid-2", "US", "q1", "pt"), (c.ClientId, c.Country, c.Focus, c.Language));
        Assert.Equal(("Ctrl+Alt+E", ShortcutAction.Eco, "Office"), (c.Shortcuts.Single().Keys, c.Shortcuts.Single().Action, c.Shortcuts.Single().Device));
    }

    [Fact]
    public void Missing_values_keep_the_defaults()
    {
        var c = AppConfig.Parse("""{ "clientId": "cid-3" }""", out _);
        Assert.Equal(("BR", 120, AppConfig.AllDevices, "auto", 2), (c.Country, c.RefreshIntervalSeconds, c.Focus, c.Language, c.Shortcuts.Count));
    }
}
