using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PrintLabScan.Services
{
    /// <summary>
    /// Utilidades de imagen: codificación, recorte automático propio (mejorado)
    /// y detección de bordes del documento.
    /// </summary>
    public static class ImageService
    {
        public static byte[] CodificarJpeg(BitmapSource fuente, int calidad = 90)
        {
            var encoder = new JpegBitmapEncoder { QualityLevel = calidad };
            encoder.Frames.Add(BitmapFrame.Create(fuente));
            using (var ms = new MemoryStream())
            {
                encoder.Save(ms);
                return ms.ToArray();
            }
        }

        public static byte[] CodificarPng(BitmapSource fuente)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(fuente));
            using (var ms = new MemoryStream())
            {
                encoder.Save(ms);
                return ms.ToArray();
            }
        }

        /// <summary>
        /// Copia de un BitmapSource a un buffer BGR de 8 bits (para análisis rápido).
        /// </summary>
        public static (byte[] pixeles, int ancho, int alto, int stride) CopiarBgr(BitmapSource fuente)
        {
            // Convertir SIEMPRE a Bgr24 (3 bytes por píxel): los JPEG decodifican
            // como Bgr32 (4 bytes) y mezclar formatos corrompe el análisis.
            if (fuente.Format != PixelFormats.Bgr24)
            {
                var conv = new FormatConvertedBitmap(fuente, PixelFormats.Bgr24, null, 0);
                conv.Freeze();
                fuente = conv;
            }
            int ancho = fuente.PixelWidth;
            int alto = fuente.PixelHeight;
            int bits = 3;
            int stride = ((ancho * bits + 3) / 4) * 4;
            var buffer = new byte[stride * alto];
            fuente.CopyPixels(buffer, stride, 0);
            return (buffer, ancho, alto, stride);
        }

        /// <summary>
        /// Recorte automático PROPIO del contenido, por INUNDACIÓN desde los bordes:
        /// el fondo es todo lo que se conecta con el borde de la imagen a través de
        /// colores parecidos (el cristal, la hoja de apoyo, sombras suaves); el
        /// documento es lo que queda aislado. Así se recorta SOLO al documento, ya sea
        /// una cédula directamente sobre el cristal o apoyada sobre una hoja blanca
        /// con el cristal visible en una esquina.
        /// A diferencia del recorte del driver de Brother, este es determinista y
        /// nunca recorta más allá del contenido detectado.
        /// Devuelve un rectángulo normalizado (0..1).
        /// </summary>
        public static Core.NormRect DetectarContenido(BitmapSource fuente, int margenPx)
        {
            var (pix, ancho, alto, stride) = CopiarBgr(fuente);
            if (ancho < 8 || alto < 8) return Core.NormRect.Full;

            // Grilla gruesa (celdas de ~"paso" px): rapidez + promediado anti-ruido.
            int paso = Math.Max(1, Math.Min(ancho, alto) / 256);
            int gw = (ancho + paso - 1) / paso;
            int gh = (alto + paso - 1) / paso;

            // 1) Luminancia y croma (r−b) promedio por celda. El croma permite
            //    distinguir un documento COLORIDO (cédula rosada/azulada) de un
            //    fondo blanco o grisáceo aunque la luminancia se parezca.
            var lum = new int[gw * gh];
            var rC = new int[gw * gh];
            var bC = new int[gw * gh];
            for (int cy = 0; cy < gh; cy++)
            {
                int y0 = cy * paso, y1 = Math.Min(alto, y0 + paso);
                for (int cx = 0; cx < gw; cx++)
                {
                    int x0 = cx * paso, x1 = Math.Min(ancho, x0 + paso);
                    long s = 0, sR = 0, sB = 0, n = 0;
                    for (int y = y0; y < y1; y++)
                    {
                        int fila = y * stride;
                        for (int x = x0; x < x1; x++)
                        {
                            int i = fila + x * 3;
                            s += (pix[i + 2] * 299 + pix[i + 1] * 587 + pix[i] * 114) / 1000;
                            sR += pix[i + 2];
                            sB += pix[i];
                            n++;
                        }
                    }
                    if (n == 0) n = 1;
                    lum[cy * gw + cx] = (int)(s / n);
                    rC[cy * gw + cx] = (int)(sR / n);
                    bC[cy * gw + cx] = (int)(sB / n);
                }
            }

            // 2) Inundación: fondo = celdas conectadas al borde por saltos de
            //    luminancia pequeños (tolerancia local). El documento, con bordes
            //    nítidos, queda aislado como "no fondo".
            var esFondo = new bool[gw * gh];
            var cola = new int[gw * gh];
            int qt = 0;
            void Sembrar(int c)
            {
                if (!esFondo[c]) { esFondo[c] = true; cola[qt++] = c; }
            }
            int ultimaFila = (gh - 1) * gw;
            for (int x = 0; x < gw; x++) { Sembrar(x); Sembrar(ultimaFila + x); }
            for (int y = 0; y < gh; y++) { Sembrar(y * gw); Sembrar(y * gw + gw - 1); }

            const int ToleranciaLocal = 8;
            for (int qh = 0; qh < qt; qh++)
            {
                int c = cola[qh];
                int cx = c % gw, cy = c / gw;
                for (int k = 0; k < 4; k++)
                {
                    int nx = cx + (k == 0 ? -1 : k == 1 ? 1 : 0);
                    int ny = cy + (k == 2 ? -1 : k == 3 ? 1 : 0);
                    if (nx < 0 || ny < 0 || nx >= gw || ny >= gh) continue;
                    int n = ny * gw + nx;
                    if (esFondo[n]) continue;
                    if (Math.Abs(lum[n] - lum[c]) <= ToleranciaLocal)
                    {
                        esFondo[n] = true;
                        cola[qt++] = n;
                    }
                }
            }

            // 3) Componentes de contenido: cada componente se registra con su área y
            //    su caja (los de <3 celdas son polvo y se descartan). Después se
            //    AGRUPAN por proximidad para reconstruir el documento real.
            var visitada = new bool[gw * gh];
            var pila = new List<int>();
            long celdasContenido = 0;
            var comps = new List<long[]>(); // [área, minX, minY, maxX, maxY]

            for (int c0 = 0; c0 < gw * gh; c0++)
            {
                if (esFondo[c0] || visitada[c0]) continue;
                pila.Clear();
                pila.Add(c0);
                visitada[c0] = true;
                long area = 0;
                int cMinX = gw, cMinY = gh, cMaxX = -1, cMaxY = -1;
                for (int idx = 0; idx < pila.Count; idx++)
                {
                    int c = pila[idx];
                    area++;
                    int cx = c % gw, cy = c / gw;
                    if (cx < cMinX) cMinX = cx;
                    if (cx > cMaxX) cMaxX = cx;
                    if (cy < cMinY) cMinY = cy;
                    if (cy > cMaxY) cMaxY = cy;
                    for (int k = 0; k < 4; k++)
                    {
                        int nx = cx + (k == 0 ? -1 : k == 1 ? 1 : 0);
                        int ny = cy + (k == 2 ? -1 : k == 3 ? 1 : 0);
                        if (nx < 0 || ny < 0 || nx >= gw || ny >= gh) continue;
                        int n = ny * gw + nx;
                        if (!esFondo[n] && !visitada[n])
                        {
                            visitada[n] = true;
                            pila.Add(n);
                        }
                    }
                }
                if (area < 3) continue; // polvo / ruido aislado
                celdasContenido += area;
                comps.Add(new[] { area, (long)cMinX, cMinY, (long)cMaxX, cMaxY });
            }

            // Página "en blanco" o solo ruido: no adivinar, devolver todo.
            if (comps.Count == 0 || celdasContenido * 200 < (long)gw * gh) // < 0.5%
                return Core.NormRect.Full;

            comps = comps.OrderByDescending(c => c[0]).ToList();

            // 4) AGRUPAMIENTO POR PROXIMIDAD. La inundación deja el documento como
            //    fragmentos (una cédula impresa sobre una hoja blanca se parte en
            //    cientos de pedazos: el flood atraviesa el plástico clarito y el
            //    papel). Los componentes se reagrupan: dos componentes pertenecen al
            //    mismo grupo si sus cajas quedan a menos de "gap" celdas. Se eligen
            //    los grupos grandes (≥25% del mayor) y se descartan las motas.
            int gap = Math.Max(4, Math.Min(gw, gh) / 50);
            int margenCeldas = Math.Max(2, Math.Min(gw, gh) / 50);

            List<long[]> Agrupar(List<long[]> lista, long[] semilla)
            {
                var grupo = new List<long[]> { semilla };
                int mX0 = (int)semilla[1] - gap, mY0 = (int)semilla[2] - gap;
                int mX1 = (int)semilla[3] + gap, mY1 = (int)semilla[4] + gap;
                bool crecio = true;
                while (crecio)
                {
                    crecio = false;
                    for (int i = lista.Count - 1; i >= 0; i--)
                    {
                        var c = lista[i];
                        if (grupo.Contains(c)) continue;
                        if (c[1] <= mX1 && c[3] >= mX0 && c[2] <= mY1 && c[4] >= mY0)
                        {
                            grupo.Add(c);
                            mX0 = Math.Min(mX0, (int)c[1] - gap);
                            mY0 = Math.Min(mY0, (int)c[2] - gap);
                            mX1 = Math.Max(mX1, (int)c[3] + gap);
                            mY1 = Math.Max(mY1, (int)c[4] + gap);
                            crecio = true;
                        }
                    }
                }
                return grupo;
            }

            void UnionDe(List<long[]> grupos, out int uMinX, out int uMinY, out int uMaxX, out int uMaxY)
            {
                uMinX = gw; uMinY = gh; uMaxX = -1; uMaxY = -1;
                foreach (var c in grupos)
                {
                    if (c[1] < uMinX) uMinX = (int)c[1];
                    if (c[2] < uMinY) uMinY = (int)c[2];
                    if (c[3] > uMaxX) uMaxX = (int)c[3];
                    if (c[4] > uMaxY) uMaxY = (int)c[4];
                }
            }

            var mayor = comps[0];
            int minX, minY, maxX, maxY;

            // ¿El componente mayor está FLOTANTE (apoyo visible a los 4 lados)? En ese
            // caso el mayor es la HOJA y los objetos apoyados encima son otros
            // componentes dentro de su caja (p. ej. una cédula sobre una hoja suelta).
            bool flotante = mayor[1] >= margenCeldas && mayor[2] >= margenCeldas &&
                            mayor[3] <= gw - 1 - margenCeldas && mayor[4] <= gh - 1 - margenCeldas;

            if (flotante)
            {
                int bX0 = (int)mayor[1], bY0 = (int)mayor[2], bX1 = (int)mayor[3], bY1 = (int)mayor[4];

                // Color de referencia del apoyo (hoja): mediana de luminancia y de
                // croma (r−b) del anillo interior de la caja (siempre es hoja, el
                // documento casi nunca llega hasta el borde).
                var lums = new List<int>();
                var cromas = new List<int>();
                for (int cy = bY0; cy <= bY1; cy++)
                    for (int cx = bX0; cx <= bX1; cx++)
                    {
                        bool banda = cx <= bX0 + 3 || cx >= bX1 - 3 || cy <= bY0 + 3 || cy >= bY1 - 3;
                        if (!banda) continue;
                        int c = cy * gw + cx;
                        if (esFondo[c]) continue;
                        lums.Add(lum[c]);
                        cromas.Add(rC[c] - bC[c]);
                    }

                if (lums.Count > 20)
                {
                    lums.Sort();
                    cromas.Sort();
                    int medL = lums[lums.Count / 2];
                    int medC = cromas[cromas.Count / 2];

                    // Solo tratar al mayor como APOYO si se comporta como una hoja:
                    // grande (≥15% de la imagen), pálida y neutra de color. Si no,
                    // es un fragmento del documento (p. ej. el cuerpo rosado de una
                    // cédula) y el análisis interno destrozaría el recorte.
                    long celdasImagen = (long)gw * gh;
                    bool pareceApoyo = mayor[0] * 100 >= celdasImagen * 15 &&
                                       medL >= 180 && Math.Abs(medC) <= 10;
                    if (!pareceApoyo)
                    {
                        LogAutoRecorte?.Invoke($"Auto-recorte: mayor comp no parece apoyo " +
                            $"(área {mayor[0]} = {100 * mayor[0] / Math.Max(1, celdasImagen)}% de la imagen, medL={medL}, medC={medC}) → agrupación general");
                        goto General;
                    }

                    // Celdas "objeto" = las que se desvían del apoyo en luminancia
                    // o en croma (la cédula es rosada/azulada o más oscura).
                    var obj = new bool[gw * gh];
                    long celdasObjeto = 0;
                    for (int cy = bY0 + 2; cy <= bY1 - 2; cy++)
                        for (int cx = bX0 + 2; cx <= bX1 - 2; cx++)
                        {
                            int c = cy * gw + cx;
                            if (esFondo[c]) continue;
                            if (Math.Abs(lum[c] - medL) > 18 || Math.Abs((rC[c] - bC[c]) - medC) > 10)
                            {
                                obj[c] = true;
                                celdasObjeto++;
                            }
                        }

                    // Clústeres de objeto con puente de 2 celdas (dilatación): los
                    // pedazos impresos de la cédula se sueldan en un solo bloque.
                    var objD = new bool[gw * gh];
                    for (int cy = bY0; cy <= bY1; cy++)
                        for (int cx = bX0; cx <= bX1; cx++)
                        {
                            if (!obj[cy * gw + cx]) continue;
                            for (int dy = -2; dy <= 2; dy++)
                                for (int dx = -2; dx <= 2; dx++)
                                {
                                    int nx = cx + dx, ny = cy + dy;
                                    if (nx < bX0 || ny < bY0 || nx > bX1 || ny > bY1) continue;
                                    objD[ny * gw + nx] = true;
                                }
                        }

                    var visitada2 = new bool[gw * gh];
                    var clustes = new List<long[]>(); // [áreaD, minX, minY, maxX, maxY]
                    for (int c0 = bY0 * gw + bX0; c0 <= bY1 * gw + bX1; c0++)
                    {
                        if (!objD[c0] || visitada2[c0]) continue;
                        pila.Clear();
                        pila.Add(c0);
                        visitada2[c0] = true;
                        long areaD = 0;
                        int kMinX = gw, kMinY = gh, kMaxX = -1, kMaxY = -1;
                        for (int idx = 0; idx < pila.Count; idx++)
                        {
                            int c = pila[idx];
                            areaD++;
                            int cx = c % gw, cy = c / gw;
                            if (obj[c])
                            {
                                if (cx < kMinX) kMinX = cx;
                                if (cx > kMaxX) kMaxX = cx;
                                if (cy < kMinY) kMinY = cy;
                                if (cy > kMaxY) kMaxY = cy;
                            }
                            for (int k = 0; k < 4; k++)
                            {
                                int nx = cx + (k == 0 ? -1 : k == 1 ? 1 : 0);
                                int ny = cy + (k == 2 ? -1 : k == 3 ? 1 : 0);
                                if (nx < bX0 || ny < bY0 || nx > bX1 || ny > bY1) continue;
                                int n = ny * gw + nx;
                                if (objD[n] && !visitada2[n])
                                {
                                    visitada2[n] = true;
                                    pila.Add(n);
                                }
                            }
                        }
                        if (kMaxX >= 0)
                            clustes.Add(new[] { areaD, (long)kMinX, kMinY, (long)kMaxX, kMaxY });
                    }

                    clustes = clustes.OrderByDescending(c => c[0]).ToList();
                    long refArea = clustes.Count > 0 ? clustes[0][0] : 0;
                    var elegidosBbox = clustes.Where(c => c[0] * 5 >= refArea).ToList();

                    long celdasCaja = (long)(bX1 - bX0 + 1) * (bY1 - bY0 + 1);
                    bool hayObjeto = refArea * 25 >= celdasCaja; // ≥ 4% de la caja de la hoja

                    LogAutoRecorte?.Invoke($"Auto-recorte (hoja flotante): caja {bX1 - bX0 + 1}×{bY1 - bY0 + 1}, " +
                        $"medL={medL}, medC={medC}, celdasObjeto={celdasObjeto}, clúster mayor={refArea} " +
                        $"({100 * refArea / Math.Max(1, celdasCaja)}% de la caja), hayObjeto={hayObjeto}");

                    if (hayObjeto)
                    {
                        UnionDe(elegidosBbox, out minX, out minY, out maxX, out maxY);
                        goto Caja;
                    }
                }
                LogAutoRecorte?.Invoke("Auto-recorte: hoja flotante sin objeto distinguishable → caja de la hoja");
            }

        General:
            // Caso general: agrupar todos los componentes y unir los grupos grandes
            // (≥25% del mayor). Así la cédula partida en fragmentos se reconstruye y
            // las motas de suciedad del papel no inflan el recuadro.
            {
                var restantes = new List<long[]>(comps);
                long areaReferencia = 0;
                var elegidos = new List<long[]>();
                while (restantes.Count > 0)
                {
                    var semilla = restantes.OrderByDescending(c => c[0]).First();
                    var grupo = Agrupar(restantes, semilla);
                    long areaGrupo = grupo.Sum(c => c[0]);
                    if (elegidos.Count == 0)
                        areaReferencia = areaGrupo;
                    else if (areaGrupo * 4 < areaReferencia) break; // mota: ignorar
                    elegidos.AddRange(grupo);
                    restantes.RemoveAll(grupo.Contains);
                }
                UnionDe(elegidos, out minX, out minY, out maxX, out maxY);
                LogAutoRecorte?.Invoke($"Auto-recorte: componentes={comps.Count}, grupos grandes={elegidos.Count}, " +
                    $"mayor área={areaReferencia}");
            }

        Caja:
            // Celdas → píxeles + margen.
            int px0 = Math.Max(0, minX * paso - margenPx);
            int py0 = Math.Max(0, minY * paso - margenPx);
            int px1 = Math.Min(ancho - 1, (maxX + 1) * paso - 1 + margenPx);
            int py1 = Math.Min(alto - 1, (maxY + 1) * paso - 1 + margenPx);

            // Si el contenido ocupa casi todo, devolver todo (el recorte no aporta).
            if ((px1 - px0) > ancho * 0.985 && (py1 - py0) > alto * 0.985)
                return Core.NormRect.Full;

            return new Core.NormRect(
                px0 / (double)ancho,
                py0 / (double)alto,
                (px1 - px0 + 1) / (double)ancho,
                (py1 - py0 + 1) / (double)alto);
        }

        /// <summary>
        /// Salida de diagnóstico para el auto-recorte (la ventana principal la conecta
        /// al log; los tests la dejan en null). Evita acoplar ImageService al backend.
        /// </summary>
        public static Action<string> LogAutoRecorte;

        /// <summary>
        /// Decodifica bytes JPEG/PNG a BitmapSource congelado.
        /// </summary>
        public static BitmapSource Decodificar(byte[] bytes)
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            using (var ms = new MemoryStream(bytes))
            {
                bi.StreamSource = ms;
                bi.EndInit();
            }
            bi.Freeze();
            return bi;
        }

        #region Unión de partes (oficio en 2 pasadas)

        /// <summary>
        /// Recorta una imagen con un rectángulo normalizado (0..1).
        /// </summary>
        public static BitmapSource Cropear(BitmapSource bmp, Core.NormRect rect)
        {
            if (rect.W >= 0.999 && rect.H >= 0.999) return bmp;
            double fx = Math.Max(0, Math.Min(1, rect.X));
            double fy = Math.Max(0, Math.Min(1, rect.Y));
            int x = (int)Math.Round(fx * bmp.PixelWidth);
            int y = (int)Math.Round(fy * bmp.PixelHeight);
            int w = (int)Math.Round(Math.Min(1 - fx, rect.W) * bmp.PixelWidth);
            int h = (int)Math.Round(Math.Min(1 - fy, rect.H) * bmp.PixelHeight);
            w = Math.Max(1, Math.Min(bmp.PixelWidth - x, w));
            h = Math.Max(1, Math.Min(bmp.PixelHeight - y, h));
            var c = new CroppedBitmap(bmp, new Int32Rect(x, y, w, h));
            c.Freeze();
            return c;
        }

        /// <summary>
        /// Une dos escaneos de un documento más grande que el cristal (oficio):
        /// 'abajo' debe incluir una franja de 2-3 cm de la parte ya escaneada
        /// en 'arriba'. Busca la superposición por correlación normalizada de la
        /// textura (inmune a diferencias de brillo entre pasadas) y compone una
        /// sola imagen. Lanza una excepción con mensaje amigable si no puede
        /// emparejarlas con confianza.
        /// </summary>
        public static BitmapSource UnirPartes(BitmapSource arriba, BitmapSource abajo)
        {
            float[] ga = AGrises(arriba, out int wa, out int ha);
            float[] gb = AGrises(abajo, out int wb, out int hb);

            // Búsqueda gruesa sobre la imagen reducida (×8 aprox.).
            int paso = Math.Min(wa, wb) < 200 ? 2 : (Math.Min(wa, wb) < 400 ? 4 : 8);
            float[] ra = Reducir(ga, wa, ha, paso, out int wra, out int hra);
            float[] rb = Reducir(gb, wb, hb, paso, out int wrb, out int hrb);

            // Dos tamaños de franja: la grande es más precisa, la chica tolera
            // menos superposición. Gana la que mejor consiga consenso.
            double mejorNcc = -2; int mejorR = -1, mejorDx = 0, mejorFranja = 0;
            bool ambigua = false;
            foreach (int pct in new[] { 30, 15 })
            {
                int franja = Math.Max(12, Math.Min(hrb * pct / 100, Math.Min(hra * 40 / 100, 150)));
                if (franja + 8 > hra || franja + 8 > hrb) continue;
                BuscarFranja(ra, wra, hra, rb, wrb, hrb, franja,
                    out double ncc, out int r, out int dx, out bool amb);
                if (!amb && r >= 0 && ncc > mejorNcc)
                {
                    mejorNcc = ncc; mejorR = r; mejorDx = dx; mejorFranja = franja;
                }
                if (amb) ambigua = true;
                if (mejorNcc >= 0.65) break;
            }

            if (ambigua && mejorNcc < 0.6)
                throw new Exception("La unión es ambigua: el documento tiene contenido repetido y no puedo " +
                    "identificar el punto exacto. Repita la segunda pasada con MÁS superposición (3-4 cm).");

            if (mejorR < 0 || mejorNcc < 0.6)
            {
                LogAutoRecorte?.Invoke($"UnirPartes: mejor confianza={mejorNcc:0.000} en r={mejorR}, dx={mejorDx}");
                throw new Exception("No pude unir las partes: no encontré contenido compartido entre los dos escaneos. " +
                    "En la segunda pasada deje 2-3 cm de la parte ya escaneada adentro del cristal.");
            }

            // Refinado a resolución completa (±2·paso píxeles) para que la
            // costura quede alineada al píxel.
            int sF = mejorFranja * paso;
            int sRef = Math.Min(sF, 240);
            int rBase = mejorR * paso + (sF - sRef);
            int dBase = mejorDx * paso;
            int anchoRef = Math.Min(1000, Math.Min(wa, wb));
            int axF = (wa - anchoRef) / 2;

            int rFin = rBase, dxFin = dBase;
            if (sRef >= 24 && anchoRef >= 64)
            {
                // Franjas verticales también en el refinado: la plantilla rígida
                // de todo el ancho pierde correlación con la deformación.
                int kF = anchoRef >= 400 ? 4 : (anchoRef >= 160 ? 2 : 1);
                int wsF = anchoRef / kF;
                var mF = new double[kF]; var dF = new double[kF];
                int utilesF = 0;
                for (int i = 0; i < kF; i++)
                {
                    Stats(ga, wa, axF + i * wsF, ha - sRef, wsF, sRef, out mF[i], out dF[i]);
                    if (dF[i] >= 0.5) utilesF++;
                }

                if (utilesF > 0)
                {
                    double PuntajeF(int r, int dx)
                    {
                        double suma = 0; int n = 0;
                        for (int i = 0; i < kF; i++)
                        {
                            if (dF[i] < 0.5) continue;
                            int bx = axF + i * wsF + dx;
                            if (bx < 0 || bx + wsF > wb) continue;
                            double v = Ncc(ga, wa, axF + i * wsF, ha - sRef, gb, wb, bx, r,
                                wsF, sRef, mF[i], dF[i]);
                            if (v <= -0.999) continue;
                            suma += v; n++;
                        }
                        return n > 0 ? suma / n : -2;
                    }

                    int rLo = Math.Max(0, rBase - 2 * paso), rHi = Math.Min(hb - sRef, rBase + 2 * paso);
                    int dxLo = Math.Max(-axF, dBase - 2 * paso), dxHi = Math.Min(wb - anchoRef - axF, dBase + 2 * paso);
                    double nccFin = -2;
                    for (int r = rLo; r <= rHi; r++)
                        for (int dx = dxLo; dx <= dxHi; dx++)
                        {
                            double v = PuntajeF(r, dx);
                            if (v > nccFin) { nccFin = v; rFin = r; dxFin = dx; }
                        }
                    if (nccFin < 0.4) { rFin = rBase; dxFin = dBase; sRef = sF; } // queda el punto grueso
                }
                else { rFin = rBase; dxFin = dBase; sRef = sF; }
            }
            else { rFin = rBase; dxFin = dBase; sRef = sF; }

            int solape = rFin + sRef; // filas de B que ya están en A
            if (solape < 4)
                throw new Exception("La superposición entre las dos pasadas es casi nula. " +
                    "Repita la segunda pasada dejando 2-3 cm de la parte ya escaneada.");
            if (solape > ha - 4) solape = ha - 4;
            if (solape > hb - 4) solape = hb - 4;
            if (solape >= hb - 4)
            {
                LogAutoRecorte?.Invoke("UnirPartes: la segunda pasada no aportó contenido nuevo; se conserva la primera.");
                return arriba;
            }

            // Composición final a todo color, con corrección vertical por
            // columnas (cada pasada deforma el papel un poco distinto, el error
            // varía a lo ancho) y fundido progresivo de la costura.
            var ba = ABgr24(arriba, out int wa2, out int ha2, out int stA);
            var bb = ABgr24(abajo, out int wb2, out int hb2, out int stB);
            int xA = Math.Max(0, dxFin), xB = Math.Max(0, -dxFin);
            int wC = Math.Max(xA + wa2, xB + wb2);
            int y0 = ha2 - solape;

            int[] dyCol = null;
            int banda = Math.Min(48, solape / 2);
            if (banda >= 8)
                dyCol = CalcularDesvioColumnas(ga, wa, ha, gb, wb, hb, solape, dxFin, banda);

            int dyMin = 0;
            if (dyCol != null)
                foreach (int v in dyCol) if (v < dyMin) dyMin = v;
            int hC = y0 + hb2 - dyMin;
            var lienzo = new byte[wC * 3 * hC];
            for (int i = 0; i < lienzo.Length; i++) lienzo[i] = 255; // fondo blanco

            int bandaIni = ha2 - banda;
            for (int y = 0; y < hC; y++)
            {
                int filaL = y * wC * 3;
                bool desdeB = y >= ha2;
                double wB = desdeB ? 1.0 : (y >= bandaIni ? (y - bandaIni + 0.5) / banda : 0.0);
                int ybBase = y - y0;
                for (int x = 0; x < wC; x++)
                {
                    int cA = x - xA;
                    bool tieneA = cA >= 0 && cA < wa2 && y < ha2;
                    int cB = x - xB;
                    int oL = filaL + x * 3;

                    if (wB <= 0 || cB < 0 || cB >= wb2)
                    {
                        if (!tieneA) continue; // queda blanco
                        Copiar3(ba, y * stA + cA * 3, lienzo, oL);
                        continue;
                    }

                    int yb = ybBase + dyCol[cB];
                    if (yb < 0 || yb >= hb2)
                    {
                        if (!tieneA) continue;
                        Copiar3(ba, y * stA + cA * 3, lienzo, oL);
                        continue;
                    }

                    int oB = yb * stB + cB * 3;
                    if (wB >= 1 || !tieneA)
                    {
                        Copiar3(bb, oB, lienzo, oL);
                        continue;
                    }

                    // Fundido progresivo A→B dentro de la franja de costura.
                    int oA = y * stA + cA * 3;
                    lienzo[oL] = (byte)(ba[oA] + (bb[oB] - ba[oA]) * wB);
                    lienzo[oL + 1] = (byte)(ba[oA + 1] + (bb[oB + 1] - ba[oA + 1]) * wB);
                    lienzo[oL + 2] = (byte)(ba[oA + 2] + (bb[oB + 2] - ba[oA + 2]) * wB);
                }
            }

            LogAutoRecorte?.Invoke($"UnirPartes: solape={solape}px, dx={dxFin}px, ncc={mejorNcc:0.00}, " +
                $"fundido={banda}px, dy=[{(dyCol == null ? 0 : dyCol.Min())}..{(dyCol == null ? 0 : dyCol.Max())}] → " +
                $"{wC}×{hC}");

            double dpiX = arriba.DpiX > 1 ? arriba.DpiX : 96;
            double dpiY = arriba.DpiY > 1 ? arriba.DpiY : 96;
            var res = BitmapSource.Create(wC, hC, dpiX, dpiY, PixelFormats.Bgr24, null, lienzo, wC * 3);
            res.Freeze();
            return res;
        }

        /// <summary>
        /// Mide el desvío vertical local de la costura en bloques a lo ancho de
        /// la imagen (cada pasada estira el papel un poco distinto) y devuelve
        /// un desvío suavizado por columna de B. 0 = el desplazamiento global
        /// ya es correcto ahí.
        /// </summary>
        private static int[] CalcularDesvioColumnas(float[] ga, int wa, int ha,
            float[] gb, int wb, int hb, int solape, int dxFin, int banda)
        {
            var dy = new int[wb];
            int bw = 64, paso = 32, margen = 12;
            if (wb < bw + 2 * margen) { bw = Math.Max(24, wb / 4); paso = bw; }

            var centros = new List<int>();
            var valores = new List<int>();
            for (int c0 = margen; c0 + bw <= wb - margen; c0 += paso)
            {
                int cA0 = c0 - dxFin; // columna equivalente en A
                if (cA0 < margen || cA0 + bw > wa - margen) continue;

                Stats(ga, wa, cA0, ha - banda, bw, banda, out double m, out double s);
                if (s < 0.5) continue; // bloque sin texto: no sirve para medir

                double mejor = -2; int mejorDy = 0;
                for (int d = -10; d <= 10; d++)
                {
                    int by = solape - banda + d;
                    if (by < 0 || by + banda > hb) continue;
                    double v = Ncc(ga, wa, cA0, ha - banda, gb, wb, c0, by, bw, banda, m, s);
                    if (v > mejor) { mejor = v; mejorDy = d; }
                }
                if (mejor > 0.55)
                {
                    centros.Add(c0 + bw / 2);
                    valores.Add(mejorDy);
                }
            }
            if (centros.Count == 0) return dy; // sin mediciones confiables: todo 0

            // Suavizado: promedio con los vecinos (evita escalones).
            var suav = new int[valores.Count];
            for (int i = 0; i < valores.Count; i++)
            {
                double s = valores[i]; int n = 1;
                if (i > 0) { s += valores[i - 1]; n++; }
                if (i < valores.Count - 1) { s += valores[i + 1]; n++; }
                suav[i] = (int)Math.Round(s / n);
            }

            // Interpolación lineal entre centros de bloque.
            for (int c = 0; c < wb; c++)
            {
                if (c <= centros[0]) dy[c] = suav[0];
                else if (c >= centros[centros.Count - 1]) dy[c] = suav[suav.Length - 1];
                else
                {
                    int i = 0;
                    while (i + 1 < centros.Count && centros[i + 1] < c) i++;
                    double t = (double)(c - centros[i]) / (centros[i + 1] - centros[i]);
                    dy[c] = (int)Math.Round(suav[i] * (1 - t) + suav[i + 1] * t);
                }
            }
            return dy;
        }

        /// <summary>Copia 3 bytes (un píxel BGR) de origen a destino.</summary>
        private static void Copiar3(byte[] src, int oSrc, byte[] dst, int oDst)
        {
            dst[oDst] = src[oSrc];
            dst[oDst + 1] = src[oSrc + 1];
            dst[oDst + 2] = src[oSrc + 2];
        }

        /// <summary>Pasa una imagen a grises como float[] (una fila tras otra).</summary>
        private static float[] AGrises(BitmapSource bmp, out int ancho, out int alto)
        {
            var g = new FormatConvertedBitmap(bmp, PixelFormats.Gray8, null, 0);
            ancho = g.PixelWidth;
            alto = g.PixelHeight;
            var bytes = new byte[ancho * alto];
            g.CopyPixels(bytes, ancho, 0);
            var f = new float[bytes.Length];
            for (int i = 0; i < bytes.Length; i++) f[i] = bytes[i];
            return f;
        }

        /// <summary>Pasa una imagen a BGR24 (3 bytes por píxel).</summary>
        private static byte[] ABgr24(BitmapSource bmp, out int ancho, out int alto, out int stride)
        {
            var c = new FormatConvertedBitmap(bmp, PixelFormats.Bgr24, null, 0);
            ancho = c.PixelWidth;
            alto = c.PixelHeight;
            stride = ancho * 3;
            var bytes = new byte[stride * alto];
            c.CopyPixels(bytes, stride, 0);
            return bytes;
        }

        /// <summary>Reducción por promedio de bloques paso×paso.</summary>
        private static float[] Reducir(float[] src, int w, int h, int paso, out int rw, out int rh)
        {
            rw = Math.Max(1, w / paso);
            rh = Math.Max(1, h / paso);
            var dst = new float[rw * rh];
            for (int y = 0; y < rh; y++)
                for (int x = 0; x < rw; x++)
                {
                    double s = 0;
                    for (int j = 0; j < paso; j++)
                    {
                        int fila = (y * paso + j) * w + x * paso;
                        for (int i = 0; i < paso; i++) s += src[fila + i];
                    }
                    dst[y * rw + x] = (float)(s / (paso * paso));
                }
            return dst;
        }

        /// <summary>Media y desvío estándar de un bloque.</summary>
        private static void Stats(float[] a, int aw, int x0, int y0, int w, int h,
            out double media, out double std)
        {
            double s = 0, s2 = 0;
            for (int y = 0; y < h; y++)
            {
                int fila = (y0 + y) * aw + x0;
                for (int x = 0; x < w; x++) { double v = a[fila + x]; s += v; s2 += v * v; }
            }
            double n = (double)w * h;
            media = s / n;
            std = Math.Sqrt(Math.Max(0, s2 / n - media * media));
        }

        /// <summary>
        /// Correlación cruzada normalizada entre la plantilla de A (en ax,ay,
        /// tamaño w×h) y la ventana de B en bx,by. 1 = idénticas, 0 = nada que ver.
        /// </summary>
        private static double Ncc(float[] a, int aw, int ax, int ay,
                                  float[] b, int bw, int bx, int by,
                                  int w, int h, double aMedia, double aStd)
        {
            double sb = 0, sbb = 0, sab = 0;
            for (int y = 0; y < h; y++)
            {
                int ia = (ay + y) * aw + ax;
                int ib = (by + y) * bw + bx;
                for (int x = 0; x < w; x++)
                {
                    double vb = b[ib + x];
                    sb += vb;
                    sbb += vb * vb;
                    sab += a[ia + x] * vb;
                }
            }
            double n = (double)w * h;
            double bMedia = sb / n;
            double bVar = sbb / n - bMedia * bMedia;
            if (bVar < 1e-4 || aStd < 1e-4) return -1; // zona uniforme: no sirve
            double cov = sab / n - aMedia * bMedia;
            return cov / (aStd * Math.Sqrt(bVar));
        }

        /// <summary>
        /// Busca la fila r de B que corresponde al borde inferior de A. Como el
        /// papel se deforma distinto a lo ancho entre pasadas, la franja se
        /// divide en franjas verticales independientes: cada una busca su mejor
        /// posición por separado y después se exige consenso entre ellas
        /// (una plantilla rígida de todo el ancho pierde correlación con la
        /// deformación, y un único promedio se deja llevar por el contenido
        /// repetido). La ambigüedad (pico lejano casi tan bueno como el propio)
        /// se evalúa por franja.
        /// </summary>
        private static void BuscarFranja(float[] ra, int wra, int hra,
                                         float[] rb, int wrb, int hrb, int franja,
                                         out double confianza, out int mejorR, out int mejorDx,
                                         out bool ambigua)
        {
            int margenX = Math.Max(3, wrb / 25);
            int cuerpoW = wrb - 2 * margenX;
            if (cuerpoW < 32) { margenX = 0; cuerpoW = wrb; }
            int ax0 = margenX, ay0 = hra - franja;

            // Franjas verticales (≈250 px de resolución completa cada una).
            int k = Math.Max(1, Math.Min(8, cuerpoW * 8 / 250));
            k = Math.Min(k, Math.Max(1, cuerpoW / 12));
            int ws = cuerpoW / k;

            var medias = new double[k];
            var desvios = new double[k];
            var bestR = new int[k];
            var bestNcc = new double[k];
            var lejos = new double[k];
            var farR = new int[k];
            int zona = Math.Max(2, franja / 3);

            for (int i = 0; i < k; i++)
            {
                int tx = ax0 + i * ws;
                bestR[i] = -1; bestNcc[i] = -2; lejos[i] = -2; farR[i] = -1;
                Stats(ra, wra, tx, ay0, ws, franja, out medias[i], out desvios[i]);
                if (desvios[i] < 0.5) continue; // franja sin contenido
                for (int r = 0; r + franja <= hrb; r++)
                {
                    double v = Ncc(ra, wra, tx, ay0, rb, wrb, tx, r, ws, franja, medias[i], desvios[i]);
                    if (v > bestNcc[i]) { bestNcc[i] = v; bestR[i] = r; }
                }
                if (bestR[i] < 0) continue;
                for (int r = 0; r + franja <= hrb; r++)
                {
                    if (Math.Abs(r - bestR[i]) <= zona) continue;
                    double v = Ncc(ra, wra, tx, ay0, rb, wrb, tx, r, ws, franja, medias[i], desvios[i]);
                    if (v > lejos[i]) { lejos[i] = v; farR[i] = r; }
                }
            }

            ambigua = false; confianza = -2; mejorR = -1; mejorDx = 0;
            var validos = new List<int>();
            for (int i = 0; i < k; i++) if (bestR[i] >= 0) validos.Add(i);
            if (validos.Count == 0) return;

            // Consenso: al menos 75 % de las franjas con contenido deben
            // coincidir en la misma zona (±3 filas reducidas).
            var rs = validos.Select(i => bestR[i]).OrderBy(v => v).ToList();
            int rMed = rs[rs.Count / 2];
            var conformes = validos.Where(i => Math.Abs(bestR[i] - rMed) <= 3).ToList();
            if (conformes.Count < Math.Ceiling(validos.Count * 0.75)) return;

            var nccs = conformes.Select(i => bestNcc[i]).OrderBy(v => v).ToList();
            confianza = nccs[nccs.Count / 2];

            // Ambigüedad: peligrosa solo si los picos lejanos de muchas franjas
            // apuntan a la MISMA posición alternativa (bloque repetido del
            // documento). Picos dispersos indican texto auto-similar, no un
            // empate real: el consenso de todas las franjas sigue siendo único.
            var dudosas = conformes.Where(i => lejos[i] > bestNcc[i] - 0.08).ToList();
            if (dudosas.Count > conformes.Count / 2)
            {
                bool agrupados = dudosas.Any(a => farR[a] >= 0 &&
                    dudosas.Count(b => Math.Abs(farR[b] - farR[a]) <= 3) > dudosas.Count * 2 / 3);
                if (agrupados) { ambigua = true; return; }
            }

            mejorR = rMed;

            // Corrimiento horizontal global fino con las franjas conformes.
            double mejorProm = -2;
            for (int dx = -margenX; dx <= margenX; dx++)
            {
                double suma = 0; int n = 0;
                foreach (int i in conformes)
                {
                    int bx = ax0 + i * ws + dx;
                    if (bx < 0 || bx + ws > wrb) continue;
                    double v = Ncc(ra, wra, ax0 + i * ws, ay0, rb, wrb, bx, rMed, ws, franja, medias[i], desvios[i]);
                    if (v <= -0.999) continue;
                    suma += v; n++;
                }
                if (n > 0 && suma / n > mejorProm) { mejorProm = suma / n; mejorDx = dx; }
            }
        }

        #endregion
    }
}
