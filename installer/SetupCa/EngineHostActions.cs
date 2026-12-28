using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using WixToolset.Dtf.WindowsInstaller;

namespace Bk3D.SetupCa;

// Runs the update service host (stop/uninstall/install, relaunch app) and removes its
// folder/version marker on uninstall. Deferred MSI custom actions cannot use FileRef
// executable actions reliably: Windows Installer fails with error 2753 when the referenced
// file is not marked for installation (unchanged update engine version, repair, or full
// uninstall). Invoking the installed host by path avoids that.
public static class EngineHostActions
{
    private const int ServiceCommandTimeoutMs = 120000;
    private const int RelaunchTimeoutMs = 15000;

    private const string UpdateFolder = "Update";
    private const string UpdateExe = "Bk3D.UpdateHost.exe";
    private const string RegistryPath = @"Software\Bk3D";

    [CustomAction]
    public static ActionResult StopUpdateServiceBeforeInstall(Session session) =>
        RunHost(session, "--uninstall-service --keep-config", false, "stop update service");

    [CustomAction]
    public static ActionResult InstallUpdateService(Session session) =>
        RunHost(session, "--install-service", true, "install update service");

    [CustomAction]
    public static ActionResult UninstallUpdateServiceClean(Session session) =>
        RunHost(session, "--uninstall-service", false, "uninstall update service");

    [CustomAction]
    public static ActionResult RemoveUpdateFiles(Session session)
    {
        string installDir = ReadInstallDir(session, line => session.Log("remove update files: " + line));
        if (installDir.Length == 0)
        {
            session.Log("remove update files: install folder missing from custom action data, skipping Update.");
            return ActionResult.Success;
        }
        string target = Path.Combine(installDir, UpdateFolder);
        try
        {
            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
                session.Log("remove update files: removed " + target);
            }
        }
        catch (Exception ex)
        {
            session.Log("remove update files: could not remove " + target + ": " + ex.Message);
        }
        return ActionResult.Success;
    }

    [CustomAction]
    public static ActionResult RemoveSharedLogs(Session session)
    {
        try
        {
            string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (string.IsNullOrWhiteSpace(common)) return ActionResult.Success;
            string logs = Path.Combine(common, "Bk3D", "logs");
            if (!Directory.Exists(logs)) return ActionResult.Success;
            Directory.Delete(logs, recursive: true);
            session.Log("remove shared logs: removed " + logs);
        }
        catch (Exception ex)
        {
            session.Log("remove shared logs: could not remove shared service logs: " + ex.Message);
        }
        return ActionResult.Success;
    }

    [CustomAction]
    public static ActionResult ClearUpdateEngineVersion(Session session)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? key = baseKey.OpenSubKey(RegistryPath, writable: true);
            if (key != null && key.GetValue("UpdateEngineVersion") != null)
            {
                key.DeleteValue("UpdateEngineVersion", false);
                session.Log("clear update engine version: removed HKLM\\" + RegistryPath + "\\UpdateEngineVersion");
            }
        }
        catch (Exception ex)
        {
            session.Log("clear update engine version: could not remove UpdateEngineVersion: " + ex.Message);
        }
        return ActionResult.Success;
    }

    [CustomAction]
    public static ActionResult RelaunchBk3D(Session session)
    {
        try
        {
            string? installDir = ResolveInstallDir(session);
            if (string.IsNullOrEmpty(installDir))
            {
                session.Log("relaunch: install folder unknown, skipping.");
                return ActionResult.Success;
            }
            string exe = Path.Combine(installDir!, UpdateFolder, UpdateExe);
            if (!File.Exists(exe))
            {
                session.Log("relaunch: update host not found at " + exe + ", skipping.");
                return ActionResult.Success;
            }
            RunProcess(session, exe, "--relaunch-app", RelaunchTimeoutMs, "relaunch");
        }
        catch (Exception ex)
        {
            session.Log("relaunch failed: " + ex.Message);
        }
        return ActionResult.Success;
    }

    private static ActionResult RunHost(Session session, string arguments, bool checkExit, string label)
    {
        string installDir = ReadInstallDir(session, line => session.Log(label + ": " + line));
        if (installDir.Length == 0)
        {
            session.Log(label + ": install folder missing from custom action data, skipping.");
            return checkExit ? ActionResult.Failure : ActionResult.Success;
        }
        string exe = Path.Combine(installDir, UpdateFolder, UpdateExe);
        if (!File.Exists(exe))
        {
            session.Log(label + ": host executable not found at " + exe + ", skipping.");
            return checkExit ? ActionResult.Failure : ActionResult.Success;
        }
        int exitCode = RunProcess(session, exe, arguments, ServiceCommandTimeoutMs, label);
        if (exitCode == 0)
            return ActionResult.Success;
        if (checkExit)
        {
            session.Log(label + ": failed with exit code " + exitCode + ".");
            return ActionResult.Failure;
        }
        session.Log(label + ": ignored exit code " + exitCode + ".");
        return ActionResult.Success;
    }

    private static int RunProcess(Session session, string exe, string arguments, int timeoutMs, string label)
    {
        string? workingDir = Path.GetDirectoryName(exe);
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = arguments,
            WorkingDirectory = string.IsNullOrEmpty(workingDir) ? exe : workingDir!,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        try
        {
            using Process? process = Process.Start(psi);
            if (process == null)
            {
                session.Log(label + ": could not start " + exe + " " + arguments + ".");
                return -1;
            }
            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(); } catch (Exception) { }
                session.Log(label + ": " + exe + " " + arguments + " timed out.");
                return -1;
            }
            session.Log(label + ": " + exe + " " + arguments + " exited with code " + process.ExitCode + ".");
            return process.ExitCode;
        }
        catch (Exception ex)
        {
            session.Log(label + ": running " + exe + " failed: " + ex.Message);
            return -1;
        }
    }

    private static string ReadInstallDir(Session session, Action<string> log)
    {
        try
        {
            if (session.CustomActionData.TryGetValue("InstallDir", out string? dir) && !string.IsNullOrWhiteSpace(dir))
                return dir!.Trim().TrimEnd('\\', '/');
        }
        catch (Exception ex)
        {
            log("could not read custom action data: " + ex.Message);
        }
        return "";
    }

    private static string? ResolveInstallDir(Session session)
    {
        string? dir = session["INSTALLFOLDER"];
        if (string.IsNullOrWhiteSpace(dir))
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? key = baseKey.OpenSubKey(RegistryPath, writable: false);
            dir = key?.GetValue("InstallDir") as string;
        }
        if (string.IsNullOrWhiteSpace(dir))
            return null;
        return dir!.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
