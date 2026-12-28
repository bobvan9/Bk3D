using System.Diagnostics;
using System.Reflection;

namespace Bk3D.App;

internal static class AppInfo
{
    public static Version Version { get; } = Normalize(Assembly.GetExecutingAssembly().GetName().Version);
    public static string VersionText { get; } = Version.ToString(4);

    public static Version Normalize(Version? v) => v == null
        ? new Version(1, 0, 0, 1)
        : new Version(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build), Math.Max(0, v.Revision));

    public static string NoticesPath => Path.Combine(AppContext.BaseDirectory, "licenses", "THIRD_PARTY_NOTICES.txt");

    public static bool OpenUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not open {uri.AbsoluteUri} in the browser.", ex);
            return false;
        }
    }

    public static bool OpenNotices()
    {
        if (!File.Exists(NoticesPath)) return false;
        try
        {
            Process.Start(new ProcessStartInfo(NoticesPath) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not open {NoticesPath} in the browser.", ex);
            return false;
        }
    }

    public static bool OpenLogFolder()
    {
        try
        {
            var dir = AppLog.Dir;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not open the log folder {AppLog.Dir}.", ex);
            return false;
        }
    }
}
