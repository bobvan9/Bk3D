// Entry point: one Bk3D process runs its main windows. A file association or
// command-line path opens directly in a window; with no path the first window
// opens empty. Only one instance runs per profile: a later launch hands its
// command line to the running instance, which opens the file as a tab in an
// existing window (or brings forward the tab already showing it) and exits.

using System.Runtime.InteropServices;
using Bk3D.App.Chrome;

namespace Bk3D.App;

static class Program
{
    // Process start, so every startup stage can be reported in one line: a window that takes
    // seconds to appear is the one thing a user sees before any model does.
    internal static readonly long StartTicks = System.Diagnostics.Stopwatch.GetTimestamp();

    internal static long StartupMs =>
        (long)System.Diagnostics.Stopwatch.GetElapsedTime(StartTicks).TotalMilliseconds;

    [STAThread]
    static int Main(string[] args)
    {
        _ = StartTicks;
        AppLog.Install();
        if (TryUpdateNotice(args, out var noticeVersion))
            return UpdateNoticeHost.Run(noticeVersion);
        using var guard = SingleInstance.Acquire();
        if (guard == null)
        {
            AppLog.Info($"Second launch: forwarding {AppLog.FormatArgs(args)}");
            SingleInstance.Forward(args);
            return 0;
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
        return 0;
    }

    private static bool TryUpdateNotice(string[] args, out string version)
    {
        version = "";
        for (var i = 0; i < args.Length; i++)
        {
            if (!string.Equals(args[i].Trim(), "--update-notice", StringComparison.OrdinalIgnoreCase)) continue;
            if (i + 1 < args.Length)
            {
                var next = args[i + 1].Trim().Trim('"');
                if (!next.StartsWith("--", StringComparison.Ordinal)) version = next;
            }
            return true;
        }
        return false;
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
            ".step" or ".stp" or ".igs" or ".iges" or ".sldprt" or ".x_t" or ".stl" or ".bk3d" => true,
            _ => false,
        };
}
