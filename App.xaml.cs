using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using PictureCurator.Core;

namespace PictureCurator
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            DispatcherUnhandledException += OnUnhandled;
            AppDomain.CurrentDomain.UnhandledException += (s, a) => LogError(a.ExceptionObject as Exception);

            var settings = AppSettings.Load();
            string start = e.Args.Length > 0 ? e.Args[0] : null;
            var w = new MainWindow(settings, start);
            MainWindow = w;
            w.Show();
        }

        void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            // Never crash in the middle of culling: log, tell the user, keep running.
            LogError(e.Exception);
            (MainWindow as MainWindow)?.ShowError("Unexpected error: " + e.Exception.Message);
            e.Handled = true;
        }

        public static void LogError(Exception ex)
        {
            if (ex == null) return;
            try
            {
                Directory.CreateDirectory(AppSettings.LocalDataDir);
                File.AppendAllText(Path.Combine(AppSettings.LocalDataDir, "errors.log"),
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {ex}\r\n\r\n");
            }
            catch { }
        }
    }
}
