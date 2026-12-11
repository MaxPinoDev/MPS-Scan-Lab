using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace PrintLabScan.Core
{
    /// <summary>
    /// Información de un dispositivo de escaneo WIA.
    /// </summary>
    public class InfoDispositivo
    {
        public string Id { get; set; }
        public string Nombre { get; set; }
        public string Puerto { get; set; }
        public int Indice { get; set; }
        public override string ToString() => Nombre;
    }

    /// <summary>
    /// Capacidades del ítem (flatbed/ADF) leídas del driver WIA.
    /// </summary>
    public class CapacidadesEscaneo
    {
        public int DpiMin { get; set; } = 100;
        public int DpiMax { get; set; } = 600;
        public List<int> Resoluciones { get; set; } = new List<int>();
        public bool SoportaColor { get; set; } = true;
        public bool SoportaGrises { get; set; } = true;
        public bool SoportaByN { get; set; } = true;
        public List<string> NombresPropiedadesAuto { get; set; } = new List<string>();
    }

    /// <summary>
    /// Backend WIA por COM dinámico (wiaaut.dll, incluido en Windows).
    ///
    /// Importante: el driver WIA de Brother (brimi19a / serie I19A) usa IDs de
    /// propiedad NO estándar para resolución e intent. Por eso resolvemos las
    /// propiedades POR NOMBRE y guardamos sus IDs reales al conectar.
    /// </summary>
    public class WiaBackend : IDisposable
    {
        // Nombres de propiedades WIA que buscamos (independientes del ID del driver).
        private const string N_XRes = "Horizontal Resolution";
        private const string N_YRes = "Vertical Resolution";
        private const string N_XPos = "Horizontal Start Position";
        private const string N_YPos = "Vertical Start Position";
        private const string N_XExt = "Horizontal Extent";
        private const string N_YExt = "Vertical Extent";
        private const string N_DataType = "Data Type";
        private const string N_Intent = "Current Intent";
        private const string N_BedH = "Horizontal Bed Size";      // propiedad de device (milésimas de pulgada)
        private const string N_BedV = "Vertical Bed Size";

        public const string FormatoJpeg = "{B96B3CAE-0728-11D3-9D7B-0000F81EF32E}";
        public const string FormatoPng = "{B96B3CAF-0728-11D3-9D7B-0000F81EF32E}";
        public const string FormatoBmp = "{B96B3CAB-0728-11D3-9D7B-0000F81EF32E}";

        private dynamic _deviceManager;
        private dynamic _device;
        private dynamic _item;
        private string _idDispositivoActual;

        // Mapa nombre → PropertyID real, resuelto al conectar.
        private readonly Dictionary<string, int> _ids = new Dictionary<string, int>();

        // Extensiones de cama completa capturadas al conectar, con su resolución.
        private int _extBaseX;
        private int _extBaseY;
        private int _resBase = 200;

        // Resolución vigente en el driver (para saber cuándo hay que negociar el cambio).
        private int _dpiVigente;

        // Última área configurada (normalizada) para reproducirla en la sesión cruda.
        private NormRect? _areaVigente;

        public CapacidadesEscaneo Capacidades { get; private set; }

        #region Enumeración de dispositivos

        public List<InfoDispositivo> ListarDispositivos()
        {
            var resultado = new List<InfoDispositivo>();
            AsegurarDeviceManager();
            dynamic infos = _deviceManager.DeviceInfos;
            int n = Convert.ToInt32(infos.Count);
            for (int i = 1; i <= n; i++)
            {
                try
                {
                    dynamic di = infos[i];
                    int tipo = Convert.ToInt32(di.Type);
                    if (tipo != 1) continue; // ScannerDeviceType

                    resultado.Add(new InfoDispositivo
                    {
                        Indice = i,
                        Id = LeerProp(di, "Device ID", ""),
                        Nombre = LeerProp(di, "Name", "Escáner " + i),
                        Puerto = LeerProp(di, "Port", "")
                    });
                }
                catch (Exception ex)
                {
                    Log("Error enumerando dispositivo " + i + ": " + ex.Message);
                }
            }
            return resultado;
        }

        #endregion

        #region Conexión

        public void Conectar(InfoDispositivo info)
        {
            if (info == null) throw new ArgumentNullException(nameof(info));
            AsegurarDeviceManager();

            dynamic di = null;
            if (!string.IsNullOrEmpty(info.Id))
            {
                try { di = _deviceManager.DeviceInfos.Item(info.Id); } catch { }
            }
            if (di == null)
            {
                try { di = _deviceManager.DeviceInfos.Item(info.Indice); } catch { }
            }
            if (di == null) throw new COMEscaneo("No se encontró el escáner seleccionado.");

            try
            {
                _device = di.Connect();
            }
            catch (System.Runtime.InteropServices.COMException ce)
            {
                throw new COMEscaneo(TraducirErrorWia(ce.HResult, ce), ce);
            }

            _idDispositivoActual = info.Id ?? info.Nombre;
            _item = EncontrarItemEscaneo(_device);
            if (_item == null) throw new COMEscaneo("El escáner no expone un ítem de escaneo.");

            // ID de dispositivo DIRECTO del objeto conectado (el de la enumeración
            // puede venir vacío; el camino crudo lo necesita para CreateDevice).
            try { _idDispositivoActual = (string)_device.DeviceID; } catch { }
            if (string.IsNullOrEmpty(_idDispositivoActual)) _idDispositivoActual = info.Id;
            if (string.IsNullOrEmpty(_idDispositivoActual)) _idDispositivoActual = info.Nombre;
            Log("DeviceID para camino crudo: '" + _idDispositivoActual + "'");

            Log("Conectado a '" + info.Nombre + "'. Propiedades del ítem: " + Convert.ToInt32(_item.Properties.Count));

            ResolverPropiedades();
            CapturarExtensionesBase();
            Capacidades = LeerCapacidades();
            Log("Capacidades: " + Capacidades.DpiMin + "-" + Capacidades.DpiMax +
                " dpi; lista: [" + string.Join("|", Capacidades.Resoluciones) + "]");
        }

        /// <summary>
        /// Selecciona el ítem de escaneo: prefiere flatbed; si no hay, el primero.
        /// </summary>
        private dynamic EncontrarItemEscaneo(dynamic device)
        {
            dynamic items = device.Items;
            int n = Convert.ToInt32(items.Count);
            dynamic mejor = null;
            for (int i = 1; i <= n; i++)
            {
                dynamic it = items[i];
                string nombre = LeerProp(it, "Item Name", "");
                string categoria = LeerProp(it, "Item Category", "");
                Log("  Ítem " + i + ": '" + nombre + "' categoría " + categoria);
                if (categoria != null && categoria.IndexOf("FB", StringComparison.OrdinalIgnoreCase) >= 0)
                    return it; // Flatbed: DCP-T520W solo tiene cama plana.
                if (nombre.IndexOf("flat", StringComparison.OrdinalIgnoreCase) >= 0)
                    return it;
                if (mejor == null) mejor = it;
            }
            return mejor;
        }

        /// <summary>
        /// Recorre las propiedades del ítem y guarda el ID real de cada una por nombre.
        /// </summary>
        private void ResolverPropiedades()
        {
            _ids.Clear();
            dynamic props = _item.Properties;
            int n = Convert.ToInt32(props.Count);
            for (int i = 1; i <= n; i++)
            {
                dynamic p = props[i];
                string nombre = null;
                int id = -1;
                try { nombre = (string)p.Name; } catch { }
                try { id = Convert.ToInt32(p.PropertyID); } catch { }
                if (nombre != null && !_ids.ContainsKey(nombre))
                    _ids[nombre] = id;
            }
            Log("Propiedades resueltas: " + string.Join(", ", _ids.Select(kv => kv.Key + "=" + kv.Value)));
        }

        private int IdDe(string nombre, int fallback)
            => _ids.TryGetValue(nombre, out int id) ? id : fallback;

        /// <summary>
        /// Captura la extensión de cama completa (device units) y la resolución actual.
        /// Se usan como base para calcular el área a cualquier resolución.
        /// </summary>
        private void CapturarExtensionesBase()
        {
            _extBaseX = ValorPropiedad(IdDe(N_XExt, 6151), 1700);
            _extBaseY = ValorPropiedad(IdDe(N_YExt, 6152), 2338);
            _resBase = ValorPropiedad(IdDe(N_XRes, 6147), 200);
            if (_resBase <= 0) _resBase = 200;
            _dpiVigente = _resBase;
            Log("Base: resolución " + _resBase + " dpi, extensión completa " + _extBaseX + "×" + _extBaseY);
        }

        #endregion

        #region Capacidades

        private CapacidadesEscaneo LeerCapacidades()
        {
            var caps = new CapacidadesEscaneo();

            // Resoluciones: lista del driver (el de Brother usa lista, no rango).
            var lista = ValoresLista(IdDe(N_XRes, 6147));
            if (lista.Count > 0)
            {
                caps.Resoluciones = lista.Select(v => (int)v).OrderBy(v => v).ToList();
                caps.DpiMin = caps.Resoluciones.First();
                caps.DpiMax = caps.Resoluciones.Last();
            }
            else
            {
                var (min, max, _) = RangoPorId(IdDe(N_XRes, 6147));
                caps.DpiMin = Math.Max(50, min);
                caps.DpiMax = Math.Max(caps.DpiMin, max);
            }

            // Propiedades de "procesado automático" del driver (solo informativo).
            try
            {
                dynamic props = _item.Properties;
                int n = Convert.ToInt32(props.Count);
                for (int i = 1; i <= n; i++)
                {
                    dynamic p = props[i];
                    string nombre = (string)p.Name;
                    if (nombre == null) continue;
                    string low = nombre.ToLowerInvariant();
                    if (low.Contains("auto") || low.Contains("deskew") || low.Contains("border")
                        || low.Contains("punch") || low.Contains("crop"))
                    {
                        caps.NombresPropiedadesAuto.Add(nombre + " (id " + Convert.ToInt32(p.PropertyID) + ")");
                    }
                }
            }
            catch { }

            return caps;
        }

        #endregion

        #region Propiedades

        private dynamic PropPorId(int id)
        {
            dynamic props = _item.Properties;
            int n = Convert.ToInt32(props.Count);
            for (int i = 1; i <= n; i++)
            {
                dynamic p = props[i];
                if (Convert.ToInt32(p.PropertyID) == id) return p;
            }
            return null;
        }

        private (int min, int max, int inc) Rango(dynamic prop)
        {
            try
            {
                int sub = Convert.ToInt32(prop.SubType);
                if (sub == 1) // RangeSubType
                    return (Convert.ToInt32(prop.Min), Convert.ToInt32(prop.Max), Convert.ToInt32(prop.Inc));
            }
            catch { }
            return (0, int.MaxValue, 1);
        }

        private (int min, int max, int inc) RangoPorId(int id)
        {
            var p = PropPorId(id);
            return p != null ? Rango((object)p) : (0, int.MaxValue, 1);
        }

        /// <summary>Valores de una propiedad de tipo lista (o null si no lo es).</summary>
        private List<object> ValoresLista(int id)
        {
            var lista = new List<object>();
            try
            {
                var p = PropPorId(id);
                if (p == null) return lista;
                if (Convert.ToInt32(p.SubType) != 2 && Convert.ToInt32(p.SubType) != 5) return lista;
                dynamic sv = p.SubTypeValues;
                int m = Convert.ToInt32(sv.Count);
                for (int k = 1; k <= m; k++) lista.Add(sv[k]);
            }
            catch { }
            return lista;
        }

        /// <summary>
        /// Ajusta una propiedad numérica al valor válido más cercano:
        /// si es lista, elige el valor de la lista más próximo; si es rango, acota.
        /// </summary>
        private int Ajustar(int id, int deseado)
        {
            var lista = ValoresLista(id);
            if (lista.Count > 0)
            {
                int mejor = lista.Select(Convert.ToInt32).OrderBy(v => Math.Abs(v - deseado)).First();
                return mejor;
            }
            var (min, max, inc) = RangoPorId(id);
            if (max != int.MaxValue)
            {
                int v = Math.Max(min, Math.Min(max, deseado));
                if (inc > 1) v = min + ((v - min) / inc) * inc;
                return v;
            }
            return deseado;
        }

        public void PonerPropiedad(string nombre, int valorDeseado, bool critica = true)
        {
            int id = IdDe(nombre, -1);
            if (id < 0)
            {
                Log("Propiedad '" + nombre + "' no existe en este driver (omitida).");
                if (critica) throw new COMEscaneo("El driver no soporta '" + nombre + "'.");
                return;
            }

            dynamic p = PropPorId(id);
            int valor = Ajustar(id, valorDeseado);
            try
            {
                p.Value = valor;
                Log("'" + nombre + "' (id " + id + ") = " + valor + (valor != valorDeseado ? " (ajustado de " + valorDeseado + ")" : "") + " OK");
            }
            catch (Exception ex)
            {
                Log("FALLO '" + nombre + "' (id " + id + ") = " + valor + ": " + ex.Message);
                if (critica)
                    throw new COMEscaneo("El driver rechazó '" + nombre + "' = " + valor + ": " + ex.Message, ex);
            }
        }

        public int ValorPropiedad(int id, int def)
        {
            try
            {
                dynamic p = PropPorId(id);
                if (p != null) return Convert.ToInt32(p.Value);
            }
            catch { }
            return def;
        }

        #endregion

        #region Escaneo

        /// <summary>
        /// Configura el ítem para un escaneo a la resolución pedida.
        /// </summary>
        public void Configurar(int dpi, ColorMode modo, NormRect? areaNormalizada)
        {
            Log("Configurar: dpi=" + dpi + ", modo=" + modo + ", area=" +
                (areaNormalizada.HasValue
                    ? areaNormalizada.Value.X + "," + areaNormalizada.Value.Y + "," + areaNormalizada.Value.W + "," + areaNormalizada.Value.H
                    : "completa"));
            _areaVigente = areaNormalizada;

            int dpiReal = dpi;
            var listaRes = ValoresLista(IdDe(N_XRes, 6147));
            if (listaRes.Count > 0)
                dpiReal = listaRes.Select(Convert.ToInt32).OrderBy(v => Math.Abs(v - dpi)).First();

            // Las extensiones del driver se interpretan en unidades de la resolución
            // VIGENTE. Si cambiamos de resolución sin resetearlas, el driver valida
            // las extensiones viejas contra el NUEVO máximo y rechaza el cambio
            // ("Horizontal Resolution = 100: El parámetro no es correcto" tras un
            // escaneo a 300 dpi con área recortada). Solución: poner posición 0 y
            // extensiones = cama completa expresada en la resolución MÁS BAJA de las
            // dos (valor válido tanto antes como después del cambio), negociar la
            // resolución y recién ahí aplicar el área objetivo.
            if (_dpiVigente > 0 && dpiReal != _dpiVigente)
            {
                int dpiSeguro = Math.Min(dpiReal, _dpiVigente);
                int camaX = Math.Max(1, (int)Math.Round((double)_extBaseX * dpiSeguro / _resBase));
                int camaY = Math.Max(1, (int)Math.Round((double)_extBaseY * dpiSeguro / _resBase));
                Log("Negociando resolución " + _dpiVigente + " → " + dpiReal +
                    ": reseteo área a " + camaX + "×" + camaY + " (dpi seguro " + dpiSeguro + ")");
                PonerPropiedad(N_XPos, 0, critica: false);
                PonerPropiedad(N_YPos, 0, critica: false);
                PonerPropiedad(N_XExt, camaX, critica: false);
                PonerPropiedad(N_YExt, camaY, critica: false);
            }

            PonerPropiedad(N_XRes, dpiReal);
            PonerPropiedad(N_YRes, dpiReal);
            _dpiVigente = dpiReal;

            int tipoDato = modo == ColorMode.Color ? 3 : modo == ColorMode.EscalaDeGrises ? 2 : 0;
            PonerPropiedad(N_DataType, tipoDato, critica: false);
            PonerPropiedad(N_Intent, modo == ColorMode.Color ? 1 : modo == ColorMode.EscalaDeGrises ? 2 : 4, critica: false);

            // Cama completa en device units a la resolución objetivo.
            int fullX = (int)Math.Round((double)_extBaseX * dpiReal / _resBase);
            int fullY = (int)Math.Round((double)_extBaseY * dpiReal / _resBase);

            int xPos = 0, yPos = 0, wExt = fullX, hExt = fullY;
            if (areaNormalizada.HasValue)
            {
                var r = areaNormalizada.Value;
                r.Clamp();
                xPos = (int)Math.Round(r.X * fullX);
                yPos = (int)Math.Round(r.Y * fullY);
                wExt = Math.Max(8, (int)Math.Round(r.W * fullX));
                hExt = Math.Max(8, (int)Math.Round(r.H * fullY));
                wExt = Math.Min(wExt, fullX - xPos);
                hExt = Math.Min(hExt, fullY - yPos);
            }

            PonerPropiedad(N_XPos, xPos);
            PonerPropiedad(N_YPos, yPos);
            PonerPropiedad(N_XExt, wExt);
            PonerPropiedad(N_YExt, hExt);
            Log("Área configurada: pos " + xPos + "," + yPos + " tamaño " + wExt + "×" + hExt + " (cama " + fullX + "×" + fullY + ")");
        }

        /// <summary>
        /// Escanea una página. Prueba JPEG → PNG → BMP; si llega BMP lo convierte
        /// a JPEG (el driver de Brother prefiere BMP).
        /// </summary>
        public byte[] Escanear()
        {
            string[] formatos = { FormatoJpeg, FormatoPng, FormatoBmp };
            Exception ultima = null;

            foreach (var formato in formatos)
            {
                try
                {
                    Log("Transfer " + formato + "…");
                    dynamic img = _item.Transfer(formato);
                    string temp = Path.Combine(Path.GetTempPath(), "mpsscanlab_" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        img.SaveFile(temp + ".dat");
                        var bytes = File.ReadAllBytes(temp + ".dat");
                        Log("Recibidos " + bytes.Length + " bytes.");

                        // Si vino BMP, convertir a JPEG para manejar todo uniforme.
                        if (formato == FormatoBmp || EsBmp(bytes))
                        {
                            Log("Convirtiendo BMP → JPEG…");
                            var bmp = Services.ImageService.Decodificar(bytes);
                            bytes = Services.ImageService.CodificarJpeg(bmp, 92);
                            Log("JPEG generado: " + bytes.Length + " bytes.");
                        }
                        return bytes;
                    }
                    finally
                    {
                        try { File.Delete(temp + ".dat"); } catch { }
                    }
                }
                catch (COMEscaneo) { throw; }
                catch (System.Runtime.InteropServices.COMException ce)
                {
                    Log("Transfer " + formato + " falló: 0x" + ce.HResult.ToString("X8") + " " + ce.Message);
                    ultima = ce;
                }
                catch (Exception ex)
                {
                    Log("Transfer " + formato + " falló: " + ex.Message);
                    ultima = ex;
                }
            }

            throw new COMEscaneo(TraducirErrorWia(
                (ultima as System.Runtime.InteropServices.COMException)?.HResult ?? 0, ultima ?? new Exception()), ultima);
        }

        private static bool EsBmp(byte[] bytes)
            => bytes.Length > 2 && bytes[0] == 0x42 && bytes[1] == 0x4D; // "BM"

        /// <summary>
        /// Escanea con la API cruda de WIA (IWiaDataTransfer::idtGetBandedData):
        /// el driver entrega los píxeles EN BANDAS mientras el carro escanea.
        /// Cada tanto notifica el avance por 'alProgreso' (filas ya disponibles)
        /// para que la UI muestre la imagen EN VIVO. Devuelve el BMP completo
        /// (BITMAPFILEHEADER + DIB recibido). Si algo falla, la persona que llama
        /// puede recaer en Escanear() (transferencia clásica).
        /// </summary>
        public byte[] EscanearProgresivo(Action<int, int, int, bool, int, byte[]> alProgreso)
        {
            var sw = Stopwatch.StartNew();
            Log("EscanearProgresivo: iniciando camino crudo (banded)…");

            // 1) Sesión cruda NUEVA sobre el mismo dispositivo (estado fresco:
            //    siempre arranca en la resolución base, así que la negociación
            //    de extents es trivial).
            if (string.IsNullOrEmpty(_idDispositivoActual))
                throw new COMEscaneo("Sin DeviceID para el camino crudo.");
            var dm = (WiaRaw.IWiaDevMgr)new WiaRaw.WiaDevMgrClass();
            WiaRaw.IWiaItem raiz;
            int hr = dm.CreateDevice(_idDispositivoActual, out raiz);
            if (hr < 0) throw new COMEscaneo("CreateDevice crudo falló: 0x" + hr.ToString("X8"));

            // 2) Ítem de datos (flatbed; evita Feeder/ADF).
            WiaRaw.IWiaItem item = raiz;
            WiaRaw.IEnumWiaItem hijos;
            if (raiz.EnumChildItems(out hijos) >= 0)
            {
                for (;;)
                {
                    WiaRaw.IWiaItem h; uint leidos;
                    if (hijos.Next(1, out h, out leidos) < 0 || leidos == 0) break;
                    int tipo; h.GetItemType(out tipo);
                    string nombre = WiaRaw.LeerStr((WiaRaw.IWiaPropertyStorage)h, "Item Name");
                    Log("  crudo: hijo '" + nombre + "' tipo=" + tipo);
                    bool transferible = (tipo & 3) != 0; // imagen | archivo
                    bool esFeeder = nombre.IndexOf("Feeder", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    nombre.IndexOf("ADF", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (item == raiz && transferible && !esFeeder) item = h;
                }
            }

            var psi = (WiaRaw.IWiaPropertyStorage)item;
            int resVieja = Math.Max(1, WiaRaw.LeerI4(psi, N_XRes, 200));
            int extViejaX = WiaRaw.LeerI4(psi, N_XExt, 0);
            int extViejaY = WiaRaw.LeerI4(psi, N_YExt, 0);
            Log("  crudo: base " + resVieja + " dpi, extents " + extViejaX + "×" + extViejaY);

            // 3) Configuración espejo de Configurar(), pero en la sesión cruda.
            //    (El caller ya configuró la sesión Automation; esta es la que
            //    realmente transfiere.)
            int dpiReal = _dpiVigente > 0 ? _dpiVigente : resVieja;
            if (dpiReal != resVieja)
            {
                int dpiSeguro = Math.Min(dpiReal, resVieja);
                WiaRaw.Escribir(psi, N_XPos, 0);
                WiaRaw.Escribir(psi, N_YPos, 0);
                WiaRaw.Escribir(psi, N_XExt, Math.Max(1, (int)Math.Round((double)extViejaX * dpiSeguro / resVieja)));
                WiaRaw.Escribir(psi, N_YExt, Math.Max(1, (int)Math.Round((double)extViejaY * dpiSeguro / resVieja)));
            }
            WiaRaw.Escribir(psi, N_XRes, dpiReal);
            WiaRaw.Escribir(psi, N_YRes, dpiReal);

            int fullX = (int)Math.Round((double)extViejaX * dpiReal / resVieja);
            int fullY = (int)Math.Round((double)extViejaY * dpiReal / resVieja);
            int xPos = 0, yPos = 0, wExt = fullX, hExt = fullY;
            if (_areaVigente.HasValue)
            {
                var r = _areaVigente.Value;
                r.Clamp();
                xPos = (int)Math.Round(r.X * fullX);
                yPos = (int)Math.Round(r.Y * fullY);
                wExt = Math.Max(8, (int)Math.Round(r.W * fullX));
                hExt = Math.Max(8, (int)Math.Round(r.H * fullY));
                wExt = Math.Min(wExt, fullX - xPos);
                hExt = Math.Min(hExt, fullY - yPos);
            }
            WiaRaw.Escribir(psi, N_XPos, xPos);
            WiaRaw.Escribir(psi, N_YPos, yPos);
            WiaRaw.Escribir(psi, N_XExt, wExt);
            WiaRaw.Escribir(psi, N_YExt, hExt);
            Log("  crudo: área pos " + xPos + "," + yPos + " tamaño " + wExt + "×" + hExt);

            // Media Type = TYMED_CALLBACK (128): habilita la entrega por bandas.
            int hrMt = WiaRaw.Escribir(psi, "Media Type", 128);
            Log("  crudo: Media Type=128 hr=0x" + (hrMt & 0xFFFFFFFF).ToString("X8") +
                " (formato vigente: " + WiaRaw.LeerStr(psi, "Format") + ")");

            // 4) Transferencia por bandas.
            var transfer = (WiaRaw.IWiaDataTransfer)item;
            var ms = new MemoryStream();
            long ultimaNotificacion = 0;
            int ancho = 0, alto = 0, bpp = 24, headerLen = 0, stride = 0;
            bool topDown = true;
            byte[] ultimoTramo = null;

            var cb = new WiaRaw.CallbackBanded
            {
                Handler = (mensaje, estado, porcentaje, offset, largo, buffer) =>
                {
                    if (mensaje == 2 && largo > 0 && buffer != IntPtr.Zero) // IT_MSG_DATA
                    {
                        var pedazo = new byte[largo];
                        Marshal.Copy(buffer, pedazo, 0, largo);
                        ms.Write(pedazo, 0, largo);

                        // ¿Ya conocemos las dimensiones? (primeros 40 bytes: BITMAPINFOHEADER)
                        if (ancho == 0 && ms.Length >= 40)
                        {
                            var b = ms.GetBuffer();
                            ancho = BitConverter.ToInt32(b, 4);
                            alto = BitConverter.ToInt32(b, 8);
                            bpp = BitConverter.ToUInt16(b, 14);
                            topDown = alto < 0;
                            alto = Math.Abs(alto);
                            int clrUsed = BitConverter.ToInt32(b, 32);
                            headerLen = 40 + (bpp <= 8 ? (clrUsed > 0 ? clrUsed : 1 << bpp) * 4 : 0);
                            stride = ((ancho * bpp + 31) / 32) * 4;
                            Log("  crudo: DIB " + ancho + "×" + alto + " " + bpp + "bpp, header " +
                                headerLen + ", stride " + stride + (topDown ? " (top-down)" : " (bottom-up)"));
                        }

                        // Notificación de avance (máx. ~7 veces/segundo, con copia).
                        if (alProgreso != null && ancho > 0)
                        {
                            long ahora = sw.ElapsedMilliseconds;
                            if (ahora - ultimaNotificacion >= 140)
                            {
                                ultimaNotificacion = ahora;
                                var b = ms.GetBuffer();
                                int filas = (int)Math.Min(alto, (ms.Length - headerLen) / Math.Max(1, stride));
                                if (filas > 0)
                                {
                                    var copia = new byte[headerLen + filas * stride];
                                    Buffer.BlockCopy(b, 0, copia, 0, copia.Length);
                                    ultimoTramo = copia;
                                    try { alProgreso(ancho, alto, bpp, topDown, filas, copia); }
                                    catch (Exception ex) { Log("  crudo: alProgreso falló: " + ex.Message); }
                                }
                            }
                        }
                    }
                    return 0; // S_OK: continuar
                }
            };

            var info = new WiaRaw.WIA_DATA_TRANSFER_INFO
            {
                ulSize = (uint)Marshal.SizeOf(typeof(WiaRaw.WIA_DATA_TRANSFER_INFO)),
                ulBufferSize = 131072
            };
            hr = transfer.idtGetBandedData(ref info, cb);
            if (hr < 0)
                throw new COMEscaneo("Transferencia por bandas falló: 0x" + hr.ToString("X8"));

            Log("  crudo: bandas completas en " + sw.Elapsed.TotalSeconds.ToString("0.0") + "s, " +
                ms.Length + " bytes, " + ancho + "×" + alto + " " + bpp + "bpp");

            // 5) Envolver el DIB en un BMP (BITMAPFILEHEADER + DIB) y entregar.
            int offBits = 14 + headerLen;
            var bmp = new byte[14 + ms.Length];
            bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
            int tamTotal = bmp.Length;
            bmp[2] = (byte)tamTotal; bmp[3] = (byte)(tamTotal >> 8);
            bmp[4] = (byte)(tamTotal >> 16); bmp[5] = (byte)(tamTotal >> 24);
            bmp[10] = (byte)offBits; bmp[11] = (byte)(offBits >> 8);
            bmp[12] = (byte)(offBits >> 16); bmp[13] = (byte)(offBits >> 24);
            Buffer.BlockCopy(ms.GetBuffer(), 0, bmp, 14, (int)ms.Length);

            // Notificación final (imagen completa).
            if (alProgreso != null && ancho > 0)
            {
                int filas = (int)Math.Min(alto, (ms.Length - headerLen) / Math.Max(1, stride));
                if (filas > 0)
                {
                    try { alProgreso(ancho, alto, bpp, topDown, filas, bmp); }
                    catch { }
                }
            }

            // Convertir a JPEG como hace Escanear() para unificar el pipeline.
            Log("  crudo: convirtiendo a JPEG…");
            var decodificado = Services.ImageService.Decodificar(bmp);
            var jpeg = Services.ImageService.CodificarJpeg(decodificado, 92);
            Log("  crudo: JPEG final " + jpeg.Length + " bytes.");
            return jpeg;
        }

        #endregion

        #region Utilidades

        private void AsegurarDeviceManager()
        {
            if (_deviceManager != null) return;
            Type t = Type.GetTypeFromProgID("WIA.DeviceManager")
                ?? throw new COMEscaneo("No se encontró WIA (wiaaut.dll) en este sistema.");
            _deviceManager = Activator.CreateInstance(t);
        }

        private static string LeerProp(dynamic contenedor, string nombre, string def)
        {
            try
            {
                dynamic p = contenedor.Properties[nombre];
                return p?.Value?.ToString() ?? def;
            }
            catch
            {
                return def;
            }
        }

        public static string TraducirErrorWia(int hresult, Exception ex)
        {
            switch ((uint)hresult)
            {
                case 0x80210006: return "No hay papel/documento detectado por el escáner.";
                case 0x8021000A: return "El escáner está ocupado. Espere un momento y reintente.";
                case 0x80210015: return "El escáner está desconectado o apagado. Revise el cable USB y encienda el equipo.";
                case 0x80210016: return "El escáner no responde. Desconecte y reconecte el USB.";
                case 0x8021000B: return "Operación cancelada.";
                case 0x80210005: return "El escáner no soporta la configuración pedida (resolución/modo de color).";
                default: return "Error de escaneo: " + (ex?.Message ?? ("0x" + hresult.ToString("X8")));
            }
        }

        /// <summary>
        /// Registro de depuración en %TEMP%\mps_scan_lab.log.
        /// </summary>
        public static void Log(string mensaje)
        {
            try
            {
                File.AppendAllText(
                    Path.Combine(Path.GetTempPath(), "mps_scan_lab.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff ") + mensaje + Environment.NewLine);
            }
            catch { }
        }

        public void Dispose()
        {
            _item = null;
            _device = null;
            _deviceManager = null;
        }
    }

    #endregion

    /// <summary>Excepción con mensaje amigable para el usuario.</summary>
    public class COMEscaneo : Exception
    {
        public COMEscaneo(string mensaje) : base(mensaje) { }
        public COMEscaneo(string mensaje, Exception inner) : base(mensaje, inner) { }
    }

    /// <summary>
    /// Interop COM crudo de WIA 1.0 (wia_xp.h), necesario para la transferencia
    /// POR BANDAS (idtGetBandedData): los vtables fueron copiados del header del
    /// SDK. La capa Automation (wiaaut.dll) NO expone este camino.
    /// </summary>
    internal static class WiaRaw
    {
        // ---- IWiaDevMgr (WIA 1.0; coclase registrada como out-of-proc) ----
        [ComImport, Guid("A1F4E726-8CF1-11D1-BF92-0060081ED811")]
        public class WiaDevMgrClass { }

        [ComImport, Guid("5EB2502A-8CF1-11D1-BF92-0060081ED811"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IWiaDevMgr
        {
            [PreserveSig] int EnumDeviceInfo(int lFlag, out IntPtr ppIEnum);
            [PreserveSig] int CreateDevice([MarshalAs(UnmanagedType.BStr)] string bstrDeviceID, out IWiaItem ppWiaItemRoot);
            [PreserveSig] int SelectDeviceDlg(IntPtr hwndParent, int lDeviceType, int lFlags,
                [MarshalAs(UnmanagedType.BStr)] ref string pbstrDeviceID, out IWiaItem ppItemRoot);
            [PreserveSig] int SelectDeviceDlgID(IntPtr hwndParent, int lDeviceType, int lFlags,
                [MarshalAs(UnmanagedType.BStr)] ref string pbstrDeviceID);
            [PreserveSig] int GetImageDlg(IntPtr hwndParent, int lDeviceType, int lFlags, int lIntent,
                IWiaItem pItemRoot, [MarshalAs(UnmanagedType.BStr)] string bstrFilename, ref Guid pguidFormat);
            [PreserveSig] int RegisterEventCallbackProgram(int lFlags, [MarshalAs(UnmanagedType.BStr)] string bstrDeviceID,
                ref Guid pEventGUID, [MarshalAs(UnmanagedType.BStr)] string bstrFullAppName,
                [MarshalAs(UnmanagedType.BStr)] string bstrCommandLineArg,
                [MarshalAs(UnmanagedType.BStr)] string bstrName, [MarshalAs(UnmanagedType.BStr)] string bstrDescription);
            [PreserveSig] int RegisterEventCallbackInterface(int lFlags, [MarshalAs(UnmanagedType.BStr)] string bstrDeviceID,
                ref Guid pEventGUID, IntPtr pIWiaEventCallback, IntPtr pEventObject);
            [PreserveSig] int RegisterEventCallbackCLSID(int lFlags, [MarshalAs(UnmanagedType.BStr)] string bstrDeviceID,
                ref Guid pEventGUID, ref Guid pClsID, [MarshalAs(UnmanagedType.BStr)] string bstrName,
                [MarshalAs(UnmanagedType.BStr)] string bstrDescription, [MarshalAs(UnmanagedType.BStr)] string bstrIcon);
            [PreserveSig] int AddDeviceDlg(IntPtr hwndParent, int lFlags);
        }

        // ---- IWiaItem (WIA 1.0, 15 métodos en el orden de wia_xp.h) ----
        [ComImport, Guid("4DB1AD10-3391-11D2-9A33-00C04FA36145"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IWiaItem
        {
            [PreserveSig] int GetItemType(out int pItemType);
            [PreserveSig] int AnalyzeItem(int lFlags);
            [PreserveSig] int EnumChildItems(out IEnumWiaItem ppIEnumWiaItem);
            [PreserveSig] int DeleteItem(int lFlags);
            [PreserveSig] int CreateChildItem(int lFlags, [MarshalAs(UnmanagedType.BStr)] string bstrItemName,
                [MarshalAs(UnmanagedType.BStr)] string bstrFullItemName, out IWiaItem ppIWiaItem);
            [PreserveSig] int EnumRegisterEventInfo(int lFlags, ref Guid pEventGUID, out IntPtr ppIEnum);
            [PreserveSig] int FindItemByName(int lFlags, [MarshalAs(UnmanagedType.BStr)] string bstrFullItemName, out IWiaItem ppIWiaItem);
            [PreserveSig] int DeviceDlg(IntPtr hwndParent, int lFlags, int lIntent, out int plItemCount, IntPtr ppIWiaItem);
            [PreserveSig] int DeviceCommand(int lFlags, ref Guid pCmdGUID, out IWiaItem ppIWiaItem);
            [PreserveSig] int GetRootItem(out IWiaItem ppIWiaItem);
            [PreserveSig] int EnumDeviceCapabilities(int lFlags, out IntPtr ppIEnumWIA_DEV_CAPS);
            [PreserveSig] int DumpItemData([MarshalAs(UnmanagedType.BStr)] out string bstrData);
            [PreserveSig] int DumpDrvItemData([MarshalAs(UnmanagedType.BStr)] out string bstrData);
            [PreserveSig] int DumpTreeItemData([MarshalAs(UnmanagedType.BStr)] out string bstrData);
            [PreserveSig] int Diagnostic(IntPtr pBuffer);
        }

        [ComImport, Guid("5E8383FC-3391-11D2-9A33-00C04FA36145"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IEnumWiaItem
        {
            [PreserveSig] int Next(uint celt, out IWiaItem rgelt, out uint pceltFetched);
            [PreserveSig] int Skip(uint celt);
            [PreserveSig] int Reset();
            [PreserveSig] int Clone(out IEnumWiaItem ppIEnum);
        }

        // ---- IWiaPropertyStorage (IPropertyStorage + extras de WIA) ----
        [ComImport, Guid("98B5E8A0-29CC-491A-AAC0-E6DB4FDCCEB6"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IWiaPropertyStorage
        {
            [PreserveSig] int ReadMultiple(uint cpspec,
                [In, MarshalAs(UnmanagedType.LPArray)] PROPSPEC[] rgpspec,
                [In, Out, MarshalAs(UnmanagedType.LPArray)] PROPVARIANT[] rgpropvar);
            [PreserveSig] int WriteMultiple(uint cpspec,
                [In, MarshalAs(UnmanagedType.LPArray)] PROPSPEC[] rgpspec,
                [In, MarshalAs(UnmanagedType.LPArray)] PROPVARIANT[] rgpropvar, int propidNameFirst);
            [PreserveSig] int DeleteMultiple(uint cpspec, [In, MarshalAs(UnmanagedType.LPArray)] PROPSPEC[] rgpspec);
            [PreserveSig] int ReadPropertyNames(uint cpropid, [In, MarshalAs(UnmanagedType.LPArray)] int[] rgpropid, IntPtr[] rglpwstrName);
            [PreserveSig] int WritePropertyNames(uint cpropid, [In, MarshalAs(UnmanagedType.LPArray)] int[] rgpropid, IntPtr[] rglpwstrName);
            [PreserveSig] int DeletePropertyNames(uint cpropid, [In, MarshalAs(UnmanagedType.LPArray)] int[] rgpropid);
            [PreserveSig] int Commit(int grfCommitFlags);
            [PreserveSig] int Revert();
            [PreserveSig] int Enum(out IntPtr ppenum);
            [PreserveSig] int SetTimes(IntPtr pctime, IntPtr patime, IntPtr pmtime);
            [PreserveSig] int SetClass(ref Guid clsid);
            [PreserveSig] int Stat(IntPtr pstatpsstg);
            [PreserveSig] int GetPropertyAttributes(uint cpspec,
                [In, MarshalAs(UnmanagedType.LPArray)] PROPSPEC[] rgpspec,
                [In, Out, MarshalAs(UnmanagedType.LPArray)] uint[] rgflags,
                [In, Out, MarshalAs(UnmanagedType.LPArray)] PROPVARIANT[] rgpropvar);
            [PreserveSig] int GetCount(out uint pulNumProps);
            [PreserveSig] int GetPropertyStream(ref Guid pCompatibilityId, out IntPtr ppIStream);
            [PreserveSig] int SetPropertyStream(ref Guid pCompatibilityId, IntPtr pIStream);
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PROPSPEC
        {
            public uint ulKind;   // 0 = LPWSTR, 1 = PROPID
            public IntPtr lpwstr; // unión: puntero o propid
            public static PROPSPEC PorNombre(string nombre)
                => new PROPSPEC { ulKind = 0, lpwstr = Marshal.StringToCoTaskMemUni(nombre) };
        }

        // PROPVARIANT nativo mide 24 bytes en x64 (payload de 16); el campo p2 es el relleno.
        [StructLayout(LayoutKind.Sequential)]
        public struct PROPVARIANT
        {
            public short vt;
            public short r1, r2, r3;
            public IntPtr p;
            public IntPtr p2;
            public static PROPVARIANT I4(int v) => new PROPVARIANT { vt = 3 /* VT_I4 */, p = (IntPtr)v };
            public int AsI4() { return (int)p.ToInt64(); }
        }

        // ---- IWiaDataTransfer (transferencia por bandas) + callback ----
        [ComImport, Guid("A6CEF998-A5B0-11D2-A08F-00C04F72DC3C"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IWiaDataTransfer
        {
            [PreserveSig] int idtGetData(IntPtr pMedium, IntPtr pCallback); // no se usa
            [PreserveSig] int idtGetBandedData(ref WIA_DATA_TRANSFER_INFO info, IWiaDataCallback callback);
            [PreserveSig] int idtQueryGetData(ref WIA_FORMAT_INFO pfe);
            [PreserveSig] int idtEnumWIA_FORMAT_INFO(out IntPtr ppEnum);
            [PreserveSig] int idtGetExtendedTransferInfo(ref WIA_EXTENDED_TRANSFER_INFO info);
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WIA_DATA_TRANSFER_INFO
        {
            public uint ulSize;
            public uint ulSection;
            public uint ulBufferSize;
            public int bDoubleBuffer;
            public uint r1, r2, r3;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WIA_EXTENDED_TRANSFER_INFO
        {
            public uint ulSize, ulMinBufferSize, ulOptimalBufferSize, ulMaxBufferSize, ulNumBuffers;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WIA_FORMAT_INFO
        {
            public Guid guid;
            public int tymed;
        }

        [ComImport, Guid("A558A866-A5B0-11D2-A08F-00C04F72DC3C"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IWiaDataCallback
        {
            [PreserveSig] int BandedDataCallback(int lMessage, int lStatus, int lPercentComplete,
                int lOffset, int lLength, int lReserved, int lResLength, IntPtr pbBuffer);
        }

        [ComVisible(true)]
        public class CallbackBanded : IWiaDataCallback
        {
            public Func<int, int, int, int, int, IntPtr, int> Handler;
            public int BandedDataCallback(int lMessage, int lStatus, int lPercentComplete,
                int lOffset, int lLength, int lReserved, int lResLength, IntPtr pbBuffer)
                => Handler != null ? Handler(lMessage, lStatus, lPercentComplete, lOffset, lLength, pbBuffer) : 0;
        }

        // ---- helpers de propiedades por NOMBRE ----
        public static int LeerI4(IWiaPropertyStorage ps, string nombre, int defecto)
        {
            var spec = new[] { PROPSPEC.PorNombre(nombre) };
            var val = new PROPVARIANT[1];
            try
            {
                if (ps.ReadMultiple(1, spec, val) >= 0 && val[0].vt == 3) return val[0].AsI4();
            }
            catch { }
            return defecto;
        }

        public static string LeerStr(IWiaPropertyStorage ps, string nombre)
        {
            var spec = new[] { PROPSPEC.PorNombre(nombre) };
            var val = new PROPVARIANT[1];
            try
            {
                if (ps.ReadMultiple(1, spec, val) >= 0)
                {
                    if (val[0].vt == 8) return Marshal.PtrToStringUni(val[0].p) ?? "";
                    if (val[0].vt == 72) return Marshal.PtrToStructure<Guid>(val[0].p).ToString(); // VT_CLSID
                }
            }
            catch { }
            return "";
        }

        public static int Escribir(IWiaPropertyStorage ps, string nombre, int valor)
        {
            var spec = new[] { PROPSPEC.PorNombre(nombre) };
            var vals = new[] { PROPVARIANT.I4(valor) };
            int hr = 0;
            try { hr = ps.WriteMultiple(1, spec, vals, 0); }
            catch (Exception ex) { WiaBackend.Log("  crudo: escribiendo '" + nombre + "': " + ex.Message); }
            finally
            {
                Marshal.FreeCoTaskMem(spec[0].lpwstr);
            }
            return hr;
        }
    }
}
