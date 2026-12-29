namespace AturArchive.Infrastructure.ArchiveEngines;

/// <summary>Finds the bundled (or user configured) 7-Zip console executable. 7-Zip is never required to be installed.</summary>
public static class SevenZipLocator
{
    public static string? Find(string? customPath)
    {
        var candidates = new List<string?> { customPath, Environment.GetEnvironmentVariable("ATUR_7Z_PATH") };
        var baseDir = AppContext.BaseDirectory;
        if (OperatingSystem.IsWindows())
        {
            candidates.Add(Path.Combine(baseDir, "tools", "7z.exe"));
            candidates.Add(Path.Combine(baseDir, "7z.exe"));
        }
        else
        {
            foreach (var n in new[] { "7zz", "7z", "7za" }) candidates.Add(Path.Combine(baseDir, "tools", n));
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                foreach (var n in new[] { "7zz", "7z" }) candidates.Add(Path.Combine(dir, n));
        }
        return candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c) && File.Exists(c));
    }
}
