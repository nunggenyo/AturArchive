using AturArchive.Core.Enums;
using AturArchive.Core.Exceptions;
using AturArchive.Core.Interfaces;
using AturArchive.Core.Models;

namespace AturArchive.Infrastructure.Services;

/// <summary>
/// Writes extracted data to disk with overwrite policies, streaming copy, atomic finalisation and runtime
/// size enforcement (declared sizes in the archive are not trusted).
/// </summary>
public sealed class ExtractionWriter
{
    private readonly ExtractOptions _options;
    private readonly ExtractResult _result;
    private readonly ProgressTracker _progress;
    private readonly IArchiveSecurityService _security;
    private readonly string _root;
    private ConflictDecision? _sticky;
    private long _totalWritten;

    public ExtractionWriter(string root, ExtractOptions options, ExtractResult result, ProgressTracker progress, IArchiveSecurityService security)
    {
        _root = root; _options = options; _result = result; _progress = progress; _security = security;
    }

    public void CreateDirectory(ExtractItem item)
    {
        _security.EnsureNoReparsePointsInPath(_root, item.DestinationPath);
        Directory.CreateDirectory(item.DestinationPath);
        _result.FolderCount++;
    }

    /// <summary>Returns true when the file was written, false when skipped or failed (failure is recorded).</summary>
    public async Task<bool> WriteFileAsync(ExtractItem item, Func<Stream> openSource, CancellationToken ct)
    {
        var entry = item.Entry;
        _progress.StartFile(entry.Path, entry.Size);
        string target = item.DestinationPath;
        string? temp = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            _security.EnsureNoReparsePointsInPath(_root, target);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);

            if (Directory.Exists(target))
                throw new ArchiveException(ArchiveErrorKind.FileExists, $"A folder with the same name already exists: {Path.GetFileName(target)}");

            if (File.Exists(target))
            {
                var decision = await DecideAsync(target, entry).ConfigureAwait(false);
                switch (decision)
                {
                    case ConflictDecision.Cancel: throw new OperationCanceledException(ct);
                    case ConflictDecision.Skip: case ConflictDecision.SkipAll:
                        _result.SkippedFiles++; _progress.AddBytes(Math.Max(0, entry.Size)); _progress.FinishFile(); return false;
                    case ConflictDecision.Rename: case ConflictDecision.RenameAll:
                        target = UniqueName(target); break;
                }
            }

