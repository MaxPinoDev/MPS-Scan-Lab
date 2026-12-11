using System;
using System.IO;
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
        [STAThread]
        public static int Main(string[] args)
        {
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
        }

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
