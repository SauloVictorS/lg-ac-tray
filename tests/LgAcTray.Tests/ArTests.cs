// A lógica pura do ar (ThinQ/Ar.cs): sem rede, sem aparelho.

using System.Text.Json.Nodes;
using LgAcTray.Services;
using LgAcTray.ThinQ;

namespace LgAcTray.Tests;

public class ArTests
{
    static List<Aparelho> Lista() => Ar.Aparelhos(JsonNode.Parse("""
        [
          { "deviceId": "q1", "deviceInfo": { "deviceType": "DEVICE_AIR_CONDITIONER", "alias": "Ar do Quarto" } },
          { "deviceId": "w1", "deviceInfo": { "deviceType": "DEVICE_WASHER", "alias": "Lavadora" } },
          { "deviceId": "e1", "deviceInfo": { "deviceType": "DEVICE_AIR_CONDITIONER", "alias": "Ar Escritório" } }
        ]
        """));

    static Mudanca Base => new();

    [Fact]
    public void So_os_ares_da_conta()
    {
        Assert.Equal(["Ar do Quarto", "Ar Escritório"], Lista().Select(a => a.Nome));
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
    public void Acha_pelo_nome(string? pedido, string esperado)
    {
        Assert.Equal(esperado, string.Join(",", Ar.Escolher(Lista(), pedido).Select(a => a.Id)));
    }

    [Fact]
    public void Nome_que_nao_existe_diz_quais_existem()
    {
        var e = Assert.Throws<ArException>(() => Ar.Escolher(Lista(), "sala"));
        Assert.Contains("\"Ar do Quarto\"", e.Message);
        Assert.Throws<ArException>(() => Ar.Escolher([], null));
    }

    [Fact]
    public void Le_o_estado()
    {
        var e = Ar.LerEstado(JsonNode.Parse("""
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
        Assert.False(e.Ligado);
        Assert.Equal(26.0, e.Atual);
        Assert.Equal(21.0, e.Alvo);
        Assert.Equal(Modo.Cool, e.Modo);
        Assert.Equal(Vento.High, e.Vento);
        Assert.True(e.Aleta);
        Assert.Null(e.Luz);
        Assert.Equal("Ar do Quarto: desligado (amb. 26 °C)", Ar.Resumo("Ar do Quarto", e));
    }

    [Fact]
    public void Temperatura_em_fahrenheit_usa_o_item_em_celsius()
    {
        var e = Ar.LerEstado(JsonNode.Parse("""
            {
              "temperature": { "currentTemperature": 78, "targetTemperature": 70, "unit": "F" },
              "temperatureInUnits": [
                { "currentTemperature": 25.5, "targetTemperature": 21, "unit": "C" },
                { "currentTemperature": 78, "targetTemperature": 70, "unit": "F" }
              ]
            }
            """));
        Assert.Equal(21.0, e.Alvo);
        Assert.Equal(25.5, e.Atual);
    }

    [Fact]
    public void Timer_luz_e_falha()
    {
        var e = Ar.LerEstado(JsonNode.Parse("""
            {
              "operation": { "airConOperationMode": "POWER_ON" },
              "display": { "light": "OFF" },
              "runState": { "currentState": "ERROR" },
              "sleepTimer": { "relativeStopTimer": "SET", "relativeHourToStop": 1, "relativeMinuteToStop": 27 }
            }
            """));
        Assert.False(e.Luz);
        Assert.Equal(87, e.DesligaEm);
        Assert.True(e.Erro);
    }

    [Theory]
    [InlineData(22.0, 22.0)]
    [InlineData(22.3, 22.5)]
    [InlineData(22.2, 22.0)]
    [InlineData(16.0, 16.0)]
    [InlineData(30.0, 30.0)]
    public void Temperatura_no_passo(double pedida, double esperada)
    {
        Assert.Equal(esperada, Ar.Temperatura(pedida));
    }

    [Theory]
    [InlineData(15.5)]
    [InlineData(31.0)]
    [InlineData(double.NaN)]
    public void Temperatura_fora_da_faixa(double t)
    {
        Assert.Throws<ArException>(() => Ar.Temperatura(t));
    }

    [Fact]
    public void Liga_primeiro_e_desliga_por_ultimo()
    {
        var c = Ar.Comandos(new Mudanca { Ligar = true, Temperatura = 22, Modo = Modo.Cool, Vento = Vento.Auto });
        Assert.Equal("""{"operation":{"airConOperationMode":"POWER_ON"}}""", c[0].ToJsonString());
        Assert.Equal("""{"airConJobMode":{"currentJobMode":"COOL"}}""", c[1].ToJsonString());
        Assert.Equal("""{"temperature":{"targetTemperature":22}}""", c[2].ToJsonString());
        Assert.Equal("""{"airFlow":{"windStrength":"AUTO"}}""", c[3].ToJsonString());
        var off = Ar.Comandos(new Mudanca { Ligar = false, Aleta = false });
        Assert.Equal("""{"operation":{"airConOperationMode":"POWER_OFF"}}""", off[^1].ToJsonString());
        Assert.True(new Mudanca().Vazia);
    }

    [Fact]
    public void Meio_grau_vai_como_decimal()
    {
        var c = Ar.Comandos(new Mudanca { Temperatura = 23.5 });
        Assert.Equal("""{"temperature":{"targetTemperature":23.5}}""", c[0].ToJsonString());
    }

    [Fact]
    public void Cenas_e_um_comando_so()
    {
        var m = Ar.DaCena(Cena.Dormir);
        Assert.Equal((true, Modo.Cool, 25.0, Vento.Low, false, false, 480), (m.Ligar, m.Modo, m.Temperatura, m.Vento, m.Aleta, m.Luz, m.DesligarEm));
        Assert.Equal(Ar.MinC, Ar.DaCena(Cena.Gelar).Temperatura);

        // Tudo num corpo só, com o timer em horas e minutos.
        var junto = Ar.Junto(Ar.Comandos(new Mudanca { Ligar = true, Temperatura = 23, Luz = false, DesligarEm = 90 }));
        Assert.Equal(
            """{"operation":{"airConOperationMode":"POWER_ON"},"temperature":{"targetTemperature":23},"display":{"light":"OFF"},"sleepTimer":{"relativeHourToStop":1,"relativeMinuteToStop":30}}""",
            junto.ToJsonString());
        Assert.Equal("""{"sleepTimer":{"relativeStopTimer":"UNSET"}}""", Ar.Comandos(new Mudanca { DesligarEm = 0 })[0].ToJsonString());
        Assert.True(Ar.Passageiro("2208") && Ar.Passageiro("2209") && !Ar.Passageiro("2304"));
    }

    [Fact]
    public void Etapas_como_o_aparelho_aceita()
    {
        var eco = Ar.DaCena(Cena.Eco);

        // Já ligado: sem "ligar"; com troca de modo e temperatura: o modo antes, sozinho.
        var e = Ar.Etapas(eco, ligadoAgora: true);
        Assert.Equal(3, e.Count);
        Assert.Equal(new Mudanca { Modo = Modo.Cool }, e[0]);
        Assert.Equal(new Mudanca { Temperatura = 26 }, e[1]);
        // O vento, sozinho, depois da temperatura.
        Assert.Equal(new Mudanca { Vento = Vento.Low }, e[2]);

        // Desligado: liga junto com o modo, na primeira etapa.
        e = Ar.Etapas(eco, ligadoAgora: false);
        Assert.Equal(new Mudanca { Ligar = true, Modo = Modo.Cool }, e[0]);
        Assert.Null(e[1].Ligar);

        // Só o modo, ou sem modo: uma etapa.
        Assert.Single(Ar.Etapas(new Mudanca { Modo = Modo.Fan }, true));
        Assert.Single(Ar.Etapas(new Mudanca { Temperatura = 22 }, true));

        // Desligar quem já está desligado: nada a mandar.
        Assert.Empty(Ar.Etapas(new Mudanca { Ligar = false }, false));

        // Desligar com troca de modo: o desligar fica para o fim.
        e = Ar.Etapas(new Mudanca { Ligar = false, Modo = Modo.Cool, Temperatura = 24 }, true);
        Assert.Null(e[0].Ligar);
        Assert.Null(e[1].Ligar);
        Assert.Equal(new Mudanca { Ligar = false }, e[^1]);

        // Estado desconhecido: manda o "ligar" como pedido.
        Assert.Equal(true, Ar.Etapas(new Mudanca { Ligar = true }, null)[0].Ligar);
    }

    [Fact]
    public void Mudanca_por_cima_de_outra()
    {
        var a = new Mudanca { Temperatura = 22, Vento = Vento.Low };
        var b = new Mudanca { Temperatura = 24, Aleta = true };
        Assert.Equal(new Mudanca { Temperatura = 24, Vento = Vento.Low, Aleta = true }, a.Com(b));
    }

    [Fact]
    public void Tela_responde_antes_do_aparelho()
    {
        var s = new Estado { Ligado = false, Modo = Modo.Dry, Alvo = 25 };
        var e = Ar.Aplicar(s, Ar.DaCena(Cena.Eco));
        Assert.True(e.Ligado);
        Assert.Equal(Modo.Cool, e.Modo);
        Assert.Equal(26.0, e.Alvo);
        Assert.Equal(Cena.Eco, Ar.CenaAtiva(e));
        Assert.Null(Ar.Aplicar(e with { DesligaEm = 30 }, new Mudanca { DesligarEm = 0 }).DesligaEm);
        Assert.Null(Ar.CenaAtiva(e with { Ligado = false }));
    }

    [Fact]
    public void Erros_da_lg_em_frases()
    {
        Assert.Contains("connect-pat.lgthinq.com", Ar.ErroDaApi(401, JsonNode.Parse("""{"error":{"code":"1103"}}""")));
        Assert.Contains("desligado", Ar.ErroDaApi(400, JsonNode.Parse("""{"error":{"code":"2304"}}""")));
        Assert.Equal("A LG recusou o pedido (401).", Ar.ErroDaApi(401, null));
        Assert.Equal("A LG respondeu 500 9999 boom", Ar.ErroDaApi(500, JsonNode.Parse("""{"error":{"code":"9999","message":"boom"}}""")));
    }

    [Theory]
    [InlineData(23.5, "23,5 °C")]
    [InlineData(24.0, "24 °C")]
    [InlineData(null, "—")]
    public void Graus(double? t, string esperado) => Assert.Equal(esperado, Ar.Graus(t));

    [Theory]
    [InlineData(45, "45 min")]
    [InlineData(480, "8 h")]
    [InlineData(87, "1 h 27 min")]
    public void Duracao(int min, string esperado) => Assert.Equal(esperado, Ar.Duracao(min));

    [Fact]
    public void Fazendo_em_palavras()
    {
        var e = new Estado { Ligado = true, Modo = Modo.Dry, Alvo = 22.5, Vento = Vento.Auto, DesligaEm = 45 };
        Assert.Equal("Desumidificando, 22,5 °C · vento automático · desliga em 45 min", Ar.Fazendo(e));
    }

    [Fact]
    public void Prender_na_faixa()
    {
        Assert.Equal(16.0, Ar.Prender(10));
        Assert.Equal(30.0, Ar.Prender(40));
        Assert.Equal(22.5, Ar.Prender(22.4));
    }
}

public class AtalhoTests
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
    public void Le_o_atalho(string texto, bool valido)
    {
        Assert.Equal(valido, HotKeys.TryParse(texto, out _, out _));
    }

    [Fact]
    public void Grava_o_atalho_apertado()
    {
        Assert.Equal("Ctrl+Alt+A", HotKeys.DeTeclas(System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Alt, System.Windows.Input.Key.A));
        Assert.Equal("Ctrl+1", HotKeys.DeTeclas(System.Windows.Input.ModifierKeys.Control, System.Windows.Input.Key.D1));
        Assert.Null(HotKeys.DeTeclas(System.Windows.Input.ModifierKeys.None, System.Windows.Input.Key.A));
        Assert.Null(HotKeys.DeTeclas(System.Windows.Input.ModifierKeys.Control, System.Windows.Input.Key.LeftCtrl));
        Assert.True(HotKeys.TryParse(HotKeys.DeTeclas(System.Windows.Input.ModifierKeys.Control, System.Windows.Input.Key.D1), out _, out var k));
        Assert.Equal(System.Windows.Input.Key.D1, k);
    }
}

public class IconeTests
{
    [Fact]
    public void Todo_icone_e_um_traco_que_o_wpf_entende()
    {
        foreach (var p in UI.Icones.Todos)
        {
            var g = System.Windows.Media.Geometry.Parse(p);
            Assert.False(g.IsEmpty(), p);
        }
    }
}
