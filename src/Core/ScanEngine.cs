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
        /// Conecta al dispositivo indicado (en el hilo STA persistente).
        /// </summary>
        public Task ConectarAsync(InfoDispositivo info)
        {
            return Task.Run(() =>
            {
                EnSta<object>(() =>
                {
                    _backend?.Dispose();
                    _backend = new WiaBackend();
                    _backend.Conectar(info);
                    _dispositivo = info;
                    return null;
                });
                Notificar("Conectado a " + info.Nombre);
            });
        }

        public class ResultadoEscaneo
        {
            public byte[] Jpeg;
            public int Dpi;
            public ColorMode Modo;
            public NormRect? AreaUsada; // normalizada respecto al cristal completo
        }

        /// <summary>
        /// Escanea una página con la configuración dada.
        /// </summary>
        public Task<ResultadoEscaneo> EscanearAsync(int dpi, ColorMode modo, NormRect? areaNormalizada)
        {
            return Task.Run(() =>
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
                        // carro escanea. Notifica copias de los datos ya recibidos.
                        var alProgreso = ProgresoVivo;
                        jpeg = _backend.EscanearProgresivo(alProgreso != null
                            ? (a, h, bpp, td, filas, datos) => alProgreso(a, h, bpp, td, filas, datos)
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
            });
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
