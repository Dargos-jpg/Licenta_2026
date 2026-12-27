using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;

namespace WifiSignalOptimizer;

/// <summary>
/// interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private static string ErrorLogFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                     "WifiSignalOptimizer", "errors.log");

    /// <summary>
    /// global safety net (v2.6): before, any exception not caught locally (e.g. in an async void
    /// handler) closed the application without a message and the unsaved survey was lost.
    /// now the error is logged, shown to the user, and the application keeps running.
    /// </summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 1. exceptions on the UI thread: show, log, keep running
        DispatcherUnhandledException += (_, args) =>
        {
            LogError("UI", args.Exception);
            MessageBox.Show(
                $"A apărut o eroare neașteptată:\n{args.Exception.Message}\n\n" +
                "Aplicația continuă să ruleze. Salvează proiectul pentru siguranță.\n" +
                $"Detalii în: {ErrorLogFile}",
                "Eroare", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        // 2. faulted background tasks nobody awaited: only log them
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogError("Task", args.Exception);
            args.SetObserved();
        };
    }

    private static void LogError(string source, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ErrorLogFile)!);
            File.AppendAllText(ErrorLogFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source}: {ex}\n\n");
        }
        catch { /* logging must never throw */ }
    }
}
