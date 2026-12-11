using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace PrintLabScan.Core
{
    /// <summary>
    /// Motor de escaneo: mantiene UN hilo STA persistente (con Dispatcher) donde
    /// viven todos los objetos COM de WIA. Esto evita el error de RCW separado:
    /// los objetos COM se crean y se usan siempre en el mismo apartamento.
    /// </summary>
    public class ScanEngine : IDisposable
    {
        private WiaBackend _backend;          // SOLO tocar desde el hilo STA
        private InfoDispositivo _dispositivo;
        private Thread _hiloSta;
        private Dispatcher _dispatcher;
        private readonly object _lock = new object();

        /// <summary>Ticks (DateTime.UtcNow) del último dato recibido del escáner.
        /// 0 = sin actividad aún. Se actualiza con Interlocked (hilo STA → pool).</summary>
        private long _ultimoProgresoTicks;

        /// <summary>Piso del plazo del vigilante para operaciones sin estimado
        /// (conexión, etc.). IMPORTANTE: este driver entrega los datos TODOS AL
        /// FINAL del barrido mecánico — un escaneo legítimo de 1200 dpi tarda
        /// minutos sin emitir nada —, por eso el plazo se calcula a partir del
        /// tiempo estimado de la operación y nunca de un valor fijo corto.</summary>
        private const double MsPisoVigilante = 60_000;

        public event Action<string> Estado;

        /// <summary>
        /// Avance en vivo del escaneo (transferencia por bandas): se dispara en el
        /// hilo STA de WIA con COPIAS de los datos ya recibidos. Parámetros:
        /// ancho, alto, bpp, topDown, filasListas, datos (DIB: BITMAPINFOHEADER+filas).
        /// </summary>
        public event Action<int, int, int, bool, int, byte[]> ProgresoVivo;

        /// <summary>Dispositivo actualmente conectado.</summary>
        public InfoDispositivo DispositivoActual => _dispositivo;

        /// <summary>
        /// Arranca (si hace falta) el hilo STA persistente con bomba de mensajes.
        /// </summary>
        private void AsegurarHilo()
        {
            lock (_lock)
            {
                if (_hiloSta != null && _hiloSta.IsAlive) return;

                var listo = new ManualResetEventSlim(false);
                _hiloSta = new Thread(() =>
                {
                    _dispatcher = Dispatcher.CurrentDispatcher;
                    listo.Set();
                    Dispatcher.Run(); // bomba de mensajes; sale con InvokeShutdown
                });
                _hiloSta.SetApartmentState(ApartmentState.STA);
                _hiloSta.IsBackground = true;
                _hiloSta.Start();
                listo.Wait();
            }
        }

        /// <summary>
        /// Ejecuta una acción en el hilo STA persistente (bloquea al llamador).
        /// </summary>
        private T EnSta<T>(Func<T> accion)
        {
            AsegurarHilo();
            Exception error = null;
            T resultado = default;
            _dispatcher.Invoke(() =>
            {
                try { resultado = accion(); }
                catch (Exception ex) { error = ex; }
            });
            if (error != null)
            {
                if (error is COMEscaneo) throw error;
                throw new COMEscaneo(WiaBackend.TraducirErrorWia(
                    (error as System.Runtime.InteropServices.COMException)?.HResult ?? 0, error), error);
            }
            return resultado;
        }

        /// <summary>
        /// Vigilante (watchdog): corre la operación con un plazo basado en su
        /// duración esperada (segundosEstimados × 1,6 + 40 s, piso 60 s). No
        /// agrega carga: solo una espera con Task.WhenAny. Si el plazo se agota
        /// sin NINGÚN dato, reconstruye el canal WIA (hilo STA nuevo +
        /// reconexión) y reintenta UNA vez con el plazo duplicado. Si tampoco
        /// responde, lanza un error claro — la app nunca queda colgada y no se
        /// pierden las páginas ya escaneadas.
        /// </summary>
        private async Task<T> ConVigilanteAsync<T>(string nombre, Func<Task<T>> operacion, double segundosEstimados)
        {
            double msPlazo = Math.Max(MsPisoVigilante, segundosEstimados * 1600 + 40_000);
            for (int intento = 1; ; intento++)
            {
                var tarea = operacion();
                while (true)
                {
                    var fin = await Task.WhenAny(tarea, Task.Delay(3000));
                    if (fin == tarea) return await tarea;
                    long ultimo = System.Threading.Interlocked.Read(ref _ultimoProgresoTicks);
                    long edadMs = (DateTime.UtcNow.Ticks - ultimo) / TimeSpan.TicksPerMillisecond;
                    if (ultimo != 0 && edadMs < msPlazo) continue; // sigue llegando data
                    if (ultimo == 0 && (DateTime.UtcNow - _inicioOperacionUtc).TotalMilliseconds < msPlazo) continue;
                    break; // atascada
                }

                WiaBackend.Log(nombre + ": sin respuesta durante " + (msPlazo / 1000) +
                    " s (intento " + intento + "); reconstruyendo la conexión WIA…");
                RecrearHilo();

                if (intento >= 2)
                    throw new COMEscaneo("El escáner no responde. Revise el cable USB o la conexión Wi-Fi " +
                        "y pruebe de nuevo; si persiste, reinicie la app (las páginas ya escaneadas se conservan).");

                Notificar(nombre + ": el escáner no respondió; reconectando automáticamente…");
                await ReconectarInternoAsync();
                _inicioOperacionUtc = DateTime.UtcNow;
                msPlazo *= 2; // el reintento merece el doble de paciencia
            }
        }

        private DateTime _inicioOperacionUtc = DateTime.UtcNow;

        /// <summary>
        /// Descarta el hilo STA atascado y su backend. El hilo viejo queda
        /// abandonado (es de fondo; no puede abortarse de forma segura mientras
        /// está dentro de una llamada COM): si la llamada llega a desatascarse,
        /// el hilo termina solo. El canal nuevo se crea bajo demanda.
        /// </summary>
        private void RecrearHilo()
        {
            lock (_lock)
            {
                try { _dispatcher?.InvokeShutdown(); } catch { }
                _hiloSta = null;
                _dispatcher = null;
                _backend = null; // sus objetos COM vivían en el hilo abandonado
            }
        }

        /// <summary>Reconecta al último dispositivo en un canal WIA nuevo.
        /// Con plazo propio (20 s): si el servicio WIA (StiSvc) está caído o el
        /// driver no contesta, descarta el canal y falla con un mensaje claro —
        /// la reconexión NUNCA puede quedarse bloqueada, porque es la red de
        /// seguridad del propio watchdog.</summary>
        private async Task ReconectarInternoAsync()
        {
            var info = _dispositivo;
            if (info == null)
                throw new COMEscaneo("El escáner no responde y no hay un dispositivo para reconectar. " +
                    "Seleccione el escáner en la barra superior.");
            var tarea = Task.Run(() => EnSta<object>(() =>
            {
                _backend = new WiaBackend();
                _backend.Conectar(info);
                return null;
            }));
            var fin = await Task.WhenAny(tarea, Task.Delay(20_000));
            if (fin != tarea)
            {
                RecrearHilo(); // descarta el canal atascado y sus objetos COM
                throw new COMEscaneo("No pude reconectar al escáner (el servicio de escaneo de Windows " +
                    "no responde). Reinicie la app; si persiste, reinicie el escáner o la PC. " +
                    "Las páginas ya escaneadas se conservan.");
            }
            await tarea;
            Notificar("Reconectado a " + info.Nombre);
        }

        public List<InfoDispositivo> ListarDispositivos()
        {
            return EnSta(() =>
            {
                using (var temp = new WiaBackend())
                {
                    return temp.ListarDispositivos();
                }
            });
        }

        /// <summary>
        /// Conecta al dispositivo indicado (en el hilo STA persistente),
        /// vigilado por el watchdog: si el driver se atasca, reconstruye el
        /// canal y reintenta una vez antes de fallar.
        /// </summary>
        public Task ConectarAsync(InfoDispositivo info)
        {
            _inicioOperacionUtc = DateTime.UtcNow;
            _ultimoProgresoTicks = 0;
            return ConVigilanteAsync<object>("Conexión", async () =>
            {
                await Task.Run(() =>
                {
                    EnSta<object>(() =>
                    {
                        _dispositivo = info; // queda listo por si el watchdog reconecta
                        _backend?.Dispose();
                        _backend = new WiaBackend();
                        _backend.Conectar(info);
                        return null;
                    });
                });
                Notificar("Conectado a " + info.Nombre);
                return null;
            }, 0);
        }

        public class ResultadoEscaneo
        {
            public byte[] Jpeg;
            public int Dpi;
            public ColorMode Modo;
            public NormRect? AreaUsada; // normalizada respecto al cristal completo
        }

        /// <summary>
        /// Escanea una página con la configuración dada, vigilado por el
        /// watchdog. segundosEstimados = duración esperada (el mismo cálculo de
        /// la barra de progreso); de ahí sale el plazo antes de reconectar.
        /// </summary>
        public Task<ResultadoEscaneo> EscanearAsync(int dpi, ColorMode modo, NormRect? areaNormalizada, double segundosEstimados = 0)
        {
            _inicioOperacionUtc = DateTime.UtcNow;
            _ultimoProgresoTicks = 0;
            return ConVigilanteAsync<ResultadoEscaneo>("Escaneo", () => Task.Run(() =>
            {
                Notificar("Escaneando…");
                var res = EnSta(() =>
                {
                    if (_backend == null) throw new COMEscaneo("No hay escáner conectado.");
                    _backend.Configurar(dpi, modo, areaNormalizada);
                    byte[] jpeg;
                    try
                    {
                        // Camino progresivo (por bandas): imagen en vivo mientras el
                        // carro escanea. Notifica copias de los datos ya recibidos y
                        // reinicia el reloj del watchdog con cada dato.
                        var alProgreso = ProgresoVivo;
                        jpeg = _backend.EscanearProgresivo(alProgreso != null
                            ? (a, h, bpp, td, filas, datos) =>
                            {
                                System.Threading.Interlocked.Exchange(ref _ultimoProgresoTicks, DateTime.UtcNow.Ticks);
                                alProgreso(a, h, bpp, td, filas, datos);
                            }
                            : (Action<int, int, int, bool, int, byte[]>)null);
                    }
                    catch (Exception ex)
                    {
                        // Recaída: transferencia clásica (todo junto al final).
                        WiaBackend.Log("Progresivo falló (" + ex.Message + "); usando transferencia clásica.");
                        jpeg = _backend.Escanear();
                    }
                    return new ResultadoEscaneo { Jpeg = jpeg, Dpi = dpi, Modo = modo, AreaUsada = areaNormalizada };
                });
                Notificar("Página escaneada.");
                return res;
            }), segundosEstimados);
        }

        public CapacidadesEscaneo ObtenerCapacidades()
        {
            return EnSta(() => _backend?.Capacidades);
        }

        private void Notificar(string mensaje)
        {
            Estado?.Invoke(mensaje);
        }

        public void Dispose()
        {
            try
            {
                EnSta<object>(() =>
                {
                    _backend?.Dispose();
                    _backend = null;
                    return null;
                });
                _dispatcher?.InvokeShutdown();
            }
            catch { }
        }
    }
}
