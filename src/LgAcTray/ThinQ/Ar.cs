// O ar-condicionado LG pela API ThinQ Connect: só o que é puro (sem rede). Ler a lista e o estado,
// montar os comandos, as cenas e as frases. Testado em tests/LgAcTray.Tests/ArTests.cs.
//
// Os nomes das propriedades vêm do perfil RAC_0B0001_WW da API ThinQ Connect:
// - liga/desliga: operation.airConOperationMode (POWER_ON, POWER_OFF)
// - modo: airConJobMode.currentJobMode (COOL, FAN, AIR_DRY)
// - temperatura: temperature.targetTemperature (16 a 30 °C, de 0,5 em 0,5)
// - vento: airFlow.windStrength (LOW, MID, HIGH, AUTO)
// - aleta: windDirection.rotateUpDown (bool)
// - luz do visor: display.light (ON, OFF)
// - desligar sozinho: sleepTimer (relativeHourToStop, relativeMinuteToStop; UNSET cancela)
//
// O que se sabe de como a API se comporta (aprendido pelo projeto lg-ac-desktop, MIT, que usa a
// mesma API): o aparelho apita uma vez por comando, então as mudanças vão num corpo só (Junto); os
// códigos 2208 e 2209 são passageiros (aparelho ocupado) e valem nova tentativa; mandar "ligar" a um
// aparelho já ligado faz a LG recusar o comando inteiro (2302); trocar de modo faz o aparelho voltar
// à temperatura e ao vento guardados daquele modo, então o modo vai antes, sozinho (Etapas).

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace LgAcTray.ThinQ;

public sealed record Aparelho(string Id, string Nome);

public enum Modo { Cool, Fan, Dry }

public enum Vento { Low, Mid, High, Auto }

public enum Cena { Dormir, Gelar, Eco }

/// <summary>O que o aparelho está fazendo agora (de GET /devices/{id}/state).</summary>
public sealed record Estado
{
    public bool Ligado { get; init; }
    public Modo? Modo { get; init; }
    public double? Alvo { get; init; }
    public double? Atual { get; init; }
    public Vento? Vento { get; init; }
    public bool? Aleta { get; init; }
    public bool? Luz { get; init; }
    /// <summary>Minutos até desligar sozinho, se marcado.</summary>
    public int? DesligaEm { get; init; }
    public bool Erro { get; init; }
}

/// <summary>O que mudar. Campo nulo = não mexe.</summary>
public sealed record Mudanca
{
    public bool? Ligar { get; init; }
    public Modo? Modo { get; init; }
    public double? Temperatura { get; init; }
    public Vento? Vento { get; init; }
    public bool? Aleta { get; init; }
    public bool? Luz { get; init; }
    /// <summary>Desligar sozinho em N minutos; 0 cancela.</summary>
    public int? DesligarEm { get; init; }

    public bool Vazia => this == new Mudanca();

    /// <summary>Esta mudança com a outra por cima (o que a outra diz vale mais).</summary>
    public Mudanca Com(Mudanca o) => new()
    {
        Ligar = o.Ligar ?? Ligar,
        Modo = o.Modo ?? Modo,
        Temperatura = o.Temperatura ?? Temperatura,
        Vento = o.Vento ?? Vento,
        Aleta = o.Aleta ?? Aleta,
        Luz = o.Luz ?? Luz,
        DesligarEm = o.DesligarEm ?? DesligarEm,
    };
}

public static class Ar
{
    public const double MinC = 16.0;
    public const double MaxC = 30.0;
    public const double PassoC = 0.5;
    /// <summary>Até 24 h, como o app ThinQ.</summary>
    public const int MaxTimerMin = 24 * 60;
    /// <summary>Os minutos do "desligar sozinho" que a tela oferece (0 é "Não").</summary>
    public static readonly int[] TimersMin = [0, 30, 60, 120, 240, 480];

    // ── A lista ──────────────────────────────────────────────────────────────

