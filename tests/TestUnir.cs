using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrintLabScan.Services;

/// <summary>
/// Tests de la unión de partes (oficio en 2 pasadas): genera un documento
/// sintético más alto que el cristal, lo "escanea" en dos pasadas con
/// superposición (y variantes: corrimiento horizontal, brillo distinto,
/// superposición grande, sin superposición) y verifica que la unión
/// reconstruya el documento original.
/// </summary>
internal static class TestUnir
{
    private static int _fallos;

    [STAThread]
    private static int Main()
    {
        const int w = 1240, hDoc = 2400, hA = 1700;
        ImageService.LogAutoRecorte += s => Console.WriteLine("   [diag] " + s);
        byte[] doc = GenerarDocumento(w, hDoc, 42);
        var bmpDoc = Crear(doc, w, hDoc);

        // 1) unión exacta: A = filas [0..1700), B = [1350..2400) → solape 350.
        var a = Recortar(bmpDoc, 0, 0, w, hA);
        var b = Recortar(bmpDoc, 0, 1350, w, hDoc - 1350);
        Verificar("unión exacta", a, b, doc, w, 0);

        // 2) superposición grande (la mitad de A vuelve a escanearse).
        var b2 = Recortar(bmpDoc, 0, 850, w, hDoc - 850);
        Verificar("unión con superposición grande", a, b2, doc, w, 0);

        // 3) la segunda pasada quedó corrida 24 px a la derecha.
        var b3 = RecortarDesplazado(bmpDoc, 1350, w, hDoc - 1350, 24);
        Verificar("unión con corrimiento horizontal", a, b3, doc, w, 24);

        // 4) la segunda pasada salió más clara (ganancia del escáner).
        var b4 = Aclarar(b, 30);
        Verificar("unión con diferencia de brillo", a, b4, doc, w, 0);

        // 5) sin superposición → debe fallar de forma controlada.
        var b5 = Recortar(bmpDoc, 0, hA, w, hDoc - hA);
        try
        {
            ImageService.UnirPartes(a, b5);
            Console.WriteLine("FALLA sin superposición: debió lanzar excepción");
            _fallos++;
        }
        catch (Exception ex)
        {
            Console.WriteLine("OK   sin superposición: falla controlada (\"" + Cortar(ex.Message) + "\")");
        }

        // 6) escaneos completos SIN recortar: la segunda pasada termina antes
        //    que la cama y queda una franja de cristal abajo (casi uniforme).
        //    La unión debe conservar la franja y no cortar texto.
        var b6 = ConFranjaCristal(b, 80);
        Verificar("unión con franja de cristal abajo", a, b6, doc, w, 0, 80);

        // 7) el papel se deformó entre pasadas: la segunda pasada quedó
        //    estirada de forma distinta a lo ancho (0→6 px, tipo cuña).
        //    La corrección por columnas debe compensarlo y reconstruir
        //    el documento original sin costura visible.
        var b7 = ConCizallaVertical(bmpDoc, 1350, w, hDoc - 1350, 6);
        Verificar("unión con deformación entre pasadas", a, b7, doc, w, 0);

        // 8) documento con un bloque REALMENTE duplicado (la franja del borde
        //    inferior de A aparece copiada 500 px más abajo, adentro de B):
        //    la unión debe detectar la ambigüedad y fallar de forma controlada.
        var doc8 = (byte[])doc.Clone();
        int franjaDuplicado = 344;
        Buffer.BlockCopy(doc, 1356 * w * 3, doc8, 1856 * w * 3, franjaDuplicado * w * 3);
        var bmpDoc8 = Crear(doc8, w, hDoc);
        var a8 = Recortar(bmpDoc8, 0, 0, w, hA);
        var b8 = Recortar(bmpDoc8, 0, 1350, w, hDoc - 1350);
        try
        {
            ImageService.UnirPartes(a8, b8);
            Console.WriteLine("FALLA bloque duplicado: debió lanzar excepción de ambigüedad");
            _fallos++;
        }
        catch (Exception ex)
        {
            bool esAmbigua = ex.Message.Contains("ambigua");
            Console.WriteLine(esAmbigua
                ? "OK   bloque duplicado: ambigüedad detectada (\"" + Cortar(ex.Message) + "\")"
                : "FALLA bloque duplicado: lanzó otra excepción (\"" + Cortar(ex.Message) + "\")");
            if (!esAmbigua) _fallos++;
        }

        Console.WriteLine(_fallos == 0 ? "TODO OK" : "HUBO FALLOS");
        return _fallos == 0 ? 0 : 1;
    }

