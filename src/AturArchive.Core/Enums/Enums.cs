namespace AturArchive.Core.Enums;

public enum ArchiveFormat
{
    Unknown, Zip, Rar, Rar5, SevenZip, Tar, GZip, BZip2, XZ, Cab, Iso, TarGz, TarBz2, TarXz
}

public enum CompressionLevel { Store, Fastest, Fast, Normal, Maximum, Ultra }

public enum CompressionMethod { Default, Deflate, BZip2, LZMA, LZMA2, PPMd }

public enum OverwriteMode { Ask, Always, Skip, Rename, OnlyIfNewer }

public enum SymlinkPolicy { Skip, Reject }

public enum ThemeMode { Light, Dark, System }

public enum ListDensity { Comfortable, Compact }

public enum EnginePreference { Auto, SharpCompress, SevenZip }

public enum LogLevelSetting { Debug, Information, Warning, Error }

public enum ConflictDecision { Overwrite, Skip, Rename, OverwriteAll, SkipAll, RenameAll, Cancel }

public enum TestStatus { Verified, PartiallyVerified, Failed, Cancelled }

public enum ModifyOperation { Add, Delete, Rename }

public enum ArchiveErrorKind
{
    UnsupportedFormat, InvalidArchive, Corrupted, PasswordRequired, WrongPassword, MissingVolume,
    AccessDenied, DiskFull, FileExists, InvalidDestination, ExtractionFailed, CompressionFailed,
    SecurityViolation, LimitExceeded, EngineUnavailable, UnsupportedOperation, Cancelled, Unknown
}

public enum PreviewKind { None, Text, Image, TooLarge, Error }