            temp = target + ".atur-" + Guid.NewGuid().ToString("N")[..8] + ".part";
            long written = 0;
            using (var src = openSource())
            await using (var dst = new FileStream(temp, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                BufferSize = _options.BufferSize, Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
                PreallocationSize = entry.Size > 0 && entry.Size < 1L << 40 ? entry.Size : 0
            }))
            {
                var buffer = new byte[Math.Max(4096, _options.BufferSize)];
                int read;
                while ((read = await src.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
                {
                    written += read; _totalWritten += read;
                    if (written > _options.Limits.MaxSingleFileBytes)
                        throw new LimitExceededException($"\"{entry.Path}\" exceeded the single-file limit while extracting (declared size was not trustworthy).");
                    if (_totalWritten > _options.Limits.MaxTotalBytes)
                        throw new LimitExceededException("Extraction stopped because the configured total size limit was exceeded.");
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    _progress.AddBytes(read);
                }
                await dst.FlushAsync(ct).ConfigureAwait(false);
            }
            File.Move(temp, target, true);
            temp = null;
            if (entry.Modified is { } m && m.Year > 1980)
            {
                try { File.SetLastWriteTime(target, m); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException) { /* timestamp is best effort */ }
            }
            _result.ExtractedFiles++; _result.BytesWritten += written;
            _progress.FinishFile();
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not LimitExceededException and not PathSecurityException)
        {
            var mapped = ErrorMapper.Map(ex, ArchiveErrorKind.ExtractionFailed);
            if (mapped.Kind is ArchiveErrorKind.DiskFull or ArchiveErrorKind.WrongPassword or ArchiveErrorKind.PasswordRequired or ArchiveErrorKind.MissingVolume)
                throw mapped;
            // Locked files, permission problems or per-entry corruption: record and continue with the rest.
            _result.Failures.Add(new OperationFailure { EntryPath = entry.Path, Message = mapped.Message });
            _progress.FinishFile();
            return false;
        }
        finally
        {
            if (temp != null) { try { File.Delete(temp); } catch (IOException) { /* leftover partial file is hidden by .part suffix */ } }
        }
    }

    /// <summary>Moves an already extracted staging file into its final place applying the same overwrite rules.</summary>
    public async Task<bool> MoveFileAsync(ExtractItem item, string stagedFile, CancellationToken ct)
    {
        var entry = item.Entry;
        var target = item.DestinationPath;
        try
        {
            ct.ThrowIfCancellationRequested();
            _security.EnsureNoReparsePointsInPath(_root, target);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (new FileInfo(stagedFile).Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                _result.Warnings.Add($"\"{entry.Path}\" turned out to be a link and was not extracted."); _result.SkippedFiles++; return false;
            }
            if (Directory.Exists(target))
                throw new ArchiveException(ArchiveErrorKind.FileExists, $"A folder with the same name already exists: {Path.GetFileName(target)}");
            if (File.Exists(target))
            {
                var decision = await DecideAsync(target, entry).ConfigureAwait(false);
                switch (decision)
                {
                    case ConflictDecision.Cancel: throw new OperationCanceledException(ct);
                    case ConflictDecision.Skip: case ConflictDecision.SkipAll: _result.SkippedFiles++; return false;
                    case ConflictDecision.Rename: case ConflictDecision.RenameAll: target = UniqueName(target); break;
                }
            }
            var size = new FileInfo(stagedFile).Length;
            _totalWritten += size;
            if (size > _options.Limits.MaxSingleFileBytes || _totalWritten > _options.Limits.MaxTotalBytes)
                throw new LimitExceededException("Extraction stopped because a configured size limit was exceeded.");
            File.Move(stagedFile, target, true);
            if (entry.Modified is { } m && m.Year > 1980)
            {
                try { File.SetLastWriteTime(target, m); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException) { /* best effort */ }
            }
            _result.ExtractedFiles++; _result.BytesWritten += size;
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not LimitExceededException and not PathSecurityException)
        {
            var mapped = ErrorMapper.Map(ex, ArchiveErrorKind.ExtractionFailed);
            if (mapped.Kind == ArchiveErrorKind.DiskFull) throw mapped;
            _result.Failures.Add(new OperationFailure { EntryPath = entry.Path, Message = mapped.Message });
            return false;
        }
    }

    private async Task<ConflictDecision> DecideAsync(string target, ArchiveEntry entry)
    {
        var existing = new FileInfo(target);
        switch (_options.Overwrite)
        {
            case OverwriteMode.Always: return ConflictDecision.Overwrite;
            case OverwriteMode.Skip: return ConflictDecision.Skip;
            case OverwriteMode.Rename: return ConflictDecision.Rename;
            case OverwriteMode.OnlyIfNewer:
                return entry.Modified is { } m && m > existing.LastWriteTime.AddSeconds(2) ? ConflictDecision.Overwrite : ConflictDecision.Skip;
        }
        if (_sticky is { } s) return s switch { ConflictDecision.OverwriteAll => ConflictDecision.Overwrite, ConflictDecision.SkipAll => ConflictDecision.Skip, _ => ConflictDecision.Rename };
        if (_options.ConflictResolver is null)
        {
            _result.Warnings.Add($"\"{entry.Path}\" already exists and no conflict handler was provided; it was skipped.");
            return ConflictDecision.Skip;
        }
        var d = await _options.ConflictResolver(new ConflictInfo
        {
            ExistingPath = target, ExistingSize = existing.Length, ExistingModified = existing.LastWriteTime,
            IncomingSize = entry.Size, IncomingModified = entry.Modified
        }).ConfigureAwait(false);
        if (d is ConflictDecision.OverwriteAll or ConflictDecision.SkipAll or ConflictDecision.RenameAll) _sticky = d;
        return d switch { ConflictDecision.OverwriteAll => ConflictDecision.Overwrite, ConflictDecision.SkipAll => ConflictDecision.Skip, ConflictDecision.RenameAll => ConflictDecision.Rename, _ => d };
    }

    public static string UniqueName(string path)
    {
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 1; i < 10000; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
        throw new ArchiveException(ArchiveErrorKind.FileExists, "Could not find a free file name.");
    }
}
