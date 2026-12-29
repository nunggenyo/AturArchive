using System.IO.Compression;
using AturArchive.Core.Abstractions;
using AturArchive.Core.Enums;
using AturArchive.Core.Exceptions;
using AturArchive.Core.Interfaces;
using AturArchive.Core.Models;
using AturArchive.Infrastructure.Services;
using Serilog;
using SharpCompress.Archives;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Common.Options;
using SharpCompress.Readers;
using SharpCompress.Writers;
using SharpCompress.Writers.SevenZip;
using SharpCompress.Writers.Tar;
using SharpCompress.Writers.Zip;
using ArchiveException = AturArchive.Core.Exceptions.ArchiveException;
using SCCompressionType = SharpCompress.Common.CompressionType;
using AppCompressionLevel = AturArchive.Core.Enums.CompressionLevel;

namespace AturArchive.Infrastructure.ArchiveEngines;

/// <summary>Managed, dependency-free engine built on SharpCompress. Streams everything and never loads whole files in memory.</summary>
public sealed class SharpCompressEngine : IArchiveEngine
{
    private static readonly HashSet<ArchiveFormat> Readable = new()
    {
        ArchiveFormat.Zip, ArchiveFormat.Rar, ArchiveFormat.Rar5, ArchiveFormat.SevenZip, ArchiveFormat.Tar,
        ArchiveFormat.GZip, ArchiveFormat.BZip2, ArchiveFormat.XZ, ArchiveFormat.TarGz, ArchiveFormat.TarBz2, ArchiveFormat.TarXz
    };
    private static readonly HashSet<ArchiveFormat> Creatable = new()
    {
        ArchiveFormat.Zip, ArchiveFormat.SevenZip, ArchiveFormat.Tar, ArchiveFormat.TarGz, ArchiveFormat.TarBz2, ArchiveFormat.GZip, ArchiveFormat.BZip2
    };
    private static readonly HashSet<ArchiveFormat> RandomAccess = new()
    {
        ArchiveFormat.Zip, ArchiveFormat.Rar, ArchiveFormat.Rar5, ArchiveFormat.SevenZip, ArchiveFormat.Tar, ArchiveFormat.GZip
    };

    private readonly IArchiveFormatDetector _detector;
    private readonly IArchiveSecurityService _security;
    private readonly ILogger _log;

    public SharpCompressEngine(IArchiveFormatDetector detector, IArchiveSecurityService security, ILogger log)
    {
        _detector = detector; _security = security; _log = log;
    }

    public string Name => "SharpCompress";
    public bool IsAvailable => true;
    public string? UnavailableReason => null;
    public bool CanRead(ArchiveFormat format) => Readable.Contains(format);
    public bool CanCreate(ArchiveFormat format) => Creatable.Contains(format);
    public bool CanModify(ArchiveFormat format, bool encrypted) => format == ArchiveFormat.Zip && !encrypted;

    public CreateCapabilities GetCreateCapabilities(ArchiveFormat format)
    {
        var std = new[] { AppCompressionLevel.Store, AppCompressionLevel.Fastest, AppCompressionLevel.Fast, AppCompressionLevel.Normal, AppCompressionLevel.Maximum };
        return format switch
        {
            ArchiveFormat.Zip => new CreateCapabilities { IsAvailable = true, Levels = std, Methods = new[] { CompressionMethod.Deflate, CompressionMethod.BZip2 } },
            ArchiveFormat.SevenZip => new CreateCapabilities { IsAvailable = true, Levels = std.Skip(1).Append(AppCompressionLevel.Ultra).ToArray(), Methods = new[] { CompressionMethod.LZMA2, CompressionMethod.LZMA } },
            ArchiveFormat.Tar => new CreateCapabilities { IsAvailable = true, Levels = new[] { AppCompressionLevel.Store }, SupportsFlatten = true },
            ArchiveFormat.TarGz => new CreateCapabilities { IsAvailable = true, Levels = std.Skip(1).ToArray(), Methods = new[] { CompressionMethod.Deflate }, SupportsFlatten = true },
            ArchiveFormat.TarBz2 => new CreateCapabilities { IsAvailable = true, Levels = new[] { AppCompressionLevel.Normal }, Methods = new[] { CompressionMethod.BZip2 }, SupportsFlatten = true },
            ArchiveFormat.GZip => new CreateCapabilities { IsAvailable = true, SingleFileOnly = true, Levels = std.Skip(1).ToArray(), Methods = new[] { CompressionMethod.Deflate } },
            ArchiveFormat.BZip2 => new CreateCapabilities { IsAvailable = true, SingleFileOnly = true, Levels = new[] { AppCompressionLevel.Normal }, Methods = new[] { CompressionMethod.BZip2 } },
            _ => new CreateCapabilities { IsAvailable = false, UnavailableReason = "This format cannot be created by the SharpCompress engine." }
        };
    }

