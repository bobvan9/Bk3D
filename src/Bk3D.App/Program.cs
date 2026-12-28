// Entry point: one Bk3D process runs its main windows. A file association or
// command-line path opens directly in a window; with no path the first window
// opens empty. Only one instance runs per profile: a later launch hands its
// command line to the running instance, which opens the file as a tab in an
// existing window (or brings forward the tab already showing it) and exits.

using System.Runtime.InteropServices;

namespace Bk3D.App;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        AppLog.Install();
        using var guard = SingleInstance.Acquire();
        if (guard == null)
        {
            AppLog.Info($"Second launch: forwarding {AppLog.FormatArgs(args)}");
            SingleInstance.Forward(args);
            return;
        }
        AppLog.Info($"Bk3D {AppInfo.VersionText} starting (pid {Environment.ProcessId}, {RuntimeInformation.OSDescription}); args: {AppLog.FormatArgs(args)}");
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => AppLog.Crash("UI thread", e.Exception);
        using var windows = new AppWindows(app);
        // Start after Application.Run has installed its dispatcher context.
        app.Dispatcher.BeginInvoke(new Action(() =>
        {
            windows.Start(args);
            if (!windows.KeepRunning)
            {
                AppLog.Info("Startup cancelled: no window opened.");
                app.Shutdown();
            }
        }));
        guard.Listen(windows.OnSecondLaunch);
        app.Run();
        AppLog.Info("Bk3D exited.");
    }

    internal static string? ResolveStartup(string[] args)
    {
        foreach (var raw in args)
        {
            var path = raw.Trim().Trim('"');
            if (path.Length == 0 || path.StartsWith("--", StringComparison.Ordinal)) continue;
            if (IsSupportedPath(path)) return path;
        }
        return null;
    }

    internal static bool IsSupportedPath(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".step" or ".stp" or ".igs" or ".iges" or ".sldprt" or ".x_t" or ".stl" or ".bk3d" or ".json" => true,
            _ => false,
        };
}
