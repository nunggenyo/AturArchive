using AturArchive.Core.Models;

namespace AturArchive.Infrastructure.Services;

public static class SettingsMappings
{
    public static SecurityLimits ToLimits(this AppSettings s) => new()
    {
        MaxTotalBytes = s.MaxExtractionSizeMb * 1024L * 1024L,
        MaxFileCount = s.MaxFileCount,
        Symlinks = s.SymlinkHandling,
        MaxSingleFileBytes = Math.Max(s.MaxExtractionSizeMb * 1024L * 1024L, 1L << 20),
        WarnTotalBytes = Math.Min(4L * 1024 * 1024 * 1024, Math.Max(1L << 20, s.MaxExtractionSizeMb * 1024L * 1024L / 2))
    };

    public static ExtractOptions ToExtractOptions(this AppSettings s) => new()
    {
        Limits = s.ToLimits(),
        Overwrite = s.DefaultOverwrite,
        PreserveStructure = s.PreserveFolderStructure,
        BufferSize = Math.Clamp(s.BufferSizeKb, 4, 16384) * 1024
    };
}
