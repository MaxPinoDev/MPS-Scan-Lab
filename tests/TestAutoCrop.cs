using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrintLabScan.Core;
using PrintLabScan.Services;

/// <summary>
/// Test de consola para DetectarContenido con imágenes sintéticas.
/// Compilar: build_test.cmd   |   Ejecutar: bin\test\TestAutoCrop.exe
/// </summary>
public static class TestAutoCrop
{
    private static int _fallas;

    private static void Verificar(string nombre, NormRect r, double ex, double ey, double ew, double eh, double tolerancia = 0.02)
    {
        bool completa = r.W >= 0.999 && r.H >= 0.999;
        bool ok = Math.Abs(r.X - ex) < tolerancia && Math.Abs(r.Y - ey) < tolerancia &&
                  Math.Abs(r.W - ew) < tolerancia && Math.Abs(r.H - eh) < tolerancia;
        if (!ok) _fallas++;
        Console.WriteLine($"{(ok ? "OK  " : "FALLA")} {nombre}: rect=({r.X:0.000},{r.Y:0.000}) {r.W:0.000}x{r.H:0.000} esperado=({ex:0.000},{ey:0.000}) {ew:0.000}x{eh:0.000}");
    }

    private static void VerificarCompleta(string nombre, NormRect r)
    {
        bool ok = r.W >= 0.999 && r.H >= 0.999;
        if (!ok) _fallas++;
        Console.WriteLine($"{(ok ? "OK  " : "FALLA")} {nombre}: se esperaba SIN recorte y dio ({r.X:0.000},{r.Y:0.000}) {r.W:0.000}x{r.H:0.000}");
    }

    /// <summary>Genera una imagen Bgr32 con nivel de fondo y un rectángulo de contenido.</summary>
    private static BitmapSource Generar(int ancho, int alto, byte fondo, byte contenido, int cx, int cy, int cw, int ch, int ruido = 3, Random azar = null)
    {
        var wb = new WriteableBitmap(ancho, alto, 96, 96, PixelFormats.Bgr32, null);
        int stride = ancho * 4;
        var buf = new byte[stride * alto];
        azar = azar ?? new Random(12345);
        for (int y = 0; y < alto; y++)
        {
            int fila = y * stride;
            for (int x = 0; x < ancho; x++)
            {
                bool dentro = x >= cx && x < cx + cw && y >= cy && y < cy + ch;
                byte v = dentro ? contenido : fondo;
                int n = azar.Next(-ruido, ruido + 1);
                byte b = (byte)Math.Max(0, Math.Min(255, v + n));
                int i = fila + x * 4;
                buf[i] = b; buf[i + 1] = b; buf[i + 2] = b; buf[i + 3] = 255;
            }
        }
        wb.WritePixels(new Int32Rect(0, 0, ancho, alto), buf, stride, 0);
        wb.Freeze();
        return wb;
    }

    /// <summary>Imagen con fondo + varios rectángulos (para composiciones).</summary>
    private static BitmapSource GenerarMulti(int ancho, int alto, byte fondo, params (int x, int y, int w, int h, byte v)[] rects)
    {
        var azarLocal = new Random(777);
        var wb = new WriteableBitmap(ancho, alto, 96, 96, PixelFormats.Bgr32, null);
        int stride = ancho * 4;
        var buf = new byte[stride * alto];
        for (int y = 0; y < alto; y++)
        {
            int fila = y * stride;
            for (int x = 0; x < ancho; x++)
            {
                byte v = fondo;
                foreach (var r in rects)
                    if (x >= r.x && x < r.x + r.w && y >= r.y && y < r.y + r.h) v = r.v;
                int n = azarLocal.Next(-3, 4);
                byte b = (byte)Math.Max(0, Math.Min(255, v + n));
                int i = fila + x * 4;
                buf[i] = b; buf[i + 1] = b; buf[i + 2] = b; buf[i + 3] = 255;
            }
        }
        wb.WritePixels(new Int32Rect(0, 0, ancho, alto), buf, stride, 0);
        wb.Freeze();
        return wb;
    }

    [STAThread]
    public static void Main(string[] args)
    {
        // Modo archivo: TestAutoCrop.exe <imagen.png> → detecta y muestra el rect.
        if (args.Length > 0)
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.UriSource = new Uri(args[0], UriKind.Absolute);
            bi.EndInit();
            bi.Freeze();
            var rect = ImageService.DetectarContenido(bi, 12);
            Console.WriteLine($"Archivo: {bi.PixelWidth}×{bi.PixelHeight}");
            Console.WriteLine($"Rect: X={rect.X:0.####} Y={rect.Y:0.####} W={rect.W:0.####} H={rect.H:0.####}");
            Console.WriteLine($"Píxeles: ({(int)(rect.X * bi.PixelWidth)},{(int)(rect.Y * bi.PixelHeight)}) " +
                $"{(int)(rect.W * bi.PixelWidth)}×{(int)(rect.H * bi.PixelHeight)}");
            return;
        }

