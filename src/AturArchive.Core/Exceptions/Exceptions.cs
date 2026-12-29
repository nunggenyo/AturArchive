using AturArchive.Core.Enums;

namespace AturArchive.Core.Exceptions;

/// <summary>Base exception for all archive related failures. Messages must never contain passwords.</summary>
public class ArchiveException : Exception
{
    public ArchiveErrorKind Kind { get; }
    /// <summary>True when a safe "rebuild into a new archive" workflow can be offered to the user.</summary>
    public bool SuggestRebuild { get; init; }
    public ArchiveException(ArchiveErrorKind kind, string message, Exception? inner = null) : base(message, inner) => Kind = kind;
}

public sealed class PasswordRequiredException(string message = "This archive is password protected.")
    : ArchiveException(ArchiveErrorKind.PasswordRequired, message);

public sealed class WrongPasswordException(string message = "The password is incorrect.")
    : ArchiveException(ArchiveErrorKind.WrongPassword, message);

public sealed class MissingVolumeException(string message, IReadOnlyList<string>? missing = null)
    : ArchiveException(ArchiveErrorKind.MissingVolume, message)
{
    public IReadOnlyList<string> MissingVolumes { get; } = missing ?? Array.Empty<string>();
}

public sealed class PathSecurityException(string message, string entryPath)
    : ArchiveException(ArchiveErrorKind.SecurityViolation, message)
{
    public string EntryPath { get; } = entryPath;
}

public sealed class LimitExceededException(string message)
    : ArchiveException(ArchiveErrorKind.LimitExceeded, message);

public sealed class UnsupportedFormatException(string message, ArchiveFormat format = ArchiveFormat.Unknown)
    : ArchiveException(ArchiveErrorKind.UnsupportedFormat, message)
{
    public ArchiveFormat Format { get; } = format;
}
