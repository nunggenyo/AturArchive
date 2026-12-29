using AturArchive.Core.Enums;

namespace AturArchive.Core.Models;

public sealed record ArchiveEntry
{
    /// <summary>Normalized path using '/' separators without leading/trailing separators.</summary>
    public required string Path { get; init; }
    public bool IsDirectory { get; init; }
    public long Size { get; init; }
    public long? PackedSize { get; init; }
    public DateTime? Modified { get; init; }
    public bool IsEncrypted { get; init; }
    public long? Crc { get; init; }
    public bool IsSymbolicLink { get; init; }
    public string? LinkTarget { get; init; }
    public string? Method { get; init; }

    public string Name { get { var i = Path.LastIndexOf('/'); return i < 0 ? Path : Path[(i + 1)..]; } }
    public string ParentPath { get { var i = Path.LastIndexOf('/'); return i < 0 ? "" : Path[..i]; } }
}

public sealed class ArchiveInfo
{
    public required string FilePath { get; init; }
    public ArchiveFormat Format { get; init; }
    public string FormatDetail { get; init; } = "";
    public IReadOnlyList<ArchiveEntry> Entries { get; init; } = Array.Empty<ArchiveEntry>();
    public bool HasEncryptedEntries => Entries.Any(e => e.IsEncrypted);
    public bool HeadersEncrypted { get; init; }
    public bool IsSolid { get; init; }
    public bool IsMultiVolume { get; init; }
    public IReadOnlyList<string> VolumePaths { get; init; } = Array.Empty<string>();
    public string EngineName { get; init; } = "";
    public string? Comment { get; init; }
    public long ArchiveFileSize { get; init; }
    public DateTime? ArchiveModified { get; init; }
    public long TotalUncompressedSize => Entries.Where(e => !e.IsDirectory).Sum(e => e.Size);
    public int FileCount => Entries.Count(e => !e.IsDirectory);
    public int ExplicitFolderCount => Entries.Count(e => e.IsDirectory);
    /// <summary>The password that successfully opened this archive (kept only in memory, never persisted).</summary>
    public string Name => System.IO.Path.GetFileName(FilePath);
}

public sealed class OperationProgress
{
    public string? CurrentEntry { get; init; }
    public int FilesProcessed { get; init; }
    public int TotalFiles { get; init; }
    public long BytesProcessed { get; init; }
    public long TotalBytes { get; init; }
    public long CurrentFileBytes { get; init; }
    public long CurrentFileSize { get; init; }
    public TimeSpan Elapsed { get; init; }
    public TimeSpan? Remaining { get; init; }
    public bool IsIndeterminate { get; init; }
    public string? Message { get; init; }
    public double OverallFraction => TotalBytes > 0 ? Math.Clamp((double)BytesProcessed / TotalBytes, 0, 1)
        : TotalFiles > 0 ? Math.Clamp((double)FilesProcessed / TotalFiles, 0, 1) : 0;
    public double CurrentFraction => CurrentFileSize > 0 ? Math.Clamp((double)CurrentFileBytes / CurrentFileSize, 0, 1) : 0;
    public long RemainingBytes => Math.Max(0, TotalBytes - BytesProcessed);
}

public sealed class OperationFailure
{
    public required string EntryPath { get; init; }
    public required string Message { get; init; }
}

public sealed class ExtractResult
{
    public int ExtractedFiles { get; set; }
    public int SkippedFiles { get; set; }
    public int FolderCount { get; set; }
    public long BytesWritten { get; set; }
    public TimeSpan Duration { get; set; }
    public string DestinationRoot { get; set; } = "";
    public List<string> Warnings { get; } = new();
    public List<OperationFailure> Failures { get; } = new();
    public bool WasCancelled { get; set; }
    public bool Success => Failures.Count == 0 && !WasCancelled;
}

public sealed class TestReport
{
    public int TotalEntries { get; set; }
    public int Passed { get; set; }
    public int Failed { get; set; }
    public int NotVerifiable { get; set; }
    public bool Cancelled { get; set; }
    public TimeSpan Duration { get; set; }
    public string EngineName { get; set; } = "";
    public List<OperationFailure> Errors { get; } = new();
    public List<OperationFailure> Unverified { get; } = new();
    public List<string> Notes { get; } = new();
    public TestStatus Status => Cancelled ? TestStatus.Cancelled
        : Failed > 0 ? TestStatus.Failed
        : NotVerifiable > 0 || Passed < TotalEntries ? TestStatus.PartiallyVerified
        : TestStatus.Verified;
}

public sealed class ModifyResult
{
    public int Affected { get; set; }
    public string EngineName { get; set; } = "";
}

public sealed class PreviewResult
{
    public PreviewKind Kind { get; init; }
    public string? Text { get; init; }
    public byte[]? ImageBytes { get; init; }
    public string? Message { get; init; }
    public long Size { get; init; }
    public string Extension { get; init; } = "";
    public bool Truncated { get; init; }
}
