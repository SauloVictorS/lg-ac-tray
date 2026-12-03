// Peças pequenas da interface: os ícones (traços num quadro 24 x 24), as cores de cada função e
// atalhos para montar texto.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace LgAcTray.UI;

public static class Icones
{
    public const string Power = "M12 3v8M7.1 6.2a8 8 0 1 0 9.8 0";
    public const string Cool = "M12 3v18M4.2 7.5l15.6 9M19.8 7.5l-15.6 9M9.5 4.5 12 7l2.5-2.5M9.5 19.5 12 17l2.5 2.5";
    public const string Dry = "M12 3.5C9 8 6.5 11 6.5 14.5a5.5 5.5 0 0 0 11 0C17.5 11 15 8 12 3.5z";
    public const string Fan = "M12 10.4a1.6 1.6 0 1 0 0 3.2a1.6 1.6 0 0 0 0-3.2zM12 10.4C11 6 12.5 3.8 15 4.2c2 .4 1.7 2.9-.9 4.7M13.6 12c4.4-1 6.6.5 6.2 3-.4 2-2.9 1.7-4.7-.9M12 13.6c1 4.4-.5 6.6-3 6.2-2-.4-1.7-2.9.9-4.7M10.4 12C6 13 3.8 11.5 4.2 9c.4-2 2.9-1.7 4.7.9";
    public const string Thermometer = "M10 5a2 2 0 0 1 4 0v8.3a4 4 0 1 1-4 0zM12 9v6";
    public const string Swing = "M12 4v16M8.5 7.5 12 4l3.5 3.5M8.5 16.5 12 20l3.5-3.5";
    public const string Display = "M3 5h18v10H3zM8 19h8M12 15v4";
    public const string Timer = "M12 7v5l3 2M12 3.5a8.5 8.5 0 1 0 0 17a8.5 8.5 0 0 0 0-17z";
    public const string Moon = "M20 14.5A8.5 8.5 0 1 1 9.5 4a7 7 0 0 0 10.5 10.5z";
    public const string Bolt = "M13 3 5 13.5h6L10 21l8-10.5h-6z";
    public const string Leaf = "M5 19c0-9 5-14 14-14 0 9-5 14-14 14zM5 19c3-4 6-6.5 9-8";
    public const string Refresh = "M20 11a8 8 0 1 0-2.3 5.7M20 5v6h-6";
    public const string Minus = "M6 12h12";
    public const string Plus = "M6 12h12M12 6v12";
    public const string Warn = "M12 4 3 20h18zM12 10v4.5M12 17.5v.01";
    public const string Check = "M5 12.5 10 17.5 19 7";
    public const string Gear = "M12 9a3 3 0 1 0 0 6a3 3 0 0 0 0-6zM19.4 13.5l1.6 1.2-2 3.4-1.9-.7a7 7 0 0 1-2.1 1.2L14.7 21h-4l-.3-2a7 7 0 0 1-2.1-1.2l-1.9.7-2-3.4 1.6-1.2a7 7 0 0 1 0-2.4L4.4 9.9l2-3.4 1.9.7a7 7 0 0 1 2.1-1.2l.3-2h4l.3 2a7 7 0 0 1 2.1 1.2l1.9-.7 2 3.4-1.6 1.2a7 7 0 0 1 0 2.4z";
    public const string Close = "M6 6l12 12M18 6 6 18";
    public const string Back = "M15 5l-7 7 7 7";
    public const string Trash = "M5 7h14M10 7V4.5h4V7M7 7l1 13h8l1-13";

    /// <summary>Todos os ícones, para o teste que confere se o WPF entende cada traço.</summary>
    public static readonly string[] Todos =
        [Power, Cool, Dry, Fan, Thermometer, Swing, Display, Timer, Moon, Bolt, Leaf, Refresh, Minus, Plus, Warn, Check, Gear, Close, Back, Trash];
}

/// <summary>Uma cor por função, a mesma em toda a tela.</summary>
public static class ArCores
{
    public static readonly SolidColorBrush Power = Pincel("#4ADE80");
    public static readonly SolidColorBrush Temperatura = Pincel("#FB923C");
    public static readonly SolidColorBrush Cool = Pincel("#38BDF8");
    public static readonly SolidColorBrush Dry = Pincel("#2DD4BF");
    public static readonly SolidColorBrush Fan = Pincel("#CBD5E1");
    public static readonly SolidColorBrush Vento = Pincel("#A78BFA");
    public static readonly SolidColorBrush Aleta = Pincel("#F472B6");
    public static readonly SolidColorBrush Luz = Pincel("#FACC15");
    public static readonly SolidColorBrush Timer = Pincel("#FB7185");
    public static readonly SolidColorBrush Desligado = Pincel("#8E939C");

    public static SolidColorBrush Pincel(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}

public static class Ui
{
    /// <summary>Um ícone de traço que pega a cor do texto do controle em que está.</summary>
    public static FrameworkElement Icone(string dados, double tamanho = 16, double traco = 1.8)
    {
        var path = new Path
        {
            Data = Geometry.Parse(dados),
            StrokeThickness = traco,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
        };
        path.SetBinding(Shape.StrokeProperty, new Binding { Path = new PropertyPath(TextElement.ForegroundProperty), RelativeSource = RelativeSource.Self });
        var quadro = new Canvas { Width = 24, Height = 24 };
        quadro.Children.Add(path);
        return new Viewbox { Width = tamanho, Height = tamanho, Child = quadro, IsHitTestVisible = false };
    }

    public static TextBlock Texto(string texto, double tamanho = 12, FontWeight? peso = null, Brush? cor = null)
    {
        var t = new TextBlock { Text = texto, FontSize = tamanho, FontWeight = peso ?? FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
        if (cor is not null) t.Foreground = cor;
        return t;
    }

    /// <summary>Ícone e texto lado a lado (conteúdo de botões).</summary>
    public static StackPanel IconeTexto(string icone, string texto, double tamanho = 15)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.Add(Icone(icone, tamanho));
        p.Children.Add(new TextBlock { Text = texto, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return p;
    }

    public static Brush Recurso(string chave) => (Brush)Application.Current.FindResource(chave);

    public static Style Estilo(string chave) => (Style)Application.Current.FindResource(chave);
}
