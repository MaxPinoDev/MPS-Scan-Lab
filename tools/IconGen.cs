using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

/// <summary>
/// Genera assets\app.ico: dibuja el ícono de MPS Scan Lab (escáner estilizado
/// sobre gradiente azul) en 4 tamaños y lo empaqueta como .ico (entradas PNG).
/// Uso: IconGen.exe <ruta-salida.ico>
/// </summary>
public static class IconGen
{
    [STAThread]
    public static int Main(string[] args)
    {
        string salida = args.Length > 0 ? args[0]
            : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app.ico");

        var tamaños = new[] { 16, 32, 48, 256 };
        var pngs = new List<byte[]>();
        foreach (int t in tamaños) pngs.Add(RenderPng(t));

        using (var fs = new FileStream(salida, FileMode.Create))
        using (var w = new BinaryWriter(fs))
        {
            w.Write((ushort)0);            // reservado
            w.Write((ushort)1);            // tipo: icono
            w.Write((ushort)pngs.Count);   // cantidad de imágenes

            int offset = 6 + 16 * pngs.Count;
            for (int i = 0; i < pngs.Count; i++)
            {
                int t = tamaños[i];
                w.Write((byte)(t >= 256 ? 0 : t)); // ancho (0 = 256)
                w.Write((byte)(t >= 256 ? 0 : t)); // alto
                w.Write((byte)0);                  // colores en paleta
                w.Write((byte)0);                  // reservado
                w.Write((ushort)1);                // planos
                w.Write((ushort)32);               // bits por píxel
                w.Write((uint)pngs[i].Length);     // tamaño del dato
                w.Write((uint)offset);             // offset
                offset += pngs[i].Length;
            }
            foreach (var png in pngs) w.Write(png);
        }

        Console.WriteLine("Ícono generado: " + salida);
        return 0;
    }

    private static byte[] RenderPng(int tamaño)
    {
        double k = tamaño / 256.0;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var fondo = new RectangleGeometry(new Rect(0, 0, tamaño, tamaño), 58 * k, 58 * k);
            dc.PushClip(fondo);
            var grad = new LinearGradientBrush(
                Color.FromRgb(0x0A, 0x84, 0xFF),
                Color.FromRgb(0x00, 0x4F, 0xC6),
                new Point(0, 0), new Point(0, 1));
            dc.DrawRectangle(grad, null, new Rect(0, 0, tamaño, tamaño));

            // Página (con "líneas de texto").
            dc.DrawRoundedRectangle(Brushes.White, null,
                new Rect(88 * k, 52 * k, 80 * k, 104 * k), 8 * k, 8 * k);
            var linea = new SolidColorBrush(Color.FromRgb(0xB9, 0xD6, 0xFF));
            for (int i = 0; i < 5; i++)
                dc.DrawRoundedRectangle(linea, null,
                    new Rect(98 * k, (68 + i * 16) * k, (i == 4 ? 44 : 60) * k, 7 * k), 3 * k, 3 * k);

            // Franja de vidrio del escáner.
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0xCF, 0xE6, 0xFF)), null,
                new Rect(56 * k, 160 * k, 144 * k, 12 * k), 6 * k, 6 * k);

            // Cuerpo del escáner.
            dc.DrawRoundedRectangle(Brushes.White, null,
                new Rect(44 * k, 178 * k, 168 * k, 40 * k), 14 * k, 14 * k);

            // Botón/LED verde.
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x30, 0xD1, 0x58)), null,
                new Point(190 * k, 198 * k), 6 * k, 6 * k);

            dc.Pop();
        }

        var rtb = new RenderTargetBitmap(tamaño, tamaño, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using (var ms = new MemoryStream())
        {
            encoder.Save(ms);
            return ms.ToArray();
        }
    }
}
