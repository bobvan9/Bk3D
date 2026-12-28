using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using Bk3D.Update;
using Microsoft.Win32;

namespace Bk3D.UpdateHost;

internal static class InstalledAppVersion
{
    public static string Resolve()
    {
        string? exe = LocateAppExe();
        if (exe == null) return "";
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exe);
            var version = UpdateVersions.NormalizeVersion(info.FileVersion ?? info.ProductVersion);
            return version == new Version(0, 0, 0, 0) ? "" : version.ToString(4);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "";
        }
    }

    internal static string? LocateAppExe()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(UpdateServiceDefaults.RegistryKeyPath);
            if (key?.GetValue("InstallDir") is string dir && dir.Length > 0)
            {
                string fromRegistry = Path.Combine(dir, "Bk3D.exe");
                if (File.Exists(fromRegistry)) return fromRegistry;
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
        }
        // The update host lives in <Install>\Update next to Bk3D.exe.
        string baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string installDir = string.Equals(Path.GetFileName(baseDir), "Update", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(baseDir) ?? baseDir
            : baseDir;
        string nextToHost = Path.Combine(installDir, "Bk3D.exe");
        return File.Exists(nextToHost) ? nextToHost : null;
    }
}

internal static class AppProcess
{
    public static bool IsRunning()
    {
        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName("Bk3D");
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return false;
        }
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (!process.HasExited) return true;
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    return true;
                }
            }
            return false;
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }
}
