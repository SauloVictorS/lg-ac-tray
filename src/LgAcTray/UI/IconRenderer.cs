// The icon drawn in code (the UI's snowflake, as a vector): the tray one changes with the state,
// and the app's .ico comes from here too (LgAcTray.exe --make-icon path.ico).

using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace LgAcTray.UI;

public enum TrayState
{
    /// <summary>Some unit on: blue circle with the white snowflake.</summary>
    On,
    /// <summary>All off: just the snowflake, in the taskbar color.</summary>
    Off,
    /// <summary>No token, no network or a unit with a fault: the snowflake with an amber dot.</summary>
    Attention,
}

public static class IconRenderer
{
    static readonly Geometry Snowflake = Geometry.Parse(UI.Icons.Cool);

    /// <summary>The taskbar is light (the "off" snowflake is drawn dark).</summary>
    public static bool LightTaskbar()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return k?.GetValue("SystemUsesLightTheme") is int v && v == 1;
    }

    public static BitmapSource Render(int px, TrayState state, bool lightTaskbar)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(px / 24.0, px / 24.0));
            var glyphColor = lightTaskbar ? Color.FromRgb(0x2B, 0x2D, 0x31) : Color.FromRgb(0xE6, 0xE8, 0xEC);
            if (state == TrayState.On)
            {
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x0E, 0xA5, 0xE9)), null, new Point(12, 12), 12, 12);
                glyphColor = Colors.White;
                // The smaller snowflake inside the circle.
                dc.PushTransform(new ScaleTransform(0.72, 0.72, 12, 12));
            }
            var pen = new Pen(new SolidColorBrush(glyphColor), state == TrayState.On ? 2.6 : 2.1)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round,
            };
            dc.DrawGeometry(null, pen, Snowflake);
            if (state == TrayState.On) dc.Pop();
            if (state == TrayState.Attention)
            {
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)), new Pen(new SolidColorBrush(lightTaskbar ? Colors.White : Color.FromRgb(0x20, 0x20, 0x20)), 1.2), new Point(18.5, 18.5), 5, 5);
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

    /// <summary>A Windows icon (for the tray). The caller disposes the previous one.</summary>
    public static System.Drawing.Icon CreateIcon(int px, TrayState state, bool lightTaskbar)
    {
        using var ms = new MemoryStream(Png(Render(px, state, lightTaskbar)));
        using var bmp = new System.Drawing.Bitmap(ms);
        var h = bmp.GetHicon();
        try
        {
            // Clone copies the icon (CopyIcon): the new one owns its handle, the temporary one is destroyed.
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

    /// <summary>The app's .ico: the snowflake in the blue circle, in several sizes.</summary>
    public static void SaveIco(string path)
    {
        var frames = new[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 }.Select(s => (s, Png(Render(s, TrayState.On, false)))).ToList();
        File.WriteAllBytes(path, BuildIco(frames));
    }

    /// <summary>An .ico file with PNG frames (accepted by Windows since Vista).</summary>
    static byte[] BuildIco(IReadOnlyList<(int Px, byte[] Png)> frames)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((short)0);
        w.Write((short)1);
        w.Write((short)frames.Count);
        var offset = 6 + 16 * frames.Count;
        foreach (var (px, png) in frames)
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
        foreach (var (_, png) in frames) w.Write(png);
        w.Flush();
        return ms.ToArray();
    }
}
