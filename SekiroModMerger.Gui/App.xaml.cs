using System;
using System.IO;
using System.Text;
using System.Windows;

namespace SekiroModMerger.Gui;

public partial class App : Application {
    protected override void OnStartup(StartupEventArgs e) {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        DispatcherUnhandledException += (_, exArgs) => {
            WriteCrashLog(exArgs.Exception);
            MessageBox.Show(
                $"An unexpected error occurred:\n\n{exArgs.Exception.Message}\n\nDetails were saved to smm_crash.log in the application folder.",
                "Sekiro Param Merger — Error", MessageBoxButton.OK, MessageBoxImage.Error);
            exArgs.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, exArgs) => {
            if (exArgs.ExceptionObject is Exception ex) WriteCrashLog(ex);
        };

        base.OnStartup(e);

        var win = new MainWindow();
        MainWindow = win;
        win.Show();
    }

    private static void WriteCrashLog(Exception ex) {
        try {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "smm_crash.log");
            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}]\n{ex}\n----------------------------------------\n");
        } catch { }
    }
}