    // ---------------------------------------------------------------- opening / listing

    private static ReaderOptions Options(ArchivePassword? pw)
    {
        var o = new ReaderOptions();
        if (pw is { IsEmpty: false }) o.Password = pw.Reveal(); // SharpCompress only accepts a string
        return o;
    }

    private IArchive OpenArchiveApi(string path, ArchivePassword? pw)
    {
        var vols = _detector.InspectVolumes(path);
        if (vols is { Missing.Count: > 0 })
            throw new MissingVolumeException($"{vols.Kind}: the following volume(s) are missing: {string.Join(", ", vols.Missing)}", vols.Missing);
        if (vols is { Volumes.Count: > 1 } && vols.Kind.StartsWith("RAR", StringComparison.Ordinal))
            return ArchiveFactory.OpenArchive(vols.Volumes.Select(v => new FileInfo(v)).ToList(), Options(pw));
        return ArchiveFactory.OpenArchive(path, Options(pw));
    }

    /// <summary>Forward-only cursor over archive entries, backed by a reader (solid/streamed formats) or by the archive entry list.</summary>
    private sealed class SequentialSession : IDisposable
    {
        private readonly IReader? _reader;
        private readonly IEnumerator<IArchiveEntry>? _entries;
        private readonly IDisposable[] _owned;
        public IEntry Entry { get; private set; } = null!;
        private IArchiveEntry? _archiveEntry;

        public SequentialSession(IReader reader, params IDisposable?[] owned) { _reader = reader; _owned = Own(owned); }
        public SequentialSession(IEnumerator<IArchiveEntry> entries, params IDisposable?[] owned) { _entries = entries; _owned = Own(owned); }
        public SequentialSession(Func<Stream> single, IEntry entry, params IDisposable?[] owned) { _single = single; Entry = entry; _owned = Own(owned); }
        private readonly Func<Stream>? _single;
        private bool _singleDone;
        private static IDisposable[] Own(IDisposable?[] o) => o.Where(x => x != null).Cast<IDisposable>().Reverse().ToArray();

        public bool MoveToNextEntry()
        {
            if (_single != null) { if (_singleDone) return false; _singleDone = true; return true; }
            if (_reader != null) { var ok = _reader.MoveToNextEntry(); if (ok) Entry = _reader.Entry; return ok; }
            if (!_entries!.MoveNext()) return false;
            _archiveEntry = _entries.Current; Entry = _archiveEntry; return true;
        }

        public Stream OpenEntryStream() => _single != null ? _single() : _reader != null ? _reader.OpenEntryStream() : _archiveEntry!.OpenEntryStream();

        public void Dispose()
        {
            _reader?.Dispose(); _entries?.Dispose();
            foreach (var o in _owned) o.Dispose();
        }
    }

    private SequentialSession OpenSequential(ArchiveInfo info, ArchivePassword? pw)
    {
        if (RandomAccess.Contains(info.Format))
        {
            var archive = OpenArchiveApi(info.FilePath, pw);
            try
            {
                // ExtractAllEntries is only valid for solid archives and 7z; other formats use plain entry access.
                if (archive.IsSolid || archive.Type == ArchiveType.SevenZip) return new SequentialSession(archive.ExtractAllEntries(), archive);
                return new SequentialSession(archive.Entries.GetEnumerator(), archive);
            }
            catch { archive.Dispose(); throw; }
        }
        var stream = new FileStream(info.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.SequentialScan);
        // bare BZip2 / XZ files are a single compressed stream; they are not recognised by the reader auto-detection
        if (info.Format == ArchiveFormat.BZip2)
            return new SequentialSession(() => SharpCompress.Compressors.BZip2.BZip2Stream.Create(stream, SharpCompress.Compressors.CompressionMode.Decompress, false, true, false),
                new SingleStreamEntry(SCCompressionType.BZip2, new FileInfo(info.FilePath).Length, File.GetLastWriteTime(info.FilePath)), stream);
        if (info.Format == ArchiveFormat.XZ)
            return new SequentialSession(() => new SharpCompress.Compressors.Xz.XZStream(stream),
                new SingleStreamEntry(SCCompressionType.Xz, new FileInfo(info.FilePath).Length, File.GetLastWriteTime(info.FilePath)), stream);
        try { return new SequentialSession(ReaderFactory.OpenReader(stream, Options(pw).Also(o => o.LeaveStreamOpen = true)), stream); }
        catch { stream.Dispose(); throw; }
    }

