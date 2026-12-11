using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PrintLabScan.Core
{
    /// <summary>
    /// Ajustes persistentes de la app (archivo de texto simple junto al .exe).
    /// </summary>
    public class Ajustes
    {
        public int Resolucion { get; set; } = 300;
        public ColorMode ModoColor { get; set; } = ColorMode.Color;
        public bool AutoRecortePropio { get; set; } = false;
        public bool OficioDosPasadas { get; set; } = false;
        public int MargenAutoRecortePx { get; set; } = 12;
        public int CalidadJpeg { get; set; } = 90;
        public NormRect AreaEscaneo { get; set; } = NormRect.Full;
        public string UltimaCarpetaExport { get; set; } = "";
        public string IdDispositivo { get; set; } = "";

        private static string RutaArchivo =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mpsscanlab.ini");

        public void Guardar()
        {
            try
            {
                var lineas = new List<string>
                {
                    "Resolucion=" + Resolucion,
                    "ModoColor=" + (int)ModoColor,
                    "AutoRecortePropio=" + (AutoRecortePropio ? 1 : 0),
                    "OficioDosPasadas=" + (OficioDosPasadas ? 1 : 0),
                    "MargenAutoRecortePx=" + MargenAutoRecortePx,
                    "CalidadJpeg=" + CalidadJpeg,
                    "Area=" + AreaEscaneo.X + "," + AreaEscaneo.Y + "," + AreaEscaneo.W + "," + AreaEscaneo.H,
                    "UltimaCarpetaExport=" + UltimaCarpetaExport,
                    "IdDispositivo=" + IdDispositivo
                };
                File.WriteAllLines(RutaArchivo, lineas);
            }
            catch { /* no bloquear la app por esto */ }
        }

        public static Ajustes Cargar()
        {
            var a = new Ajustes();
            try
            {
                if (!File.Exists(RutaArchivo)) return a;
                foreach (var linea in File.ReadAllLines(RutaArchivo))
                {
                    int idx = linea.IndexOf('=');
                    if (idx <= 0) continue;
                    string k = linea.Substring(0, idx).Trim();
                    string v = linea.Substring(idx + 1).Trim();
                    switch (k)
                    {
                        case "Resolucion": a.Resolucion = ParseInt(v, a.Resolucion); break;
                        case "ModoColor": a.ModoColor = (ColorMode)ParseInt(v, (int)a.ModoColor); break;
                        case "AutoRecortePropio": a.AutoRecortePropio = v == "1"; break;
                        case "OficioDosPasadas": a.OficioDosPasadas = v == "1"; break;
                        case "MargenAutoRecortePx": a.MargenAutoRecortePx = ParseInt(v, a.MargenAutoRecortePx); break;
                        case "CalidadJpeg": a.CalidadJpeg = ParseInt(v, a.CalidadJpeg); break;
                        case "Area":
                            {
                                var p = v.Split(',');
                                if (p.Length == 4)
                                {
                                    a.AreaEscaneo = new NormRect(
                                        ParseDouble(p[0], 0), ParseDouble(p[1], 0),
                                        ParseDouble(p[2], 1), ParseDouble(p[3], 1));
                                }
                                break;
                            }
                        case "UltimaCarpetaExport": a.UltimaCarpetaExport = v; break;
                        case "IdDispositivo": a.IdDispositivo = v; break;
                    }
                }
            }
            catch { }
            return a;
        }

        private static int ParseInt(string v, int def)
            => int.TryParse(v, out int r) ? r : def;

        private static double ParseDouble(string v, double def)
        {
            // Soportar coma y punto decimal.
            v = v.Replace(',', '.');
            return double.TryParse(v, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double r) ? r : def;
        }
    }
}
