namespace AturArchive.Infrastructure.Storage;

/// <summary>Central place for all per-user storage locations. A custom root can be injected for tests.</summary>
public sealed class AppPaths
{
    public string DataRoot { get; }
    public string SettingsFile => Path.Combine(DataRoot, "settings.json");
    public string RecentFile => Path.Combine(DataRoot, "recent.json");
    public string LogDirectory => Path.Combine(DataRoot, "logs");
    public string TempRoot { get; }

    public AppPaths(string? root = null, string? tempRoot = null)
    {
        DataRoot = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AturArchive");
        TempRoot = tempRoot ?? Path.Combine(Path.GetTempPath(), "AturArchive");
        Directory.CreateDirectory(DataRoot);
    }

    public string NewTempDirectory(string prefix = "w")
    {
        var dir = Path.Combine(TempRoot, prefix + "-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Removes stale temp folders (older than a day) left by crashed sessions.</summary>
    public void CleanupStaleTemp()
    {
        try
        {
            if (!Directory.Exists(TempRoot)) return;
            foreach (var d in Directory.EnumerateDirectories(TempRoot))
                if (Directory.GetCreationTimeUtc(d) < DateTime.UtcNow.AddDays(-1))
                    try { Directory.Delete(d, true); } catch { /* best effort cleanup of temp data */ }
        }
        catch { /* temp cleanup must never block startup */ }
    }
}