    /// <summary>Synthetic entry for single-stream compressed files (name is derived from the file name).</summary>
    private sealed class SingleStreamEntry(SCCompressionType type, long packed, DateTime modified) : IEntry
    {
        public SCCompressionType CompressionType => type;
        public DateTime? ArchivedTime => null;
        public long CompressedSize => packed;
        public long Crc => 0;
        public DateTime? CreatedTime => null;
        public string Key => "";
        public string? LinkTarget => null;
        public bool IsDirectory => false;
        public bool IsEncrypted => false;
        public bool IsSplitAfter => false;
        public bool IsSolid => false;
        public int VolumeIndexFirst => 0;
        public int VolumeIndexLast => 0;
        public DateTime? LastAccessedTime => null;
        public DateTime? LastModifiedTime => modified;
        public long Size => 0;
        public int? Attrib => null;
        public IReaderOptions Options => new ReaderOptions();
    }

    private static string KeyOf(string? raw) => (raw ?? "").Replace('\\', '/').TrimEnd('/');

    /// <summary>Single-stream formats (gz/bz2/xz) may carry no stored name; derive it from the archive file name.</summary>
    private static string KeyOf(IEntry e, string archivePath)
    {
        var k = KeyOf(e.Key);
        if (k.Length > 0) return k;
        var name = Path.GetFileName(archivePath);
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (ext is ".gz" or ".bz2" or ".xz") return name[..^ext.Length];
        if (ext is ".tgz") return name[..^ext.Length] + ".tar";
        return name + ".out";
    }

    private static ArchiveEntry Map(IEntry e, ArchiveFormat format, string archivePath)
    {
        var path = KeyOf(e, archivePath);
        var attr = 0;
        if (format == ArchiveFormat.Zip) { try { attr = e.Attrib ?? 0; } catch (NotImplementedException) { /* not all entry types expose attributes */ } }
        var unixLink = format == ArchiveFormat.Zip && ((attr >> 16) & 0xF000) == 0xA000;
        var isLink = !string.IsNullOrEmpty(e.LinkTarget) || unixLink;
        return new ArchiveEntry
        {
            Path = path,
            IsDirectory = e.IsDirectory,
            Size = Math.Max(0, e.Size),
            PackedSize = e.CompressedSize > 0 ? e.CompressedSize : null,
            Modified = e.LastModifiedTime,
            IsEncrypted = e.IsEncrypted,
            Crc = e.Crc != 0 ? e.Crc : null,
            IsSymbolicLink = isLink,
            LinkTarget = string.IsNullOrEmpty(e.LinkTarget) ? null : e.LinkTarget,
            Method = e.CompressionType.ToString()
        };
    }

