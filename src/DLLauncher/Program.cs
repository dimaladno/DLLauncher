using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using DLLauncher.Services.Security;

namespace DLLauncher;

internal sealed class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                WriteEmergencyCrashLog("AppDomain.UnhandledException", ex);
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            WriteEmergencyCrashLog("TaskScheduler.UnobservedTaskException", e.Exception);
            e.SetObserved();
        };

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            WriteEmergencyCrashLog("Main.Fatal", ex);
            throw;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new Win32PlatformOptions { OverlayPopups = true })
            .WithInterFont()
            .LogToTrace();

    private static void WriteEmergencyCrashLog(string source, Exception ex)
    {
        try
        {
            var baseDir = AppContext.BaseDirectory?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var logDir = !string.IsNullOrWhiteSpace(baseDir)
                ? Path.Combine(baseDir, "data", "logs")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DLLauncher", "data", "logs");

            Directory.CreateDirectory(logDir);
            var safeEx = SensitiveDataRedactor.Redact(ex.ToString());
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [FATAL] [{source}] {safeEx}{Environment.NewLine}";
            File.AppendAllText(Path.Combine(logDir, "crash.log"), line);
        }
        catch
        {
            // Never throw from global crash logger
        }
    }
}
