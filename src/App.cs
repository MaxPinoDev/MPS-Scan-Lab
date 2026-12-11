using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using PrintLabScan.UI;

namespace PrintLabScan
{
    /// <summary>
    /// Punto de entrada de MPS Scan Lab.
    /// </summary>
    public static class Program
    {
        /// <summary>Marca de "ya hay una instancia viva" de la app.</summary>
        private static Mutex _instanciaUnica;

        [STAThread]
        public static int Main(string[] args)
        {
            // Instancia única: si ya hay una ventana de MPS Scan Lab abierta,
            // traerla al frente y salir (sin duplicar la app).
            _instanciaUnica = new Mutex(false, "Local\\MPS-Scan-Lab-InstanciaUnica");
            bool nueva;
            try { nueva = _instanciaUnica.WaitOne(0); }
            catch (AbandonedMutexException) { nueva = true; } // la anterior murió sin liberar
            if (!nueva)
            {
                TraerAlFrente();
                return 0;
            }

            var app = new Application
            {
                ShutdownMode = ShutdownMode.OnMainWindowClose
            };

            app.DispatcherUnhandledException += (_, e) =>
            {
                LogCrash(e.Exception);
                MessageBox.Show(
                    "Error inesperado:\n" + e.Exception.Message,
                    "MPS Scan Lab", MessageBoxButton.OK, MessageBoxImage.Error);
                e.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                LogCrash(e.ExceptionObject as Exception);

            try
            {
                var ventana = new MainWindow();
                app.MainWindow = ventana;
                return app.Run(ventana);
            }
            catch (Exception ex)
            {
                LogCrash(ex);
                throw;
            }
            finally
            {
                // Mantener el Mutex vivo hasta el final (si lo recolectara el GC,
                // otra instancia podría arrancar en paralelo).
                try { _instanciaUnica.ReleaseMutex(); } catch { }
            }
        }

        /// <summary>Busca la ventana de la instancia ya en ejecución, la
        /// restaura si está minimizada y la trae al frente.</summary>
        private static void TraerAlFrente()
        {
            try
            {
                int actual = Process.GetCurrentProcess().Id;
                foreach (var p in Process.GetProcessesByName("MPSScanLab"))
                {
                    using (p)
                    {
                        if (p.Id == actual) continue;
                        var h = p.MainWindowHandle;
                        if (h == IntPtr.Zero) continue;
                        ShowWindow(h, SW_RESTORE);
                        SetForegroundWindow(h);
                    }
                }
            }
            catch { /* si no se pudo traer al frente, no importa: salimos igual */ }
        }

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        private const int SW_RESTORE = 9;

        /// <summary>Registro de errores de arranque en %TEMP%\mps_scan_lab.log.</summary>
        private static void LogCrash(Exception ex)
        {
            if (ex == null) return;
            try
            {
                File.AppendAllText(
                    Path.Combine(Path.GetTempPath(), "mps_scan_lab.log"),
                    "\r\n=== CRASH " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ===\r\n" +
                    ex + "\r\n");
            }
            catch { /* nada más se puede hacer */ }
        }
    }
}