    /// <summary>Une y compara contra el documento original.</summary>
    private static void Verificar(string nombre, BitmapSource a, BitmapSource b, byte[] doc, int wDoc, int dxDoc,
        int extraAbajo = 0)
    {
        try
        {
            var unida = ImageService.UnirPartes(a, b);
            int esperadoAlto = doc.Length / 3 / wDoc + extraAbajo;
            if (Math.Abs(unida.PixelHeight - esperadoAlto) > 24)
            {
                Console.WriteLine("FALLA {0}: alto {1}, esperado {2}", nombre, unida.PixelHeight, esperadoAlto);
                _fallos++;
                return;
            }

            byte[] u = Copiar(unida, out int uw, out int st);
            Volcar(unida, "unida_" + nombre.Replace(' ', '_') + ".png");
            int mal = 0; double maxDif = 0;
            for (int y = 48; y < esperadoAlto - extraAbajo - 48; y += 16)
            {
                for (int x = 72 + dxDoc; x < wDoc - 72; x += 16)
                {
                    double du = Media(u, st, uw, unida.PixelHeight, x, y);
                    double dd = Media(doc, wDoc * 3, wDoc, esperadoAlto, x - dxDoc, y);
                    double d = Math.Abs(du - dd);
                    if (d > maxDif) maxDif = d;
                    if (d > 45) mal++;
                }
            }
            if (mal > 0)
            {
                Console.WriteLine("FALLA {0}: {1} bloques mal alineados (dif máx {2:0})", nombre, mal, maxDif);
                _fallos++;
            }
            else
            {
                Console.WriteLine("OK   {0}: {1}×{2}, dif máx {3:0}", nombre, unida.PixelWidth, unida.PixelHeight, maxDif);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("FALLA {0}: excepción \"{1}\"", nombre, Cortar(ex.Message));
            _fallos++;
        }
    }

    // ---- generadores sintéticos ----

    /// <summary>
    /// Documento sintético realista: párrafos de 2-6 renglones con paso
    /// variable, sangrías y silencios entre párrafos (no periódico, como una
    /// carta verdadera).
    /// </summary>
    private static byte[] GenerarDocumento(int w, int h, int seed)
    {
        var rnd = new Random(seed);
        var b = new byte[w * 3 * h];
        for (int i = 0; i < b.Length; i++) b[i] = 255; // fondo blanco
        int y = 30;
        while (y < h - 60)
        {
            int renglones = 2 + rnd.Next(5);
            for (int l = 0; l < renglones && y < h - 60; l++)
            {
                int x = 90 + rnd.Next(60);
                int fin = w - 90 - rnd.Next(200);
                while (x < fin)
                {
                    int ancho = 20 + rnd.Next(140);
                    if (rnd.Next(5) > 0)
                    {
                        byte g = (byte)(30 + rnd.Next(120));
                        int yFin = Math.Min(y + 8, h - 40);
                        int xFin = Math.Min(x + ancho, fin);
                        for (int yy = y; yy < yFin; yy++)
                            for (int xx = x; xx < xFin; xx++)
                            {
                                int o = (yy * w + xx) * 3;
                                b[o] = g; b[o + 1] = g; b[o + 2] = g;
                            }
                    }
                    x += ancho + 8 + rnd.Next(20);
                }
                y += 10 + rnd.Next(12); // paso variable entre renglones
            }
            y += 18 + rnd.Next(30); // silencio entre párrafos
        }
        return b;
    }

    private static BitmapSource Crear(byte[] bgr24, int w, int h)
    {
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, bgr24, w * 3);
        bmp.Freeze();
        return bmp;
    }

    private static BitmapSource Recortar(BitmapSource src, int x, int y, int w, int h)
    {
        var c = new CroppedBitmap(src, new Int32Rect(x, y, w, h));
        c.Freeze();
        return c;
    }