    public Task<ArchiveInfo> OpenAsync(string path, ArchiveFormat format, ArchivePassword? password, CancellationToken ct)
        => Task.Run(() =>
        {
            try
            {
                var fi = new FileInfo(path);
                var entries = new List<ArchiveEntry>();
                var solid = false;
                string? comment = null;
                if (RandomAccess.Contains(format))
                {
                    using var archive = OpenArchiveApi(path, password);
                    foreach (var e in archive.Entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        var m = Map(e, format, path);
                        if (m.Path.Length > 0 && m.Path != ".") entries.Add(m);
                    }
                    solid = archive.IsSolid;
                    if (!archive.IsComplete)
                        throw new MissingVolumeException("The archive is incomplete: one or more volumes are missing.");
                }
                else
                {
                    var tmp = new ArchiveInfo { FilePath = path, Format = format };
                    using var s = OpenSequential(tmp, password);
                    while (s.MoveToNextEntry())
                    {
                        ct.ThrowIfCancellationRequested();
                        var m = Map(s.Entry, format, path);
                        if (m.Path.Length > 0 && m.Path != ".") entries.Add(m);
                    }
                }
                var vols = _detector.InspectVolumes(path);
                var info = new ArchiveInfo
                {
                    FilePath = path, Format = format, FormatDetail = Describe(format), Entries = entries, IsSolid = solid,
                    IsMultiVolume = vols != null, VolumePaths = vols?.Volumes ?? new[] { path }, EngineName = Name, Comment = comment,
                    ArchiveFileSize = vols != null ? vols.Volumes.Where(File.Exists).Sum(v => new FileInfo(v).Length) : fi.Length,
                    ArchiveModified = fi.LastWriteTime
                };
                if (password is { IsEmpty: false } && info.HasEncryptedEntries) VerifyPassword(info, password, ct);
                return info;
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not ArchiveException)
            {
                throw Translate(ex, password != null, format);
            }
        }, ct);

    private static string Describe(ArchiveFormat f) => f switch
    {
        ArchiveFormat.Rar => "RAR (4.x)", ArchiveFormat.Rar5 => "RAR5", ArchiveFormat.SevenZip => "7-Zip", ArchiveFormat.TarGz => "TAR + GZip",
        ArchiveFormat.TarBz2 => "TAR + BZip2", ArchiveFormat.TarXz => "TAR + XZ", ArchiveFormat.GZip => "GZip", ArchiveFormat.BZip2 => "BZip2", _ => f.ToString().ToUpperInvariant()
    };

    /// <summary>Proves the password by fully decoding (and CRC-checking) the smallest encrypted entry.</summary>
    private void VerifyPassword(ArchiveInfo info, ArchivePassword password, CancellationToken ct)
    {
        var probe = info.Entries.Where(e => e.IsEncrypted && !e.IsDirectory && e.Size > 0).OrderBy(e => e.Size).FirstOrDefault();
        if (probe is null) return;
        try
        {
            using var sink = new LimitedWriteStream(Stream.Null, probe.Size <= 64L * 1024 * 1024 ? long.MaxValue : 1 << 20);
            ReadEntryCore(info, probe, password, sink, ct, verifyCrc: probe.Size <= 64L * 1024 * 1024);
        }
        catch (LimitExceededException) { /* only the first MB of a large entry was needed */ }
        catch (Exception ex) when (ex is InvalidDataException or CryptographicException or InvalidFormatException or ExtractionException or SharpCompressException or NotSupportedException or EndOfStreamException)
        {
            throw new WrongPasswordException();
        }
    }

    // ---------------------------------------------------------------- reading entries

    public Task ReadEntryAsync(ArchiveInfo archive, ArchiveEntry entry, ArchivePassword? password, Stream destination, long maxBytes, CancellationToken ct)
        => Task.Run(() =>
        {
            try { ReadEntryCore(archive, entry, password, new LimitedWriteStream(destination, maxBytes), ct, verifyCrc: true); }
            catch (Exception ex) when (ex is not OperationCanceledException and not ArchiveException and not LimitExceededException) { throw Translate(ex, password != null); }
        }, ct);

    private void ReadEntryCore(ArchiveInfo info, ArchiveEntry entry, ArchivePassword? pw, Stream sink, CancellationToken ct, bool verifyCrc)
    {
        if (entry.IsEncrypted && pw is null) throw new PasswordRequiredException();
        Stream Wrap(Stream s) => verifyCrc && entry.Crc is { } crc ? new CrcVerifyingStream(s, crc, entry.Path) : s;
        if (RandomAccess.Contains(info.Format))
        {
            using var archive = OpenArchiveApi(info.FilePath, pw);
            var target = archive.Entries.FirstOrDefault(e => KeyOf(e, info.FilePath) == entry.Path && !e.IsDirectory)
                ?? throw new ArchiveException(ArchiveErrorKind.InvalidArchive, $"Entry \"{entry.Path}\" was not found in the archive.");
            using var s = Wrap(target.OpenEntryStream());
            CopyTo(s, sink, ct);
            return;
        }
        using var session = OpenSequential(info, pw);
        while (session.MoveToNextEntry())
        {
            ct.ThrowIfCancellationRequested();
            if (session.Entry.IsDirectory || KeyOf(session.Entry, info.FilePath) != entry.Path) continue;
            using var s = Wrap(session.OpenEntryStream());
            CopyTo(s, sink, ct);
            return;
        }
        throw new ArchiveException(ArchiveErrorKind.InvalidArchive, $"Entry \"{entry.Path}\" was not found in the archive.");
    }

