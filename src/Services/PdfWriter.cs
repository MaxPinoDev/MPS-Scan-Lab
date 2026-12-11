using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace PrintLabScan.Services
{
    /// <summary>
    /// Escritor PDF minimalista y sin dependencias: multipágina con imágenes JPEG
    /// embebidas tal cual (DCTDecode, sin recompresión).
    ///
    /// Esquema de objetos:
    ///   1 = Catálogo, 2 = Pages.
    ///   Por página i (0-based): contenido = 3+3i, imagen = 4+3i, página = 5+3i.
    /// </summary>
    public static class PdfWriter
    {
        /// <summary>
        /// Crea un PDF multipágina a partir de páginas JPEG.
        /// </summary>
        public static void EscribirPdf(string ruta, List<EntradaPaginaPdf> paginas)
        {
            if (paginas == null || paginas.Count == 0)
                throw new ArgumentException("No hay páginas para exportar.");

            var salida = new MemoryStream();
            var offsets = new SortedDictionary<int, long>(); // número de objeto → offset

            EscribirTexto(salida, "%PDF-1.4\n%\u00E2\u00E3\u00CF\u00D3\n");

            // Objeto 1: catálogo.
            offsets[1] = salida.Length;
            EscribirTexto(salida, "1 0 obj\n<</Type/Catalog/Pages 2 0 R>>\nendobj\n");

            // Objeto 2: árbol de páginas.
            var kids = string.Join(" ", Enumerable.Range(0, paginas.Count).Select(i => $"{5 + 3 * i} 0 R"));
            offsets[2] = salida.Length;
            EscribirTexto(salida, $"2 0 obj\n<</Type/Pages/Kids[{kids}]/Count {paginas.Count}>>\nendobj\n");

            for (int i = 0; i < paginas.Count; i++)
            {
                var p = paginas[i];
                int objContenido = 3 + 3 * i;
                int objImagen = 4 + 3 * i;
                int objPagina = 5 + 3 * i;

                bool rotada = ((int)p.Rotacion) % 180 != 0;
                double wPt = (rotada ? p.AltoPx : p.AnchoPx) * 72.0 / Math.Max(1, p.Dpi);
                double hPt = (rotada ? p.AnchoPx : p.AltoPx) * 72.0 / Math.Max(1, p.Dpi);

                string matriz;
                switch (p.Rotacion)
                {
                    case Core.PageRotation.Noventa:
                        matriz = $"0 {F(wPt)} {F(-hPt)} 0 {F(hPt)} 0";
                        break;
                    case Core.PageRotation.CientoOchenta:
                        matriz = $"{F(-wPt)} 0 0 {F(-hPt)} {F(wPt)} {F(hPt)}";
                        break;
                    case Core.PageRotation.DoscientosSetenta:
                        matriz = $"0 {F(-wPt)} {F(hPt)} 0 0 {F(wPt)}";
                        break;
                    default:
                        matriz = $"{F(wPt)} 0 0 {F(hPt)} 0 0";
                        break;
                }

                // Objeto de contenido.
                var contenido = Encoding.ASCII.GetBytes($"q {matriz} cm /Im{objImagen} Do Q");
                offsets[objContenido] = salida.Length;
                EscribirTexto(salida, $"{objContenido} 0 obj\n<</Length {contenido.Length}>>\nstream\n");
                salida.Write(contenido, 0, contenido.Length);
                EscribirTexto(salida, "\nendstream\nendobj\n");

                // Objeto de imagen (JPEG embebido sin recompresión).
                offsets[objImagen] = salida.Length;
                EscribirTexto(salida,
                    $"{objImagen} 0 obj\n<</Type/XObject/Subtype/Image/Width {p.AnchoPx}/Height {p.AltoPx}" +
                    $"/ColorSpace/DeviceRGB/BitsPerComponent 8/Filter/DCTDecode/Length {p.Jpeg.Length}>>\nstream\n");
                salida.Write(p.Jpeg, 0, p.Jpeg.Length);
                EscribirTexto(salida, "\nendstream\nendobj\n");

                // Objeto de página.
                offsets[objPagina] = salida.Length;
                EscribirTexto(salida,
                    $"{objPagina} 0 obj\n<</Type/Page/Parent 2 0 R/MediaBox [0 0 {F(wPt)} {F(hPt)}]" +
                    $"/Resources<</XObject<</Im{objImagen} {objImagen} 0 R>>>>" +
                    $"/Contents {objContenido} 0 R>>\nendobj\n");
            }

            long inicioXref = salida.Length;
            int totalObjetos = 2 + paginas.Count * 3;

            var sb = new StringBuilder();
            sb.Append("xref\n0 ").Append(totalObjetos + 1).Append('\n');
            sb.Append("0000000000 65535 f \n");
            for (int n = 1; n <= totalObjetos; n++)
            {
                long off = offsets.ContainsKey(n) ? offsets[n] : 0;
                sb.Append(off.ToString(CultureInfo.InvariantCulture).PadLeft(10, '0'))
                  .Append(" 00000 n \n");
            }
            sb.Append("trailer\n<</Size ").Append(totalObjetos + 1)
              .Append("/Root 1 0 R>>\nstartxref\n").Append(inicioXref).Append("\n%%EOF\n");
            EscribirTexto(salida, sb.ToString());

            File.WriteAllBytes(ruta, salida.ToArray());
        }

        private static string F(double v)
            => v.ToString("0.####", CultureInfo.InvariantCulture);

        private static void EscribirTexto(Stream s, string texto)
        {
            var bytes = Encoding.GetEncoding(28591).GetBytes(texto); // ISO-8859-1 (Latin-1)
            s.Write(bytes, 0, bytes.Length);
        }
    }

    /// <summary>Una página para el PDF.</summary>
    public class EntradaPaginaPdf
    {
        public byte[] Jpeg { get; set; }
        public int AnchoPx { get; set; }
        public int AltoPx { get; set; }
        public Core.PageRotation Rotacion { get; set; }
        public int Dpi { get; set; }
    }
}
