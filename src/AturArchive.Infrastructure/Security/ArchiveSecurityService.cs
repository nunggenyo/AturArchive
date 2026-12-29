using AturArchive.Core.Enums;
using AturArchive.Core.Exceptions;
using AturArchive.Core.Interfaces;
using AturArchive.Core.Models;

namespace AturArchive.Infrastructure.Security;

/// <summary>
/// Central defence against ZIP-Slip, path traversal, absolute paths, invalid Windows names, symbolic links
/// and decompression bombs. Archive metadata is never trusted: every entry path is validated and canonicalized.
/// The rules are intentionally Windows-strict on every OS so archives extracted on any host stay portable.
/// </summary>
public sealed class ArchiveSecurityService : IArchiveSecurityService
{
    private static readonly string[] ReservedNames =
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1","COM2","COM3","COM4","COM5","COM6","COM7","COM8","COM9",
        "LPT1","LPT2","LPT3","LPT4","LPT5","LPT6","LPT7","LPT8","LPT9"
    };
    private static readonly char[] InvalidNameChars = { '<', '>', ':', '"', '|', '?', '*' };
    private static readonly string[] NestedArchiveExtensions = { ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".cab", ".iso", ".tgz" };

    public string NormalizeEntryPath(string raw)
    {
        var p = raw.Replace('\\', '/');
        var parts = p.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(s => s != ".");
        return string.Join('/', parts);
    }

    public bool IsSafeEntryPath(string entryPath, out string reason)
    {
        try { ValidateEntryPath(entryPath, new SecurityLimits()); reason = ""; return true; }
        catch (PathSecurityException ex) { reason = ex.Message; return false; }
    }

    public void ValidateEntryPath(string entryPath, SecurityLimits limits)
    {
        if (entryPath is null) throw new PathSecurityException("Entry has no path.", "");
        if (entryPath.Contains('\0')) throw new PathSecurityException("Entry path contains a NUL character.", entryPath);
        if (entryPath.StartsWith('/') || entryPath.StartsWith('\\'))
            throw new PathSecurityException("Entry path is absolute or a UNC path.", entryPath);
        if (entryPath.Length >= 2 && entryPath[1] == ':' && char.IsLetter(entryPath[0]))
            throw new PathSecurityException("Entry path contains a drive letter.", entryPath);

        var segments = entryPath.Replace('\\', '/').Split('/');
        var depth = 0;
        foreach (var raw in segments)
        {
            if (raw.Length == 0 || raw == ".") continue;
            if (raw == "..") throw new PathSecurityException("Entry path attempts directory traversal ('..').", entryPath);
            depth++;
            ValidateSegment(raw, entryPath);
        }
        if (depth > limits.MaxNestingDepth)
            throw new PathSecurityException($"Entry path is nested deeper than {limits.MaxNestingDepth} levels.", entryPath);
    }

    private static void ValidateSegment(string segment, string entryPath)
    {
        if (segment.Length > 255) throw new PathSecurityException("A path component is longer than 255 characters.", entryPath);
        foreach (var c in segment)
        {
            if (c < 32 || Array.IndexOf(InvalidNameChars, c) >= 0)
                throw new PathSecurityException($"Entry name contains the invalid character '{(c < 32 ? "control" : c.ToString())}' (alternate data streams and wildcards are rejected).", entryPath);
        }
        if (segment.EndsWith(' ') || segment.EndsWith('.'))
            throw new PathSecurityException("Entry name ends with a space or dot, which Windows would silently rewrite.", entryPath);
        var stem = segment.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        if (ReservedNames.Contains(stem))
            throw new PathSecurityException($"'{segment}' is a reserved Windows device name.", entryPath);
    }

    public string ResolveDestination(string entryPath, string destinationRoot, SecurityLimits limits)
    {
        ValidateEntryPath(entryPath, limits);
        var normalized = NormalizeEntryPath(entryPath);
        if (normalized.Length == 0) throw new PathSecurityException("Entry path is empty.", entryPath);

        var root = Path.GetFullPath(destinationRoot);
        var rootWithSep = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));

        if (!full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            throw new PathSecurityException("Entry would be extracted outside of the destination folder.", entryPath);
        if (full.Length > limits.MaxPathLength)
            throw new PathSecurityException($"Resulting path is longer than {limits.MaxPathLength} characters.", entryPath);
        return full;
    }

    public void EnsureNoReparsePointsInPath(string destinationRoot, string fullPath)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationRoot));
        var current = Path.GetDirectoryName(Path.GetFullPath(fullPath));
        while (current != null && current.Length > root.Length && current.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.Exists(current) && new DirectoryInfo(current).Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new PathSecurityException("Destination contains a symbolic link or junction that could redirect extraction.", fullPath);
            current = Path.GetDirectoryName(current);
        }
        if (File.Exists(fullPath) && new FileInfo(fullPath).Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new PathSecurityException("An existing symbolic link would be overwritten.", fullPath);
    }

    public SecurityAssessment Assess(ArchiveInfo archive, IReadOnlyList<ArchiveEntry> selected, SecurityLimits limits)
    {
        var result = new SecurityAssessment();
        long total = 0;
        var files = 0;
        long packedKnown = 0;
        var allPackedKnown = true;

        foreach (var e in selected)
        {
            try { ValidateEntryPath(e.Path, limits); }
            catch (PathSecurityException ex) { result.Violations.Add($"Unsafe entry \"{Truncate(e.Path)}\": {ex.Message}"); continue; }

            if (e.IsSymbolicLink)
            {
                if (limits.Symlinks == SymlinkPolicy.Reject)
                    result.Violations.Add($"Archive contains a symbolic link (\"{Truncate(e.Path)}\") and symbolic links are set to be rejected.");
                else result.SkippedLinks++;
                continue;
            }
            if (e.IsDirectory) continue;
            files++;
            total += Math.Max(0, e.Size);
            if (e.Size > limits.MaxSingleFileBytes)
                result.Violations.Add($"\"{Truncate(e.Path)}\" declares {FormatSize(e.Size)}, above the single-file limit of {FormatSize(limits.MaxSingleFileBytes)}.");
            if (e.PackedSize is > 0) packedKnown += e.PackedSize.Value; else allPackedKnown = false;
            if (e.PackedSize is > 0 && e.Size >= limits.RatioCheckMinBytes && (double)e.Size / e.PackedSize.Value > limits.MaxCompressionRatio)
                result.Violations.Add($"\"{Truncate(e.Path)}\" has a compression ratio above {limits.MaxCompressionRatio:0}:1 (possible archive bomb).");
            if (NestedArchiveExtensions.Contains(Path.GetExtension(e.Path).ToLowerInvariant())) result.NestedArchives++;
        }

        result.FileCount = files;
        result.TotalBytes = total;

        if (files > limits.MaxFileCount)
            result.Violations.Add($"Archive contains {files:N0} files; the configured limit is {limits.MaxFileCount:N0}.");
        if (total > limits.MaxTotalBytes)
            result.Violations.Add($"Archive would expand to {FormatSize(total)}; the configured limit is {FormatSize(limits.MaxTotalBytes)}.");
        else if (total > limits.WarnTotalBytes)
            result.Warnings.Add($"The archive expands to {FormatSize(total)}. Make sure there is enough disk space.");

        if (!allPackedKnown && archive.ArchiveFileSize > 0 && total >= limits.RatioCheckMinBytes
            && (double)total / archive.ArchiveFileSize > limits.MaxCompressionRatio)
            result.Violations.Add($"Overall compression ratio is above {limits.MaxCompressionRatio:0}:1 (possible archive bomb).");

        if (result.SkippedLinks > 0)
            result.Warnings.Add($"{result.SkippedLinks} symbolic link(s) will be skipped for safety.");
        if (result.NestedArchives > 0)
            result.Warnings.Add($"{result.NestedArchives} nested archive(s) will be extracted as plain files. They are never extracted recursively.");
        return result;
    }

    private static string Truncate(string s) => s.Length <= 90 ? s : s[..45] + "…" + s[^40..];

    public static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = bytes; var i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{v:0} {units[i]}" : $"{v:0.##} {units[i]}";
    }
}