        var azar = new Random(42);

        // Caso real del usuario: cama del escáner GRISÁCEA (215) y cédula oscura.
        // Imagen 2550x3163 (300 dpi, ~media carta). Cédula en (300,400) 1400x900.
        var img1 = Generar(2550, 3163, 215, 150, 300, 400, 1400, 900, 3, azar);
        Verificar("Cédula oscura sobre cama grisácea", ImageService.DetectarContenido(img1, 20),
            300.0 / 2550, 400.0 / 3163, 1400.0 / 2550, 900.0 / 3163);

        // Caso inverso: cama oscura (200) y documento claro (245).
        var img2 = Generar(2550, 3163, 200, 245, 250, 350, 2000, 2600, 3, azar);
        Verificar("Hoja clara sobre cama oscura", ImageService.DetectarContenido(img2, 20),
            250.0 / 2550, 350.0 / 3163, 2000.0 / 2550, 2600.0 / 3163);

        // Página en blanco (todo fondo uniforme): NO debe recortar.
        var img3 = Generar(2550, 3163, 240, 240, 0, 0, 0, 0, 2, azar);
        VerificarCompleta("Página en blanco", ImageService.DetectarContenido(img3, 20));

        // Documento a página COMPLETA (borde a borde): no debe recortar nada.
        var img4 = Generar(2550, 3163, 235, 180, 0, 0, 2550, 3163, 3, azar);
        VerificarCompleta("Documento a página completa (full-bleed)", ImageService.DetectarContenido(img4, 20));

        // Documento grande (90% de la cama): debe recortar justo los márgenes.
        var img6 = Generar(2550, 3163, 235, 190, 127, 158, 2295, 2847, 3, azar);
        Verificar("Documento al 90% de la cama", ImageService.DetectarContenido(img6, 20),
            127.0 / 2550, 158.0 / 3163, 2295.0 / 2550, 2847.0 / 3163, 0.03);

        // Cédula CLARA sobre cama grisácea (plástico blanco 248 vs cama 212).
        var img5 = Generar(2550, 3163, 212, 248, 500, 600, 1300, 850, 3, azar);
        Verificar("Cédula clara sobre cama grisácea", ImageService.DetectarContenido(img5, 20),
            500.0 / 2550, 600.0 / 3163, 1300.0 / 2550, 850.0 / 3163);

        // CASO REAL DEL USUARIO: cédula apoyada sobre una HOJA BLANCA que no
        // cubre todo el cristal (franja gris visible abajo).
        // El fondo conectado = hoja + franja; el contenido aislado = la cédula.
        var img7 = GenerarMulti(2550, 3163, 205,
            (0, 0, 2550, 2970, (byte)250),   // hoja blanca
            (300, 400, 1400, 900, (byte)150)); // cédula oscura sobre la hoja
        Verificar("Cédula sobre hoja blanca + franja de cristal", ImageService.DetectarContenido(img7, 20),
            300.0 / 2550, 400.0 / 3163, 1400.0 / 2550, 900.0 / 3163);

        // CASO REAL 2: hoja FLOTANTE (cristal visible a los 4 lados) con la cédula
        // apoyada encima. Nivel 1 detecta hoja+cédula; el nivel 2 debe quedarse
        // SOLO con la cédula.
        var img9 = GenerarMulti(2550, 3163, 205,
            (100, 120, 2350, 2750, (byte)250),   // hoja flotante en la cama
            (300, 400, 1400, 900, (byte)150));   // cédula sobre la hoja
        Verificar("Cédula sobre hoja flotante (cristal a los 4 lados)", ImageService.DetectarContenido(img9, 20),
            300.0 / 2550, 400.0 / 3163, 1400.0 / 2550, 900.0 / 3163);

        // Página de texto a página completa (papel ocupa todo): recorta al bloque de texto.
        var img8 = GenerarMulti(2550, 3163, 250,
            (250, 300, 2050, 2560, (byte)120)); // bloque de "texto"
        Verificar("Página llena: recorta al bloque de texto", ImageService.DetectarContenido(img8, 20),
            250.0 / 2550, 300.0 / 3163, 2050.0 / 2550, 2560.0 / 3163, 0.03);

        Console.WriteLine(_fallas == 0 ? "\nTODO OK" : $"\n{_fallas} TESTS FALLARON");
        Environment.Exit(_fallas == 0 ? 0 : 1);
    }
}
