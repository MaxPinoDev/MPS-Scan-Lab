using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrintLabScan.Services;

namespace PrintLabScan.Core
{
    /// <summary>
    /// Modo de color del escaneo.
    /// </summary>
    public enum ColorMode
    {
        Color = 0,
        EscalaDeGrises = 1,
        BlancoYNegro = 2
    }

    /// <summary>
    /// Rotación de una página (en grados, sentido horario).
    /// </summary>
    public enum PageRotation
    {
        Ninguna = 0,
        Noventa = 90,
        CientoOchenta = 180,
        DoscientosSetenta = 270
    }

    /// <summary>
    /// Rectángulo normalizado (0..1) sobre el cristal del escáner.
    /// X/Y = esquina superior izquierda.
    /// </summary>
    public struct NormRect
    {
        public double X;
        public double Y;
        public double W;
        public double H;

        public NormRect(double x, double y, double w, double h)
        {
            X = x; Y = y; W = w; H = h;
        }

        public static NormRect Full => new NormRect(0, 0, 1, 1);

        public void Clamp()
        {
            X = Math.Max(0, Math.Min(1, X));
            Y = Math.Max(0, Math.Min(1, Y));
            W = Math.Max(0.01, Math.Min(1 - X, W));
            H = Math.Max(0.01, Math.Min(1 - Y, H));
        }
    }

    /// <summary>
    /// Una página escaneada. Conserva los bytes JPEG originales tal como llegaron
    /// del escáner (sin recompresión) más la rotación aplicada por el usuario.
    /// </summary>
    public class ScanPage : IDisposable
    {
        private bool _disposed;

        /// <summary>Número de página mostrado (1-based), recalculado por la lista.</summary>
        public int Numero { get; set; }

        /// <summary>Bytes JPEG crudos del escáner (sin recortar, sin rotar).</summary>
        public byte[] JpegOriginal { get; private set; }

        /// <summary>Ancho en píxeles de la imagen original.</summary>
        public int AnchoPx { get; private set; }

        /// <summary>Alto en píxeles de la imagen original.</summary>
        public int AltoPx { get; private set; }

        /// <summary>Resolución (dpi) con la que se escaneó.</summary>
        public int Dpi { get; set; }

        /// <summary>Rotación aplicada por el usuario.</summary>
        public PageRotation Rotacion { get; set; }

        /// <summary>Recorte aplicado por el usuario, en coordenadas normalizadas de la imagen ORIGINAL.</summary>
        public NormRect? Recorte { get; set; }

        /// <summary>Resolución efectiva tras el recorte (para calcular tamaños físicos).</summary>
        public double DpiEfectivo => Recorte.HasValue ? Dpi * Math.Max(Recorte.Value.W, 0.01) : Dpi;

        /// <summary>Tamaño físico del área útil recortada, en mm.</summary>
        public (double ancho, double alto) TamanoFisicoMm
        {
            get
            {
                double frac = Recorte?.W ?? 1.0;
                double fracH = Recorte?.H ?? 1.0;
                double mmAncho = AnchoPx * frac * 25.4 / Math.Max(Dpi, 1);
                double mmAlto = AltoPx * fracH * 25.4 / Math.Max(Dpi, 1);
                bool rotada = ((int)Rotacion) % 180 != 0;
                return rotada ? (mmAlto, mmAncho) : (mmAncho, mmAlto);
            }
        }

        public ScanPage(byte[] jpeg, int dpi)
        {
            JpegOriginal = jpeg ?? throw new ArgumentNullException(nameof(jpeg));
            Dpi = dpi;

            // Leer dimensiones desde el encabezado JPEG (sin decodificar todo el bitmap).
            (AnchoPx, AltoPx) = LeerDimensionesJpeg(jpeg);
        }

        /// <summary>
        /// Bitmap completo listo para mostrar, con rotación y recorte aplicados.
        /// Utiliza decodificación perezosa de WPF.
        /// </summary>
        public BitmapSource CrearBitmapVisual(int? maxLado = null)
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            using (var ms = new MemoryStream(JpegOriginal))
            {
                bi.StreamSource = ms;
                bi.EndInit();
            }
            bi.Freeze();

            BitmapSource actual = bi;

            if (Recorte.HasValue)
            {
                var r = Recorte.Value;
                var crop = new CroppedBitmap(bi, new System.Windows.Int32Rect(
                    (int)Math.Round(r.X * bi.PixelWidth),
                    (int)Math.Round(r.Y * bi.PixelHeight),
                    Math.Max(1, (int)Math.Round(r.W * bi.PixelWidth)),
                    Math.Max(1, (int)Math.Round(r.H * bi.PixelHeight))));
                crop.Freeze();
                actual = crop;
            }

            if (Rotacion != PageRotation.Ninguna)
            {
                var tb = new TransformedBitmap(actual, new RotateTransform((int)Rotacion));
                tb.Freeze();
                actual = tb;
            }

            if (maxLado.HasValue)
            {
                int lado = Math.Max(actual.PixelWidth, actual.PixelHeight);
                if (lado > maxLado.Value)
                {
                    double escala = (double)maxLado.Value / lado;
                    var tb2 = new TransformedBitmap(actual, new ScaleTransform(escala, escala));
                    tb2.Freeze();
                    actual = tb2;
                }
            }

            return actual;
        }

        /// <summary>Bytes de la imagen ya recortada y rotada, como JPEG con calidad dada.</summary>
        public byte[] ExportarJpeg(int calidad = 90)
        {
            var bmp = CrearBitmapVisual();
            return ImageService.CodificarJpeg(bmp, calidad);
        }

        public byte[] ExportarPng()
        {
            var bmp = CrearBitmapVisual();
            return ImageService.CodificarPng(bmp);
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                JpegOriginal = null;
                _disposed = true;
            }
        }

        /// <summary>
        /// Lee el ancho/alto del primer SOF de un JPEG.
        /// </summary>
        private static (int, int) LeerDimensionesJpeg(byte[] jpeg)
        {
            try
            {
                int i = 2;
                while (i + 9 < jpeg.Length)
                {
                    if (jpeg[i] != 0xFF) { i++; continue; }
                    byte marker = jpeg[i + 1];
                    if (marker == 0xD8 || (marker >= 0xD0 && marker <= 0xD7) || marker == 0x01)
                    {
                        i += 2;
                        continue;
                    }
                    int len = (jpeg[i + 2] << 8) | jpeg[i + 3];
                    if (marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC)
                    {
                        int alto = (jpeg[i + 5] << 8) | jpeg[i + 6];
                        int ancho = (jpeg[i + 7] << 8) | jpeg[i + 8];
                        return (ancho, alto);
                    }
                    i += 2 + len;
                }
            }
            catch { }
            // Fallback: decodificar.
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            using (var ms = new MemoryStream(jpeg)) { bi.StreamSource = ms; bi.EndInit(); }
            return (bi.PixelWidth, bi.PixelHeight);
        }
    }

    /// <summary>
    /// Lista de páginas con utilidades de reordenamiento.
    /// </summary>
    public class PaginaEventArgs : EventArgs
    {
        public ScanPage Pagina { get; }
        public PaginaEventArgs(ScanPage pagina) { Pagina = pagina; }
    }
}
