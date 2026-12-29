using AturArchive.Core.Abstractions;
using AturArchive.Core.Enums;

namespace AturArchive.Core.Models;

public sealed class ConflictInfo
{
    public required string ExistingPath { get; init; }
    public long ExistingSize { get; init; }
    public DateTime ExistingModified { get; init; }
    public long IncomingSize { get; init; }
    public DateTime? IncomingModified { get; init; }
}

public delegate Task<ConflictDecision> ConflictResolver(ConflictInfo info);

public sealed class SecurityLimits
{
    public long MaxTotalBytes { get; set; } = 50L * 1024 * 1024 * 1024;
    public long WarnTotalBytes { get; set; } = 4L * 1024 * 1024 * 1024;
    public long MaxSingleFileBytes { get; set; } = 50L * 1024 * 1024 * 1024;
    public int MaxFileCount { get; set; } = 200_000;
    public double MaxCompressionRatio { get; set; } = 2000;
    public long RatioCheckMinBytes { get; set; } = 256L * 1024 * 1024;
    public int MaxPathLength { get; set; } = 259;
    public int MaxNestingDepth { get; set; } = 64;
    public SymlinkPolicy Symlinks { get; set; } = SymlinkPolicy.Skip;
}

public sealed class ExtractOptions
{
    public bool PreserveStructure { get; set; } = true;
    public OverwriteMode Overwrite { get; set; } = OverwriteMode.Ask;
    public ConflictResolver? ConflictResolver { get; set; }
    public SecurityLimits Limits { get; set; } = new();
    public int BufferSize { get; set; } = 81920;
    /// <summary>Folder path (inside the archive) that is removed from the beginning of extracted paths.</summary>
    public string? StripPrefix { get; set; }
    /// <summary>User explicitly accepted a large-size warning.</summary>
    public bool AcceptSizeWarning { get; set; }
}

public sealed class ExtractRequest
{
    public required string ArchivePath { get; init; }
    public required string DestinationRoot { get; init; }
    public IReadOnlyList<string>? SelectedPaths { get; init; }
    public ExtractOptions Options { get; init; } = new();
    public ArchivePassword? Password { get; init; }
}

/// <summary>A fully validated extraction item produced by the security-checked planner.</summary>
public sealed record ExtractItem(ArchiveEntry Entry, string DestinationPath);

public sealed class CreateRequest
{
    public required string OutputPath { get; init; }
    public required ArchiveFormat Format { get; init; }
    public required IReadOnlyList<string> Sources { get; init; }
    public CompressionLevel Level { get; init; } = CompressionLevel.Normal;
    public CompressionMethod Method { get; init; } = CompressionMethod.Default;
    public ArchivePassword? Password { get; init; }
    public bool EncryptFileNames { get; init; }
    public long SplitSizeBytes { get; init; }
    public bool PreserveFolderStructure { get; init; } = true;
    public IReadOnlyList<string> ExcludedExtensions { get; init; } = Array.Empty<string>();
    public bool ExcludeHidden { get; init; }
    public bool OverwriteExisting { get; init; }
    public int ThreadCount { get; init; }
    public int BufferSize { get; init; } = 81920;
}

/// <summary>A file selected for compression and the name it receives inside the archive.</summary>
public sealed record SourceFile(string FullPath, string EntryName, long Size, DateTime ModifiedUtc, bool IsDirectory = false);

public sealed class ModifyRequest
{
    public required string ArchivePath { get; init; }
    public required ModifyOperation Operation { get; init; }
    public ArchivePassword? Password { get; init; }
    public IReadOnlyList<string> Sources { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> EntryPaths { get; init; } = Array.Empty<string>();
    /// <summary>For Add: folder inside the archive that receives the new items.</summary>
    public string TargetFolder { get; init; } = "";
    public string? NewName { get; init; }
    public CompressionLevel Level { get; init; } = CompressionLevel.Normal;
}

public sealed class SecurityAssessment
{
    public List<string> Violations { get; } = new();
    public List<string> Warnings { get; } = new();
    public long TotalBytes { get; set; }
    public int FileCount { get; set; }
    public int SkippedLinks { get; set; }
    public int NestedArchives { get; set; }
    public bool IsAllowed => Violations.Count == 0;
    public bool RequiresConfirmation => Warnings.Count > 0;
}

public sealed class CreateCapabilities
{
    public IReadOnlyList<CompressionLevel> Levels { get; init; } = Array.Empty<CompressionLevel>();
    public IReadOnlyList<CompressionMethod> Methods { get; init; } = Array.Empty<CompressionMethod>();
    public bool SupportsPassword { get; init; }
    public bool SupportsFileNameEncryption { get; init; }
    public bool SupportsSplit { get; init; }
    public bool SupportsFlatten { get; init; }
    public bool SingleFileOnly { get; init; }
    public bool IsAvailable { get; init; }
    public string? EncryptionNote { get; init; }
    public string? UnavailableReason { get; init; }
}

public sealed class RecentArchive
{
    public string Path { get; set; } = "";
    public DateTime LastOpened { get; set; }
    public string Format { get; set; } = "";
}
