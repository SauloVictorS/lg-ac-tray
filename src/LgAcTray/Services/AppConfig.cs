// As configurações em %APPDATA%\LgAcTray\config.json: o client id da instalação, os atalhos e
// a região da conta. Nada de segredo aqui (o token fica no Gerenciador de Credenciais).

using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using LgAcTray.ThinQ;

namespace LgAcTray.Services;

/// <summary>O que um atalho (ou item de menu) faz.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Acao>))]
public enum Acao
{
    Painel,
    Alternar,
    Ligar,
    Desligar,
    Dormir,
    Gelar,
    Eco,
    Mais,
    Menos,
}

public sealed class Atalho
{
    /// <summary>As teclas, como "Ctrl+Alt+A" (nomes do enum System.Windows.Input.Key).</summary>
    public string Teclas { get; set; } = "";
    public Acao Acao { get; set; }
    /// <summary>O id ou o nome do aparelho; vazio = todos.</summary>
    public string? Aparelho { get; set; }
}

public sealed class AppConfig
{
    public string ClientId { get; set; } = "";
    /// <summary>Região da conta ThinQ: AIC (Américas), EIC (Europa), KIC (Ásia).</summary>
    public string BaseUrl { get; set; } = "https://api-aic.lgthinq.com";
    public string Pais { get; set; } = "BR";
    /// <summary>De quanto em quanto tempo o estado é lido em segundo plano.</summary>
    public int IntervaloSegundos { get; set; } = 120;
    /// <summary>O aparelho que o painel mostra ("todos" mostra os cartões lado a lado).</summary>
    public string Foco { get; set; } = "todos";
    public List<Atalho> Atalhos { get; set; } =
    [
        new() { Teclas = "Ctrl+Alt+A", Acao = Acao.Painel },
        new() { Teclas = "Ctrl+Alt+Shift+A", Acao = Acao.Desligar },
    ];

    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string Pasta =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LgAcTray");

    static string Arquivo => Path.Combine(Pasta, "config.json");

    public static AppConfig Carregar()
    {
        AppConfig c;
        try
        {
            c = File.Exists(Arquivo) ? JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(Arquivo), Opts) ?? new() : new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Erro("config.json ilegível; usando o padrão", e);
            c = new();
        }
        if (string.IsNullOrWhiteSpace(c.ClientId))
        {
            c.ClientId = ThinQClient.NovoClientId();
            c.Salvar();
        }
        c.IntervaloSegundos = Math.Clamp(c.IntervaloSegundos, 30, 3600);
        return c;
    }

    public void Salvar()
    {
        Directory.CreateDirectory(Pasta);
        var tmp = Arquivo + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Opts));
        File.Move(tmp, Arquivo, overwrite: true);
    }
}
