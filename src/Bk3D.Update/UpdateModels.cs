namespace Bk3D.Update;

public sealed record ReleaseInfo(
    string Version, string Tag, string Name, string Notes, string Url,
    string AssetName = "", string AssetUrl = "", long AssetSize = 0, string AssetDigest = "",
    string IntranetShare = "");

public enum UpdateSource
{
    Intranet,
    Server,
    GitHub,
}

public sealed record UpdateSourceCandidate(UpdateSource Source, string Location);

public sealed record UpdateProgress(long Received, long Total);

public static class UpdateFeedDefaults
{
    public const string RepoUrl = "https://github.com/bobvan9/Bk3D";
    public const string ReleasesUrl = RepoUrl + "/releases";
    public const string LatestReleaseApi = "https://api.github.com/repos/bobvan9/Bk3D/releases/latest";
    // Company-reachable mirror of the GitHub release feed (same JSON shape); tried first.
    public const string MirrorBase = "https://app.bkerp.cn/bk3d/";
    public const string MirrorReleaseApi = MirrorBase + "latest.json";
    public const string ApiOverrideEnv = "BK3D_UPDATE_API";
}

/// <summary>Naming and data locations of the dedicated Bk3D update service.</summary>
public static class UpdateServiceDefaults
{
    public const string ServiceName = "BK3DUpdateService";
    public const string ServiceDisplayName = "Bk3D Update Service";
    public const string ServiceDescription = "Bk3D background update service that checks for and installs newer Bk3D releases silently.";
    public const string PipeName = "Bk3D.UpdateService";
    public const string RegistryKeyPath = @"Software\Bk3D";
    public const string RegistryVersionValue = "UpdateEngineVersion";
    public const string DataEnvVar = "BK3D_UPDATE_DATA";

    /// <summary>%ProgramData%\Bk3D\Update, overridable with BK3D_UPDATE_DATA.</summary>
    public static string UpdateDataRoot()
    {
        string? overridden = Environment.GetEnvironmentVariable(DataEnvVar);
        return overridden is { Length: > 0 }
            ? overridden
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Bk3D", "Update");
    }

    public static string UpdateLogsDir => Path.Combine(UpdateDataRoot(), "logs");
}