    /// <summary>Os ar-condicionados da resposta de GET /devices.</summary>
    public static List<Aparelho> Aparelhos(JsonNode? lista)
    {
        var r = new List<Aparelho>();
        if (lista is not JsonArray arr) return r;
        foreach (var d in arr)
        {
            if (Str(d?["deviceInfo"]?["deviceType"]) != "DEVICE_AIR_CONDITIONER") continue;
            var id = Str(d?["deviceId"]);
            if (string.IsNullOrEmpty(id)) continue;
            var nome = Str(d?["deviceInfo"]?["alias"]);
            r.Add(new Aparelho(id, string.IsNullOrWhiteSpace(nome) ? "Ar-condicionado" : nome));
        }
        return r;
    }

    /// <summary>Minúsculas e sem acento, para comparar nomes.</summary>
    public static string Normalizar(string s)
    {
        var d = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    static readonly string[] Vazias = ["ar", "o", "a", "do", "da", "de", "condicionado", "ar-condicionado", "the", "air", "conditioner"];
    static readonly string[] Todos = ["all", "todos", "todos os dois", "os dois", "ambos", "both", "os ares", "tudo"];

    static List<string> Palavras(string s) =>
        System.Text.RegularExpressions.Regex.Split(Normalizar(s), @"[^\p{L}\p{Nd}-]+")
            .Where(w => w.Length > 0 && !Vazias.Contains(w))
            .ToList();

    /// <summary>
    /// Quais aparelhos o pedido quer: pelo nome ("quarto", "Ar Escritório"), "todos" / "os dois",
    /// ou o único que houver. Vazio com mais de um: todos (atalhos e menu agem em todos).
    /// </summary>
    public static List<Aparelho> Escolher(IReadOnlyList<Aparelho> lista, string? pedido)
    {
        if (lista.Count == 0) throw new ArException("Nenhum ar-condicionado na conta ThinQ.");
        var p = pedido?.Trim();
        if (string.IsNullOrEmpty(p)) return lista.ToList();
        var n = Normalizar(p);
        if (Todos.Contains(n)) return lista.ToList();
        var ditas = Palavras(p);
        var achados = lista.Where(a =>
        {
            if (a.Id == p || Normalizar(a.Nome) == n) return true;
            var doNome = Palavras(a.Nome);
            return ditas.Count > 0 && ditas.All(w => doNome.Any(x => x.StartsWith(w) || w.StartsWith(x)));
        }).ToList();
        if (achados.Count == 0)
            throw new ArException($"Nenhum ar-condicionado chamado \"{p}\". A conta tem {string.Join(", ", lista.Select(a => $"\"{a.Nome}\""))}.");
        return achados;
    }

    // ── O estado ─────────────────────────────────────────────────────────────

    public static Estado LerEstado(JsonNode? v)
    {
        var st = v?["sleepTimer"];
        int? desligaEm = Str(st?["relativeStopTimer"]) == "SET"
            ? Int(st?["relativeHourToStop"]) * 60 + Int(st?["relativeMinuteToStop"])
            : null;
        // Celsius: o bloco temperature, ou o item em C de temperatureInUnits.
        JsonNode? emC = (v?["temperatureInUnits"] as JsonArray)?.FirstOrDefault(t => Str(t?["unit"]) == "C");
        var t = Str(v?["temperature"]?["unit"]) == "C" || emC is null ? v?["temperature"] : emC;
        var luz = Str(v?["display"]?["light"]);
        return new Estado
        {
            Ligado = Str(v?["operation"]?["airConOperationMode"]) == "POWER_ON",
            Modo = ModoDaApi(Str(v?["airConJobMode"]?["currentJobMode"])),
            Alvo = Num(t?["targetTemperature"]),
            Atual = Num(t?["currentTemperature"]),
            Vento = VentoDaApi(Str(v?["airFlow"]?["windStrength"])),
            Aleta = Bool(v?["windDirection"]?["rotateUpDown"]),
            Luz = luz is null ? null : luz == "ON",
            DesligaEm = desligaEm,
            Erro = Str(v?["runState"]?["currentState"]) == "ERROR",
        };
    }

    public static Modo? ModoDaApi(string? m) => m switch
    {
        "COOL" => Modo.Cool,
        "FAN" => Modo.Fan,
        "AIR_DRY" => Modo.Dry,
        _ => null,
    };

    public static string ModoApi(Modo m) => m switch
    {
        Modo.Cool => "COOL",
        Modo.Fan => "FAN",
        _ => "AIR_DRY",
    };

    public static Vento? VentoDaApi(string? v) => v switch
    {
        "LOW" => Vento.Low,
        "MID" => Vento.Mid,
        "HIGH" => Vento.High,
        "AUTO" => Vento.Auto,
        _ => null,
    };

    public static string VentoApi(Vento v) => v switch
    {
        Vento.Low => "LOW",
        Vento.Mid => "MID",
        Vento.High => "HIGH",
        _ => "AUTO",
    };

    /// <summary>A temperatura dentro da faixa e no passo do aparelho; fora da faixa é recusada.</summary>
    public static double Temperatura(double t)
    {
        if (!double.IsFinite(t) || t < MinC || t > MaxC)
            throw new ArException($"O ar vai de {MinC:0} a {MaxC:0} °C.");
        return Math.Round(t / PassoC, MidpointRounding.AwayFromZero) * PassoC;
    }

    /// <summary>Prende na faixa e no passo (para os botões − e +).</summary>
    public static double Prender(double t) =>
        Math.Clamp(Math.Round(t / PassoC, MidpointRounding.AwayFromZero) * PassoC, MinC, MaxC);

    // ── As cenas ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Dormir: 25 °C, vento baixo, aleta parada, visor apagado e desliga em 8 h. Gelar rápido: o
    /// mais frio, vento alto, aleta mexendo. Econômico: 26 °C e vento baixo. Todas ligam e resfriam.
    /// </summary>
    public static Mudanca DaCena(Cena c)
    {
        var b = new Mudanca { Ligar = true, Modo = ThinQ.Modo.Cool };
        return c switch
        {
            Cena.Dormir => b with { Temperatura = 25, Vento = ThinQ.Vento.Low, Aleta = false, Luz = false, DesligarEm = 8 * 60 },
            Cena.Gelar => b with { Temperatura = MinC, Vento = ThinQ.Vento.High, Aleta = true },
            _ => b with { Temperatura = 26, Vento = ThinQ.Vento.Low },
        };
    }

    /// <summary>A cena cujos valores o aparelho tem agora, ou nulo.</summary>
    public static Cena? CenaAtiva(Estado e)
    {
        if (!e.Ligado) return null;
        foreach (var c in new[] { Cena.Dormir, Cena.Gelar, Cena.Eco })
        {
            var w = DaCena(c);
            if (e.Modo == w.Modo && e.Alvo == w.Temperatura && e.Vento == w.Vento
                && (w.Aleta is null || e.Aleta == w.Aleta) && (w.Luz is null || e.Luz == w.Luz))
                return c;
        }
        return null;
    }

    /// <summary>O estado depois da mudança, como o aparelho deve ficar (a tela responde antes dele).</summary>
    public static Estado Aplicar(Estado s, Mudanca m) => s with
    {
        Ligado = m.Ligar ?? s.Ligado,
        Modo = m.Modo ?? s.Modo,
        Alvo = m.Temperatura is { } t ? Prender(t) : s.Alvo,
        Vento = m.Vento ?? s.Vento,
        Aleta = m.Aleta ?? s.Aleta,
        Luz = m.Luz ?? s.Luz,
        DesligaEm = m.DesligarEm is { } n ? (n > 0 ? n : null) : s.DesligaEm,
    };

    // ── Os comandos ──────────────────────────────────────────────────────────

    /// <summary>
    /// Os corpos de POST /devices/{id}/control, um por propriedade, na ordem certa: ligar antes de
    /// mudar o resto (desligado, a API recusa), desligar por último.
    /// </summary>
    public static List<JsonObject> Comandos(Mudanca m)
    {
        var v = new List<JsonObject>();
        if (m.Ligar == true) v.Add(Obj("operation", "airConOperationMode", "POWER_ON"));
        if (m.Modo is { } modo) v.Add(Obj("airConJobMode", "currentJobMode", ModoApi(modo)));
        if (m.Temperatura is { } t) v.Add(Obj("temperature", "targetTemperature", t));
        if (m.Vento is { } w) v.Add(Obj("airFlow", "windStrength", VentoApi(w)));
        if (m.Aleta is { } a) v.Add(Obj("windDirection", "rotateUpDown", a));
        if (m.Luz is { } l) v.Add(Obj("display", "light", l ? "ON" : "OFF"));
        if (m.DesligarEm is { } n)
        {
            v.Add(n == 0
                ? Obj("sleepTimer", "relativeStopTimer", "UNSET")
                : new JsonObject { ["sleepTimer"] = new JsonObject { ["relativeHourToStop"] = n / 60, ["relativeMinuteToStop"] = n % 60 } });
        }
        if (m.Ligar == false) v.Add(Obj("operation", "airConOperationMode", "POWER_OFF"));
        return v;
    }

    /// <summary>
    /// A mudança em etapas, como o aparelho aceita:
    /// - "ligar" a quem já está ligado (ou "desligar" a quem já está desligado) sai da mudança;
    /// - com troca de modo e temperatura ou vento: o modo vai antes, sozinho (com o "ligar", se
    ///   houver); depois a temperatura e o resto; o vento numa etapa própria; o "desligar" por último.
    /// </summary>
    public static List<Mudanca> Etapas(Mudanca m, bool? ligadoAgora)
    {
        if (m.Ligar is not null && m.Ligar == ligadoAgora) m = m with { Ligar = null };
        var restoDepoisDoModo = m.Temperatura is not null || m.Vento is not null;
        if (m.Modo is null || !restoDepoisDoModo) return m.Vazia ? [] : [m];
        var primeira = new Mudanca { Ligar = m.Ligar == true ? true : null, Modo = m.Modo };
        var meio = m with { Ligar = null, Modo = null, Vento = null };
        var vento = new Mudanca { Vento = m.Vento };
        var desligar = new Mudanca { Ligar = m.Ligar == false ? false : null };
        return new[] { primeira, meio, vento, desligar }.Where(e => !e.Vazia).ToList();
    }

    /// <summary>Os comandos num corpo só ({recurso: {chave: valor}} somados): um apito em vez de vários.</summary>
    public static JsonObject Junto(IEnumerable<JsonObject> partes)
    {
        var tudo = new JsonObject();
        foreach (var p in partes)
            foreach (var (recurso, valores) in p)
            {
                if (tudo[recurso] is not JsonObject alvo) tudo[recurso] = alvo = new JsonObject();
                if (valores is JsonObject vs)
                    foreach (var (k, x) in vs) alvo[k] = x?.DeepClone();
            }
        return tudo;
    }

    /// <summary>O aparelho recebeu mas não fez (2208) ou demorou (2209): vale repetir.</summary>
    public static bool Passageiro(string? codigo) => codigo is "2208" or "2209";

    /// <summary>Os erros da API ThinQ em frases (os códigos do SDK oficial).</summary>
    public static string ErroDaApi(int status, JsonNode? corpo)
    {
        var codigo = Str(corpo?["error"]?["code"]) ?? "";
        return codigo switch
        {
            "1103" or "1102" or "1218" or "1302" => "A LG recusou o token do ThinQ: crie um novo em connect-pat.lgthinq.com.",
            "1306" => "A LG limita as chamadas: espere um minuto e tente de novo.",
            "1307" => "A LG diz que o país não combina com a conta.",
            "1308" => "O token não tem permissão para controlar este aparelho: crie um que permita controlar dispositivos.",
            "1222" => "O aparelho está sem conexão: veja o Wi-Fi dele no app ThinQ.",
            "2208" => "O aparelho não aceitou o comando, mesmo tentando de novo: tente em instantes.",
            "2209" => "O aparelho está respondendo devagar: tente em instantes.",
            "2301" => "O controle remoto está desligado neste aparelho: ligue no app ThinQ.",
            "2302" => "O aparelho já está nesse estado.",
            "2303" => "O aparelho está com defeito: veja no app ThinQ.",
            "2304" => "O aparelho está desligado: ligue primeiro.",
            "2305" => "Não dá nesse modo.",
            _ when status == 401 => "A LG recusou o pedido (401).",
            _ => $"A LG respondeu {status} {codigo} {Str(corpo?["error"]?["message"])}".Trim(),
        };
    }

    // ── As palavras ──────────────────────────────────────────────────────────

    public static string ModoPt(Modo m) => m switch
    {
        Modo.Cool => "Resfriar",
        Modo.Dry => "Desumidificar",
        _ => "Ventilar",
    };

    public static string VentoPt(Vento v) => v switch
    {
        Vento.Low => "Baixo",
        Vento.Mid => "Médio",
        Vento.High => "Alto",
        _ => "Automático",
    };

    public static string CenaPt(Cena c) => c switch
    {
        Cena.Dormir => "Dormir",
        Cena.Gelar => "Gelar rápido",
        _ => "Econômico",
    };

    public static string CenaDica(Cena c) => c switch
    {
        Cena.Dormir => "25 °C, vento baixo, visor apagado, desliga em 8 h",
        Cena.Gelar => "O mais frio, vento alto, aleta mexendo",
        _ => "26 °C, vento baixo",
    };

    /// <summary>"23,5 °C", "24 °C", "—".</summary>
    public static string Graus(double? t)
    {
        if (t is not { } v || !double.IsFinite(v)) return "—";
        var r = Math.Round(v * 2, MidpointRounding.AwayFromZero) / 2;
        return r % 1 == 0 ? $"{r:0} °C" : r.ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',') + " °C";
    }

    /// <summary>"1 h 30 min", "45 min", "8 h".</summary>
    public static string Duracao(int min) => (min / 60, min % 60) switch
    {
        (0, var m) => $"{m} min",
        (var h, 0) => $"{h} h",
        var (h, m) => $"{h} h {m} min",
    };

    /// <summary>A linha sob "Ligado": o que ele está fazendo agora.</summary>
    public static string Fazendo(Estado e)
    {
        var p = new List<string>();
        if (e.Modo == Modo.Fan) p.Add("Só ventilando");
        else if (e.Modo == Modo.Dry) p.Add(e.Alvo is null ? "Desumidificando" : $"Desumidificando, {Graus(e.Alvo)}");
        else p.Add(e.Alvo is null ? "Resfriando" : $"Resfriando até {Graus(e.Alvo)}");
        if (e.Vento is { } v) p.Add($"vento {VentoPt(v).ToLowerInvariant()}");
        if (e.DesligaEm is { } n) p.Add($"desliga em {Duracao(n)}");
        return string.Join(" · ", p);
    }

    /// <summary>Uma linha curta sobre o aparelho (dica da bandeja e avisos).</summary>
    public static string Resumo(string nome, Estado e)
    {
        var s = $"{nome}: {(e.Ligado ? "ligado" : "desligado")}";
        if (e.Ligado && e.Alvo is not null) s += $", {Graus(e.Alvo)}";
        if (e.Atual is not null) s += $" (amb. {Graus(e.Atual)})";
        if (e.Erro) s += " — com falha";
        return s;
    }

    // ── JSON ─────────────────────────────────────────────────────────────────

    static JsonObject Obj(string recurso, string chave, JsonNode valor) =>
        new() { [recurso] = new JsonObject { [chave] = valor } };

    static string? Str(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    static double? Num(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

    static int Int(JsonNode? n) => (int)(Num(n) ?? 0);

    static bool? Bool(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
}

/// <summary>Um erro com frase para o usuário.</summary>
public sealed class ArException(string message, string codigo = "") : Exception(message)
{
    public string Codigo { get; } = codigo;
}
