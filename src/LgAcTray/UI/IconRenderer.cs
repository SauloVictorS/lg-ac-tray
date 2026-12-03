// O ícone desenhado em código (o floco de neve da tela, em vetor): o da bandeja muda com o estado,
// e o .ico do app sai daqui também (LgAcTray.exe --gerar-icone caminho.ico).

using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace LgAcTray.UI;

public enum IconeEstado
{
    /// <summary>Algum ar ligado: círculo azul com o floco branco.</summary>
    Ligado,
    /// <summary>Todos desligados: só o floco, na cor da barra de tarefas.</summary>
    Desligado,
    /// <summary>Sem token, sem rede ou aparelho com falha: o floco com um ponto âmbar.</summary>
    Atencao,
}

public static class IconRenderer
{
    static readonly Geometry Floco = Geometry.Parse(UI.Icones.Cool);

    /// <summary>A barra de tarefas está clara (o floco "desligado" fica escuro).</summary>
    public static bool BarraClara()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return k?.GetValue("SystemUsesLightTheme") is int v && v == 1;
    }

    public static BitmapSource Desenhar(int px, IconeEstado estado, bool barraClara)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(px / 24.0, px / 24.0));
            var corGlifo = barraClara ? Color.FromRgb(0x2B, 0x2D, 0x31) : Color.FromRgb(0xE6, 0xE8, 0xEC);
            if (estado == IconeEstado.Ligado)
            {
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x0E, 0xA5, 0xE9)), null, new Point(12, 12), 12, 12);
                corGlifo = Colors.White;
                // O floco menor dentro do círculo.
                dc.PushTransform(new ScaleTransform(0.72, 0.72, 12, 12));
            }
            var caneta = new Pen(new SolidColorBrush(corGlifo), estado == IconeEstado.Ligado ? 2.6 : 2.1)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round,
            };
            dc.DrawGeometry(null, caneta, Floco);
            if (estado == IconeEstado.Ligado) dc.Pop();
            if (estado == IconeEstado.Atencao)
            {
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)), new Pen(new SolidColorBrush(barraClara ? Colors.White : Color.FromRgb(0x20, 0x20, 0x20)), 1.2), new Point(18.5, 18.5), 5, 5);
            }
            dc.Pop();
        }
        var rtb = new RenderTargetBitmap(px, px, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    static byte[] Png(BitmapSource b)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(b));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>Um ícone do Windows (para a bandeja). O chamador descarta o anterior.</summary>
    public static System.Drawing.Icon Icone(int px, IconeEstado estado, bool barraClara)
    {
        using var ms = new MemoryStream(Png(Desenhar(px, estado, barraClara)));
        using var bmp = new System.Drawing.Bitmap(ms);
        var h = bmp.GetHicon();
        try
        {
            // Clone copia o ícone (CopyIcon): o novo é dono do seu handle, o temporário é destruído.
            using var tmp = System.Drawing.Icon.FromHandle(h);
            return (System.Drawing.Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(h);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr h);

    /// <summary>O .ico do app: o floco no círculo azul, em vários tamanhos.</summary>
    public static void SalvarIco(string caminho)
    {
        var quadros = new[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 }.Select(s => (s, Png(Desenhar(s, IconeEstado.Ligado, false)))).ToList();
        File.WriteAllBytes(caminho, Ico(quadros));
    }

    /// <summary>Um arquivo .ico com quadros PNG (aceito pelo Windows desde o Vista).</summary>
    static byte[] Ico(IReadOnlyList<(int Px, byte[] Png)> quadros)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((short)0);
        w.Write((short)1);
        w.Write((short)quadros.Count);
        var offset = 6 + 16 * quadros.Count;
        foreach (var (px, png) in quadros)
        {
            w.Write((byte)(px >= 256 ? 0 : px));
            w.Write((byte)(px >= 256 ? 0 : px));
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((short)1);
            w.Write((short)32);
            w.Write(png.Length);
            w.Write(offset);
            offset += png.Length;
        }
        foreach (var (_, png) in quadros) w.Write(png);
        w.Flush();
        return ms.ToArray();
    }
}