    /// <summary>Recorta el documento pero corrido dx px a la derecha (borde blanco a la izquierda).</summary>
    private static BitmapSource RecortarDesplazado(BitmapSource src, int y0, int w, int h, int dx)
    {
        var origen = Copiar(src, out int sw, out int st);
        var b = new byte[w * 3 * h];
        for (int i = 0; i < b.Length; i++) b[i] = 255;
        for (int y = 0; y < h; y++)
        {
            int filas = Math.Min(w - dx, sw);
            for (int x = 0; x < filas; x++)
            {
                int oOrigen = (y0 + y) * st + x * 3;
                int oDest = (y * w + x + dx) * 3;
                b[oDest] = origen[oOrigen];
                b[oDest + 1] = origen[oOrigen + 1];
                b[oDest + 2] = origen[oOrigen + 2];
            }
        }
        return Crear(b, w, h);
    }

    private static BitmapSource Aclarar(BitmapSource src, int delta)
    {
        var b = Copiar(src, out int w, out int st);
        var r = new byte[b.Length];
        for (int i = 0; i < b.Length; i++) r[i] = (byte)Math.Min(255, b[i] + delta);
        return Crear(r, w, src.PixelHeight);
    }

    /// <summary>Agrega una franja de cristal (gris con ruido leve) abajo de la imagen.</summary>
    private static BitmapSource ConFranjaCristal(BitmapSource src, int franja)
    {
        var b = Copiar(src, out int w, out int st);
        var rnd = new Random(7);
        var r = new byte[(src.PixelHeight + franja) * st];
        Buffer.BlockCopy(b, 0, r, 0, b.Length);
        for (int y = src.PixelHeight; y < src.PixelHeight + franja; y++)
            for (int x = 0; x < w; x++)
            {
                byte g = (byte)(228 + rnd.Next(6));
                int o = y * st + x * 3;
                r[o] = g; r[o + 1] = g; r[o + 2] = g;
            }
        return Crear(r, w, src.PixelHeight + franja);
    }

    /// <summary>
    /// Segunda pasada "deformada": el contenido del documento aparece corrido
    /// verticalmente de forma progresiva (0 px en la izquierda → 'cizalla' px
    /// en la derecha), como cuando el papel se estira distinto entre pasadas.
    /// </summary>
    private static BitmapSource ConCizallaVertical(BitmapSource src, int y0Doc, int w, int h, int cizalla)
    {
        var origen = Copiar(src, out int sw, out int st);
        var b = new byte[w * 3 * h];
        for (int i = 0; i < b.Length; i++) b[i] = 255;
        for (int y = 0; y < h; y++)
        {
            int filaOrigen = (y0Doc + y) * st;
            int filaDest = y * w * 3;
            for (int x = 0; x < w; x++)
            {
                int corrimiento = (int)Math.Round((double)cizalla * x / (w - 1));
                int ySrc = y - corrimiento;
                if (ySrc < 0 || y0Doc + ySrc >= src.PixelHeight) continue;
                int oOrigen = filaOrigen - corrimiento * st + x * 3;
                b[filaDest + x * 3] = origen[oOrigen];
                b[filaDest + x * 3 + 1] = origen[oOrigen + 1];
                b[filaDest + x * 3 + 2] = origen[oOrigen + 2];
            }
        }
        return Crear(b, w, h);
    }

    private static byte[] Copiar(BitmapSource bmp, out int w, out int stride)
    {
        w = bmp.PixelWidth;
        stride = w * 3;
        var b = new byte[stride * bmp.PixelHeight];
        bmp.CopyPixels(b, stride, 0);
        return b;
    }

    /// <summary>Media de luminancia de un bloque 7×7 centrado en (x,y).</summary>
    private static double Media(byte[] b, int stride, int w, int h, int cx, int cy)
    {
        double s = 0; int n = 0;
        for (int y = cy - 3; y <= cy + 3; y++)
        {
            if (y < 0 || y >= h) continue;
            for (int x = cx - 3; x <= cx + 3; x++)
            {
                if (x < 0 || x >= w) continue;
                int o = y * stride + x * 3;
                s += (b[o] + b[o + 1] + b[o + 2]) / 3.0;
                n++;
            }
        }
        return n > 0 ? s / n : 255;
    }

    private static void Volcar(BitmapSource bmp, string nombre)
    {
        try
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = System.IO.File.Create(System.IO.Path.Combine(System.IO.Path.GetTempPath(), nombre)))
                enc.Save(fs);
        }
        catch { }
    }

    private static string Cortar(string s)
    {
        int i = s.IndexOf('.');
        return i > 0 ? s.Substring(0, i) : s;
    }
}
