using AturArchive.Core.Enums;
using AturArchive.Core.Exceptions;

namespace AturArchive.Infrastructure.Services;

/// <summary>Translates low level failures into <see cref="ArchiveException"/> with actionable, password-free messages.</summary>
public static class ErrorMapper
{
    public static bool IsDiskFull(IOException ex)
    {
        var code = ex.HResult & 0xFFFF;
        return code is 0x70 or 0x27 || ex.Message.Contains("No space left", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("not enough space", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsSharingViolation(IOException ex)
    {
        var code = ex.HResult & 0xFFFF;
        return code is 0x20 or 0x21 || ex.Message.Contains("being used by another process", StringComparison.OrdinalIgnoreCase);
    }

    public static ArchiveException Map(Exception ex, ArchiveErrorKind fallback = ArchiveErrorKind.Unknown)
    {
        switch (ex)
        {
            case ArchiveException ae: return ae;
            case OperationCanceledException: return new ArchiveException(ArchiveErrorKind.Cancelled, "The operation was cancelled.", ex);
            case UnauthorizedAccessException: return new ArchiveException(ArchiveErrorKind.AccessDenied, "Access was denied. Check the folder permissions or choose another location.", ex);
            case PathTooLongException: return new ArchiveException(ArchiveErrorKind.InvalidDestination, "A resulting path is too long for Windows. Choose a shorter destination folder.", ex);
            case DirectoryNotFoundException: return new ArchiveException(ArchiveErrorKind.InvalidDestination, "The folder does not exist or is not reachable.", ex);
            case FileNotFoundException: return new ArchiveException(ArchiveErrorKind.InvalidArchive, "The file could not be found. It may have been moved or deleted.", ex);
            case IOException io when IsDiskFull(io): return new ArchiveException(ArchiveErrorKind.DiskFull, "There is not enough free disk space for this operation.", ex);
            case IOException io when IsSharingViolation(io): return new ArchiveException(ArchiveErrorKind.AccessDenied, "The file is locked by another program. Close it and try again.", ex);
            case IOException io when io.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase): return new ArchiveException(ArchiveErrorKind.FileExists, "The file already exists.", ex);
            case InvalidDataException: return new ArchiveException(ArchiveErrorKind.Corrupted, "The archive appears to be corrupted or is not a valid archive.", ex);
            case NotSupportedException: return new ArchiveException(ArchiveErrorKind.UnsupportedFormat, "This archive format or compression method is not supported by the selected engine.", ex);
            default:
                var kind = fallback == ArchiveErrorKind.Unknown ? ArchiveErrorKind.ExtractionFailed : fallback;
                return new ArchiveException(kind, ex.Message, ex);
        }
    }

    /// <summary>User-facing title for a given error kind.</summary>
    public static string Title(ArchiveErrorKind kind) => kind switch
    {
        ArchiveErrorKind.UnsupportedFormat => "Unsupported archive format",
        ArchiveErrorKind.InvalidArchive => "Invalid archive",
        ArchiveErrorKind.Corrupted => "Corrupted archive",
        ArchiveErrorKind.PasswordRequired => "Password required",
        ArchiveErrorKind.WrongPassword => "Incorrect password",
        ArchiveErrorKind.MissingVolume => "Missing archive volume",
        ArchiveErrorKind.AccessDenied => "Insufficient permissions",
        ArchiveErrorKind.DiskFull => "Disk full",
        ArchiveErrorKind.FileExists => "File already exists",
        ArchiveErrorKind.InvalidDestination => "Invalid destination",
        ArchiveErrorKind.ExtractionFailed => "Extraction failed",
        ArchiveErrorKind.CompressionFailed => "Compression failed",
        ArchiveErrorKind.SecurityViolation => "Blocked for your safety",
        ArchiveErrorKind.LimitExceeded => "Safety limit exceeded",
        ArchiveErrorKind.EngineUnavailable => "Archive engine unavailable",
        ArchiveErrorKind.UnsupportedOperation => "Operation not supported",
        ArchiveErrorKind.Cancelled => "Cancelled",
        _ => "Unexpected error"
    };
}