    private static void CopyTo(Stream src, Stream dst, CancellationToken ct)
    {
        var buf = new byte[81920];
        int n;
        while ((n = src.Read(buf, 0, buf.Length)) > 0) { ct.ThrowIfCancellationRequested(); dst.Write(buf, 0, n); }
    }

    // ---------------------------------------------------------------- extraction

    public Task<ExtractResult> ExtractAsync(ArchiveInfo archive, IReadOnlyList<ExtractItem> items, ExtractRequest request,
        IProgress<OperationProgress>? progress, CancellationToken ct)
        => Task.Run(async () =>
        {
            var result = new ExtractResult { DestinationRoot = request.DestinationRoot };
            var files = items.Where(i => !i.Entry.IsDirectory).ToList();
            var tracker = new ProgressTracker(progress, files.Count, files.Sum(i => Math.Max(0, i.Entry.Size)));
            var writer = new ExtractionWriter(request.DestinationRoot, request.Options, result, tracker, _security);
            if (items.Any(i => i.Entry.IsEncrypted) && request.Password is null) throw new PasswordRequiredException();

            var map = new Dictionary<string, ExtractItem>(StringComparer.Ordinal);
            foreach (var it in items) map[it.Entry.Path] = it;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                if (files.Count == 0 || map.Count == 0)
                    foreach (var d in items.Where(i => i.Entry.IsDirectory)) writer.CreateDirectory(d);
                else
                {
                    foreach (var d in items.Where(i => i.Entry.IsDirectory)) { writer.CreateDirectory(d); visited.Add(d.Entry.Path); }
                    using var session = OpenSequential(archive, request.Password);
                    while (visited.Count < map.Count && session.MoveToNextEntry())
                    {
                        ct.ThrowIfCancellationRequested();
                        var key = KeyOf(session.Entry, archive.FilePath);
                        if (!map.TryGetValue(key, out var item) || item.Entry.IsDirectory || !visited.Add(key)) continue;
                        await writer.WriteFileAsync(item, () =>
                        {
                            var s = session.OpenEntryStream();
                            return item.Entry.Crc is { } crc ? new CrcVerifyingStream(s, crc, item.Entry.Path) : s;
                        }, ct).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) { result.WasCancelled = true; }
            catch (Exception ex) when (ex is not ArchiveException)
            {
                throw Translate(ex, request.Password != null);
            }
            tracker.Complete();
            return result;
        }, ct);

    // ---------------------------------------------------------------- testing

    public Task<TestReport> TestAsync(ArchiveInfo archive, ArchivePassword? password, IProgress<OperationProgress>? progress, CancellationToken ct)
        => Task.Run(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var report = new TestReport { EngineName = Name, TotalEntries = archive.FileCount };
            var tracker = new ProgressTracker(progress, archive.FileCount, archive.TotalUncompressedSize);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                using var session = OpenSequential(archive, password);
                var buf = new byte[81920];
                while (session.MoveToNextEntry())
                {
                    ct.ThrowIfCancellationRequested();
                    var e = session.Entry;
                    if (e.IsDirectory) continue;
                    var path = KeyOf(e, archive.FilePath);
                    tracker.StartFile(path, Math.Max(0, e.Size));
                    if (e.IsEncrypted && password is null)
                    {
                        report.NotVerifiable++;
                        report.Unverified.Add(new OperationFailure { EntryPath = path, Message = "Encrypted – cannot be verified without the password." });
                        tracker.FinishFile();
                        continue;
                    }
                    try
                    {
                        using var raw = session.OpenEntryStream();
                        using var s = e.Crc != 0 ? new CrcVerifyingStream(raw, e.Crc, path) : (Stream)raw;
                        int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0) { ct.ThrowIfCancellationRequested(); tracker.AddBytes(n); }
                        report.Passed++;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        report.Failed++;
                        report.Errors.Add(new OperationFailure { EntryPath = path, Message = Translate(ex, password != null).Message });
                    }
                    tracker.FinishFile();
                }
            }
            catch (OperationCanceledException) { report.Cancelled = true; }
            catch (Exception ex)
            {
                report.Failed++;
                report.Errors.Add(new OperationFailure { EntryPath = "(archive)", Message = "Reading stopped early: " + Translate(ex, password != null).Message });
            }
            if (archive.Format is ArchiveFormat.Tar or ArchiveFormat.TarGz or ArchiveFormat.TarBz2 or ArchiveFormat.TarXz)
                report.Notes.Add("TAR stores no per-file checksums; entries were verified as readable and, for compressed TARs, via the outer compression checksum only.");
            if (archive.Entries.Any(e => e.Crc is null && !e.IsDirectory && !e.IsEncrypted && archive.Format is ArchiveFormat.Zip or ArchiveFormat.Rar or ArchiveFormat.Rar5 or ArchiveFormat.SevenZip))
                report.Notes.Add("Some entries carry no CRC (for example empty files); they were verified as readable only.");
            report.Duration = sw.Elapsed;
            return report;
        }, ct);

    // ---------------------------------------------------------------- creation

    public Task CreateAsync(CreateRequest request, IReadOnlyList<SourceFile> files, IProgress<OperationProgress>? progress, CancellationToken ct)
        => Task.Run(() =>
        {
            if (!Creatable.Contains(request.Format)) throw new UnsupportedFormatException($"{request.Format} cannot be created with the SharpCompress engine.", request.Format);
            if (request.Password is { IsEmpty: false })
                throw new ArchiveException(ArchiveErrorKind.UnsupportedOperation, "Password protection requires the 7-Zip engine, which is not selected or not available.");
            if (request.SplitSizeBytes > 0)
                throw new ArchiveException(ArchiveErrorKind.UnsupportedOperation, "Split archives require the 7-Zip engine, which is not selected or not available.");

            var realFiles = files.Where(f => !f.IsDirectory).ToList();
            var tracker = new ProgressTracker(progress, realFiles.Count, realFiles.Sum(f => f.Size));
            var temp = request.OutputPath + ".atur-" + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, request.BufferSize, FileOptions.SequentialScan))
                {
                    switch (request.Format)
                    {
                        case ArchiveFormat.GZip: WriteGZip(request, realFiles, output, tracker, ct); break;
                        case ArchiveFormat.BZip2: WriteBZip2(request, realFiles, output, tracker, ct); break;
                        default: WriteContainer(request, files, output, tracker, ct); break;
                    }
                }
                File.Move(temp, request.OutputPath, request.OverwriteExisting);
                tracker.Complete();
            }
            catch (Exception ex)
            {
                TryDelete(temp);
                if (ex is OperationCanceledException or ArchiveException) throw;
                throw ErrorMapper.Map(ex, ArchiveErrorKind.CompressionFailed);
            }
        }, ct);

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { /* temp file removal is best effort */ } }

    private static int LevelToDeflate(AppCompressionLevel l) => l switch { AppCompressionLevel.Fastest => 1, AppCompressionLevel.Fast => 3, AppCompressionLevel.Normal => 6, _ => 9 };
    private static int LevelToLzma(AppCompressionLevel l) => l switch { AppCompressionLevel.Fastest => 1, AppCompressionLevel.Fast => 3, AppCompressionLevel.Normal => 5, AppCompressionLevel.Maximum => 7, _ => 9 };

    private void WriteContainer(CreateRequest r, IReadOnlyList<SourceFile> files, Stream output, ProgressTracker tracker, CancellationToken ct)
    {
        IWriterOptions options = r.Format switch
        {
            ArchiveFormat.Zip => new ZipWriterOptions(r.Level == AppCompressionLevel.Store ? SCCompressionType.None
                : r.Method == CompressionMethod.BZip2 ? SCCompressionType.BZip2 : SCCompressionType.Deflate,
                r.Level == AppCompressionLevel.Store ? 0 : LevelToDeflate(r.Level)) { LeaveStreamOpen = true, UseZip64 = true },
            ArchiveFormat.SevenZip => new SevenZipWriterOptions(r.Method == CompressionMethod.LZMA ? SCCompressionType.LZMA : SCCompressionType.LZMA2) { LeaveStreamOpen = true, CompressionLevel = LevelToLzma(r.Level), CompressHeader = true },
            ArchiveFormat.Tar => new TarWriterOptions(SCCompressionType.None, true) { LeaveStreamOpen = true },
            ArchiveFormat.TarGz => new TarWriterOptions(SCCompressionType.GZip, true) { LeaveStreamOpen = true, CompressionLevel = LevelToDeflate(r.Level) },
            ArchiveFormat.TarBz2 => new TarWriterOptions(SCCompressionType.BZip2, true) { LeaveStreamOpen = true },
            _ => throw new UnsupportedFormatException("Unsupported container.", r.Format)
        };
        var type = r.Format switch { ArchiveFormat.Zip => ArchiveType.Zip, ArchiveFormat.SevenZip => ArchiveType.SevenZip, _ => ArchiveType.Tar };
        using var writer = WriterFactory.OpenWriter(output, type, options);
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            if (f.IsDirectory) { writer.WriteDirectory(f.EntryName, f.ModifiedUtc); continue; }
            tracker.StartFile(f.EntryName, f.Size);
            using var src = new ProgressReadStream(new FileStream(f.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, r.BufferSize, FileOptions.SequentialScan), tracker, ct);
            writer.Write(f.EntryName, src, f.ModifiedUtc);
            tracker.FinishFile();
        }
    }

    private static SourceFile Single(IReadOnlyList<SourceFile> files, string format)
    {
        if (files.Count != 1)
            throw new ArchiveException(ArchiveErrorKind.UnsupportedOperation, $"{format} compresses exactly one file. Choose a single file, or use TAR.GZ / TAR.BZ2 / ZIP for several files or folders.");
        return files[0];
    }

    private static void WriteGZip(CreateRequest r, IReadOnlyList<SourceFile> files, Stream output, ProgressTracker tracker, CancellationToken ct)
    {
        var f = Single(files, "GZip");
        var level = r.Level switch { AppCompressionLevel.Fastest => System.IO.Compression.CompressionLevel.Fastest, AppCompressionLevel.Maximum or AppCompressionLevel.Ultra => System.IO.Compression.CompressionLevel.SmallestSize, _ => System.IO.Compression.CompressionLevel.Optimal };
        tracker.StartFile(f.EntryName, f.Size);
        using (var gz = new GZipStream(output, level, leaveOpen: true))
        using (var src = new ProgressReadStream(File.OpenRead(f.FullPath), tracker, ct)) src.CopyTo(gz, r.BufferSize);
        tracker.FinishFile();
    }

    private static void WriteBZip2(CreateRequest r, IReadOnlyList<SourceFile> files, Stream output, ProgressTracker tracker, CancellationToken ct)
    {
        var f = Single(files, "BZip2");
        tracker.StartFile(f.EntryName, f.Size);
        using (var bz = SharpCompress.Compressors.BZip2.BZip2Stream.Create(output, SharpCompress.Compressors.CompressionMode.Compress, false, true, false))
        using (var src = new ProgressReadStream(File.OpenRead(f.FullPath), tracker, ct))
        {
            src.CopyTo(bz, r.BufferSize);
            bz.Finish();
        }
        tracker.FinishFile();
    }

    // ---------------------------------------------------------------- modification (ZIP only, unencrypted)

    public Task<ModifyResult> ModifyAsync(ArchiveInfo archive, ModifyRequest request, IProgress<OperationProgress>? progress, CancellationToken ct)
        => Task.Run(() =>
        {
            if (archive.Format != ArchiveFormat.Zip || archive.HasEncryptedEntries)
                throw new ArchiveException(ArchiveErrorKind.UnsupportedOperation, "This engine can only modify unencrypted ZIP archives.") { SuggestRebuild = true };
            if (request.Operation == ModifyOperation.Rename)
                throw new ArchiveException(ArchiveErrorKind.UnsupportedOperation, "Renaming entries inside a ZIP requires the 7-Zip engine.") { SuggestRebuild = true };

            var temp = request.ArchivePath + ".atur-" + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            var affected = 0;
            try
            {
                using (var zip = SharpCompress.Archives.Zip.ZipArchive.OpenArchive(request.ArchivePath, new ReaderOptions()))
                {
                    if (request.Operation == ModifyOperation.Delete)
                    {
                        var del = request.EntryPaths.Select(p => p.TrimEnd('/')).ToList();
                        var victims = zip.Entries.Where(e => { var k = KeyOf(e.Key); return del.Any(d => k == d || k.StartsWith(d + "/", StringComparison.Ordinal)); }).ToList();
                        foreach (var v in victims) { zip.RemoveEntry(v); affected++; }
                    }
                    else
                    {
                        var create = new CreateRequest { OutputPath = request.ArchivePath, Format = ArchiveFormat.Zip, Sources = request.Sources };
                        foreach (var f in SourceEnumerator.Enumerate(create))
                        {
                            var name = (request.TargetFolder.Length > 0 ? request.TargetFolder.TrimEnd('/') + "/" : "") + f.EntryName;
                            if (f.IsDirectory) continue;
                            var existing = zip.Entries.FirstOrDefault(e => KeyOf(e.Key) == name);
                            if (existing != null) zip.RemoveEntry(existing);
                            zip.AddEntry(name, new FileInfo(f.FullPath));
                            affected++;
                        }
                    }
                    ct.ThrowIfCancellationRequested();
                    using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                    zip.SaveTo(output, new ZipWriterOptions(SCCompressionType.Deflate, LevelToDeflate(request.Level)) { LeaveStreamOpen = true, UseZip64 = true });
                }
                File.Move(temp, request.ArchivePath, true);
                return new ModifyResult { Affected = affected, EngineName = Name };
            }
            catch (Exception ex)
            {
                TryDelete(temp);
                if (ex is OperationCanceledException or ArchiveException) throw;
                throw ErrorMapper.Map(ex, ArchiveErrorKind.CompressionFailed);
            }
        }, ct);

    // ---------------------------------------------------------------- error translation

    private ArchiveException Translate(Exception ex, bool hadPassword, ArchiveFormat format = ArchiveFormat.Unknown)
    {
        switch (ex)
        {
            case ArchiveException ae: return ae;
            case CryptographicException:
                return hadPassword ? new WrongPasswordException() : new PasswordRequiredException();
            case MultiVolumeExtractionException or MultipartStreamRequiredException or IncompleteArchiveException:
                return new MissingVolumeException("The archive is split across several volumes and at least one volume is missing or incomplete.");
            case SharpCompressException when hadPassword && ex.Message.Contains("Cannot determine compressed stream type", StringComparison.OrdinalIgnoreCase):
                return new WrongPasswordException(); // format was already identified by signature, so detection only fails when the password is wrong
            case InvalidFormatException ife when ife.Message.Contains("password", StringComparison.OrdinalIgnoreCase):
                return hadPassword ? new WrongPasswordException() : new PasswordRequiredException();
            case InvalidFormatException or SharpCompress.Common.ArchiveException when format is ArchiveFormat.Rar or ArchiveFormat.Rar5 or ArchiveFormat.SevenZip:
                // Wrongly decrypted (or still encrypted) headers look exactly like a damaged archive for these formats.
                _log.Warning(ex, "Header parse failure in {Format}", format);
                return hadPassword
                    ? new WrongPasswordException("The password is incorrect, or the archive is damaged.")
                    : new PasswordRequiredException("The archive could not be read without a password. Its file names may be encrypted, or the archive may be damaged.");
            case InvalidFormatException or SharpCompress.Common.ArchiveException:
                _log.Warning(ex, "Invalid archive structure");
                return new ArchiveException(ArchiveErrorKind.InvalidArchive, "The file is not a valid archive or its structure is damaged.", ex);
            case EndOfStreamException or InvalidDataException:
                return new ArchiveException(ArchiveErrorKind.Corrupted, "The archive is corrupted or truncated: " + ex.Message, ex);
            case SharpCompressException:
                return new ArchiveException(ArchiveErrorKind.Corrupted, "The archive could not be read: " + ex.Message, ex);
            default:
                return ErrorMapper.Map(ex);
        }
    }
}

internal static class ObjectExtensions
{
    public static T Also<T>(this T value, Action<T> action) { action(value); return value; }
}
