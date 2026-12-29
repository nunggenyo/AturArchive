using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AturArchive.Core.Abstractions;
using AturArchive.Core.Enums;
using AturArchive.Core.Exceptions;
using AturArchive.Core.Interfaces;
using AturArchive.Core.Models;
using AturArchive.Infrastructure.Services;
using Serilog;
using AppCompressionLevel = AturArchive.Core.Enums.CompressionLevel;

namespace AturArchive.Infrastructure.ArchiveEngines;

/// <summary>
/// Engine that drives the official 7-Zip console executable (7z.exe + 7z.dll shipped in the "tools" folder).
/// It provides everything SharpCompress cannot: AES-256 creation, encrypted file names, split volumes,
/// CAB and ISO reading, and in-place modification of 7z/ZIP/TAR.
/// Passwords are passed through stdin so they never appear in the process command line.
/// </summary>
public sealed partial class SevenZipCliEngine : IArchiveEngine
{
    private readonly IArchiveFormatDetector _detector;
    private readonly IArchiveSecurityService _security;
    private readonly ILogger _log;
    private readonly Func<string?> _customPath;

    public SevenZipCliEngine(IArchiveFormatDetector detector, IArchiveSecurityService security, ILogger log, Func<string?> customPath)
    {
        _detector = detector; _security = security; _log = log; _customPath = customPath;
    }

    public string Name => "7-Zip";
    private string? Exe => SevenZipLocator.Find(_customPath());
    public bool IsAvailable => Exe != null;
    public string? UnavailableReason => IsAvailable ? null : "The 7-Zip executable (tools/7z.exe) was not found. Run scripts/fetch-7zip.ps1 or set its path in Settings > Advanced.";

    public bool CanRead(ArchiveFormat f) => IsAvailable && f is not (ArchiveFormat.Unknown or ArchiveFormat.TarGz or ArchiveFormat.TarBz2 or ArchiveFormat.TarXz); // compressed TARs need two stages; handled by SharpCompress
    public bool CanCreate(ArchiveFormat f) => IsAvailable && f is ArchiveFormat.Zip or ArchiveFormat.SevenZip or ArchiveFormat.Tar;
    public bool CanModify(ArchiveFormat f, bool encrypted) => IsAvailable && f is ArchiveFormat.Zip or ArchiveFormat.SevenZip or ArchiveFormat.Tar;

    public CreateCapabilities GetCreateCapabilities(ArchiveFormat format)
    {
        if (!IsAvailable) return new CreateCapabilities { IsAvailable = false, UnavailableReason = UnavailableReason };
        var all = new[] { AppCompressionLevel.Store, AppCompressionLevel.Fastest, AppCompressionLevel.Fast, AppCompressionLevel.Normal, AppCompressionLevel.Maximum, AppCompressionLevel.Ultra };
        return format switch
        {
            ArchiveFormat.Zip => new CreateCapabilities
            {
                IsAvailable = true, Levels = all, Methods = new[] { CompressionMethod.Deflate, CompressionMethod.BZip2, CompressionMethod.LZMA, CompressionMethod.PPMd },
                SupportsPassword = true, SupportsSplit = true,
                EncryptionNote = "AES-256 encrypts file contents. File names and folder structure remain visible (ZIP limitation)."
            },
            ArchiveFormat.SevenZip => new CreateCapabilities
            {
                IsAvailable = true, Levels = all, Methods = new[] { CompressionMethod.LZMA2, CompressionMethod.LZMA, CompressionMethod.PPMd, CompressionMethod.BZip2 },
                SupportsPassword = true, SupportsFileNameEncryption = true, SupportsSplit = true,
                EncryptionNote = "AES-256 encrypts file contents. Enable \"Encrypt file names\" to also hide the file list."
            },
            ArchiveFormat.Tar => new CreateCapabilities { IsAvailable = true, Levels = new[] { AppCompressionLevel.Store }, SupportsSplit = true },
            _ => new CreateCapabilities { IsAvailable = false, UnavailableReason = "Not creatable with 7-Zip in Atur Archive." }
        };
    }

    // ------------------------------------------------------------------ common helpers

    private static string? PwInput(ArchivePassword? pw, int times = 1)
    {
        if (pw is not { IsEmpty: false }) return null;
        var text = pw.Reveal();
        // 7-Zip reads passwords from a redirected stdin using the console code page; non-ASCII characters are not handled reliably.
        if (text.Any(c => c > 127))
            throw new ArchiveException(ArchiveErrorKind.UnsupportedOperation, "The 7-Zip engine only supports ASCII passwords (letters, digits and common symbols). Please use a different password for this archive.");
        var line = text + "\n";
        return string.Concat(Enumerable.Repeat(line, times));
    }


    private string RequireExe() => Exe ?? throw new ArchiveException(ArchiveErrorKind.EngineUnavailable, UnavailableReason!);

    private static string WriteListFile(IEnumerable<string> lines)
    {
        var path = Path.Combine(Path.GetTempPath(), "atur-" + Guid.NewGuid().ToString("N") + ".lst");
        File.WriteAllLines(path, lines, new UTF8Encoding(true));
        return path;
    }

    private ArchiveException Fail(ProcessResult r, bool hadPassword, ArchiveErrorKind fallback)
    {
        var text = (r.Output + "\n" + r.Error);
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase) || l.Contains("Can't open", StringComparison.OrdinalIgnoreCase) || l.Contains("Break signaled")).ToList();
        var detail = lines.Count > 0 ? string.Join(" ", lines.Take(3)) : $"7-Zip exited with code {r.ExitCode}.";
        // never echo anything that could contain a password; 7-Zip does not print it, and we never pass it on the command line.
        if (Contains(text, "Wrong password") || Contains(text, "Cannot open encrypted archive") || Contains(text, "Data Error in encrypted"))
            return hadPassword ? new WrongPasswordException() : new PasswordRequiredException();
        if (!hadPassword && (Contains(text, "Enter password") && (Contains(text, "Break signaled") || r.ExitCode != 0)))
            return new PasswordRequiredException();
        if (Contains(text, "Missing volume") || Contains(text, "Unexpected end of archive") && text.Contains(".00", StringComparison.Ordinal))
            return new MissingVolumeException("The archive is split across several volumes and at least one volume is missing or incomplete.");
        if (Contains(text, "No space left") || Contains(text, "not enough space") || Contains(text, "There is not enough space"))
            return new ArchiveException(ArchiveErrorKind.DiskFull, "There is not enough free disk space for this operation.");
        if (Contains(text, "Access is denied") || Contains(text, "Permission denied"))
            return new ArchiveException(ArchiveErrorKind.AccessDenied, "Access was denied. Check the permissions of the folder or file.");
        if (Contains(text, "being used by another process"))
            return new ArchiveException(ArchiveErrorKind.AccessDenied, "A file is locked by another program. Close it and try again.");
        if (Contains(text, "Can't open as archive") || Contains(text, "Cannot open the file as") || Contains(text, "is not supported archive"))
            return new ArchiveException(ArchiveErrorKind.InvalidArchive, "The file is not a valid archive or is not supported.");
        if (Contains(text, "Headers Error") || Contains(text, "Data Error") || Contains(text, "CRC Failed") || Contains(text, "Unexpected end of archive"))
            return new ArchiveException(ArchiveErrorKind.Corrupted, "The archive is corrupted: " + detail);
        return new ArchiveException(fallback, detail);
    }

    private static bool Contains(string text, string needle) => text.Contains(needle, StringComparison.OrdinalIgnoreCase);

    private static string NormalizeListPath(string p) => p.Replace('\\', '/').TrimEnd('/');

    // ------------------------------------------------------------------ open / list

    public async Task<ArchiveInfo> OpenAsync(string path, ArchiveFormat format, ArchivePassword? password, CancellationToken ct)
    {
        var exe = RequireExe();
        var vols = _detector.InspectVolumes(path);
        if (vols is { Missing.Count: > 0 })
            throw new MissingVolumeException($"{vols.Kind}: the following volume(s) are missing: {string.Join(", ", vols.Missing)}", vols.Missing);
        var first = vols?.FirstVolume ?? path;
        var args = new List<string> { "l", "-slt", "-sccUTF-8", "-y", "--", first };
        var r = await ProcessRunner.RunAsync(exe, args, null, PwInput(password), null, ct, 64 * 1024 * 1024).ConfigureAwait(false);
        if (r.ExitCode >= 2 || !r.Output.Contains("----------") && !r.Output.Contains("Path = "))
        {
            if (r.ExitCode == 0 || r.ExitCode == 1) { /* archive without entries */ }
            else throw Fail(r, password != null, ArchiveErrorKind.InvalidArchive);
        }
        var info = ParseListing(r.Output, path, format, vols);
        if (password is { IsEmpty: false } && info.HasEncryptedEntries) await VerifyPasswordAsync(info, password, ct).ConfigureAwait(false);
        return info;
    }

    private async Task VerifyPasswordAsync(ArchiveInfo info, ArchivePassword password, CancellationToken ct)
    {
        var probe = info.Entries.Where(e => e.IsEncrypted && !e.IsDirectory && e.Size > 0).OrderBy(e => e.Size).FirstOrDefault();
        if (probe is null || probe.Size > 256L * 1024 * 1024) return;
        var list = WriteListFile(new[] { probe.Path });
        try
        {
            var r = await ProcessRunner.RunAsync(RequireExe(), new[] { "t", "-y", "-spd", "-sccUTF-8", "-scsUTF-8", FirstVolume(info), "@" + list }, null, PwInput(password), null, ct).ConfigureAwait(false);
            if (r.ExitCode != 0) throw new WrongPasswordException();
        }
        finally { TryDelete(list); }
    }

    private static string FirstVolume(ArchiveInfo i) => i.VolumePaths.Count > 0 ? i.VolumePaths[0] : i.FilePath;

    private ArchiveInfo ParseListing(string output, string path, ArchiveFormat format, VolumeSet? vols)
    {
        var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<ArchiveEntry>();
        Dictionary<string, string>? cur = null;
        var inEntries = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line == "----------") { inEntries = true; continue; }
            if (line.Length == 0)
            {
                if (cur != null) { AddEntry(cur, entries); cur = null; }
                continue;
            }
            var idx = line.IndexOf(" = ", StringComparison.Ordinal);
            if (idx < 0) { if (line.EndsWith(" =")) idx = line.Length - 2; else continue; }
            var key = line[..idx]; var val = line.Length > idx + 3 ? line[(idx + 3)..] : "";
            if (!inEntries) { if (!props.ContainsKey(key)) props[key] = val; continue; }
            if (key == "Path") { if (cur != null) AddEntry(cur, entries); cur = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); }
            cur?.TryAdd(key, val);
        }
        if (cur != null) AddEntry(cur, entries);
        // the archive itself is reported as the first "Path" in the properties block
        entries.RemoveAll(e => e.Path.Length == 0 || e.Path == ".");

        var fi = new FileInfo(path);
        var headersEnc = props.TryGetValue("Headers Encrypted", out var he) && he == "+";
        return new ArchiveInfo
        {
            FilePath = path, Format = format, FormatDetail = props.TryGetValue("Type", out var t) ? t : format.ToString(), Entries = entries,
            IsSolid = props.TryGetValue("Solid", out var so) && so == "+", HeadersEncrypted = headersEnc,
            IsMultiVolume = vols != null || props.TryGetValue("Multivolume", out var mv) && mv == "+",
            VolumePaths = vols?.Volumes ?? new[] { path }, EngineName = Name,
            Comment = props.TryGetValue("Comment", out var c) && c.Length > 0 ? c : null,
            ArchiveFileSize = vols != null ? vols.Volumes.Where(File.Exists).Sum(v => new FileInfo(v).Length) : fi.Length,
            ArchiveModified = fi.LastWriteTime
        };
    }

    private static readonly Regex UnixLink = UnixLinkRegex();
    [GeneratedRegex(@"(^|\s)l[rwxsStT-]{9}")] private static partial Regex UnixLinkRegex();

    private static void AddEntry(Dictionary<string, string> d, List<ArchiveEntry> list)
    {
        if (!d.TryGetValue("Path", out var p)) return;
        d.TryGetValue("Attributes", out var attr); attr ??= "";
        var isDir = d.TryGetValue("Folder", out var f) && f == "+" || attr.StartsWith('D') || attr.Contains(" D", StringComparison.Ordinal) && attr.TrimStart().StartsWith('D');
        long.TryParse(d.GetValueOrDefault("Size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size);
        long? packed = long.TryParse(d.GetValueOrDefault("Packed Size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ps) ? ps : null;
        DateTime? mod = DateTime.TryParse(d.GetValueOrDefault("Modified"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt) ? dt : null;
        long? crc = d.TryGetValue("CRC", out var cs) && cs.Length > 0 && long.TryParse(cs, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var cv) ? cv : null;
        var link = d.TryGetValue("Symbolic Link", out var sl) && sl.Length > 0 ? sl : d.TryGetValue("Link", out var hl) && hl.Length > 0 ? hl : null;
        var isLink = link != null || UnixLink.IsMatch(attr) || attr.Contains("REPARSE", StringComparison.OrdinalIgnoreCase);
        list.Add(new ArchiveEntry
        {
            Path = NormalizeListPath(p), IsDirectory = isDir, Size = Math.Max(0, size), PackedSize = packed is > 0 ? packed : null,
            Modified = mod, IsEncrypted = d.GetValueOrDefault("Encrypted") == "+", Crc = crc, IsSymbolicLink = isLink, LinkTarget = link,
            Method = d.GetValueOrDefault("Method")
        });
    }

    // ------------------------------------------------------------------ extraction

    private static readonly Regex PercentRegex = PercentRe();
    [GeneratedRegex(@"^\s*(\d{1,3})%(?:\s+\d+)?(?:\s+-\s+(.*))?")] private static partial Regex PercentRe();

    public async Task<ExtractResult> ExtractAsync(ArchiveInfo archive, IReadOnlyList<ExtractItem> items, ExtractRequest request,
        IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var exe = RequireExe();
        var result = new ExtractResult { DestinationRoot = request.DestinationRoot };
        var files = items.Where(i => !i.Entry.IsDirectory).ToList();
        var tracker = new ProgressTracker(progress, files.Count, files.Sum(i => Math.Max(0, i.Entry.Size)));
        var writer = new ExtractionWriter(request.DestinationRoot, request.Options, result, tracker, _security);
        if (items.Any(i => i.Entry.IsEncrypted) && request.Password is null && !archive.HeadersEncrypted) throw new PasswordRequiredException();

        foreach (var d in items.Where(i => i.Entry.IsDirectory)) writer.CreateDirectory(d);
        if (files.Count == 0) return result;

        var root = Path.GetFullPath(request.DestinationRoot);
        Directory.CreateDirectory(root);
        var staging = Path.Combine(root, ".atur-staging-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(staging);
        try { File.SetAttributes(staging, FileAttributes.Hidden); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { /* cosmetic */ }
        string? list = null;
        try
        {
            var args = new List<string> { "x", "-y", "-sccUTF-8", "-scsUTF-8", "-bsp1", "-bb1", "-spd", "-snl-", "-o" + staging };
            var allFiles = archive.Entries.Count(e => !e.IsDirectory);
            if (files.Count != allFiles)
            {
                list = WriteListFile(files.Select(f => f.Entry.Path));
                args.Add(FirstVolume(archive)); args.Add("@" + list);
            }
            else { args.Add(FirstVolume(archive)); }

            tracker.Message("Extracting…", false);
            var r = await ProcessRunner.RunAsync(exe, args, null, PwInput(request.Password), seg =>
            {
                var m = PercentRegex.Match(seg);
                if (m.Success) tracker.SetOverallFraction(int.Parse(m.Groups[1].Value) / 100.0, m.Groups[2].Success ? m.Groups[2].Value : null);
            }, ct).ConfigureAwait(false);

            if (r.ExitCode >= 2) throw Fail(r, request.Password != null, ArchiveErrorKind.ExtractionFailed);
            if (r.ExitCode == 1) result.Warnings.Add("7-Zip reported warnings (for example locked or unreadable source data). Review the extracted files.");

            // Move validated files from staging into their final, security-checked destinations.
            foreach (var item in files)
            {
                ct.ThrowIfCancellationRequested();
                var staged = Path.Combine(staging, item.Entry.Path.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(staged))
                {
                    result.Failures.Add(new OperationFailure { EntryPath = item.Entry.Path, Message = "The file was not produced by the extractor." });
                    continue;
                }
                await writer.MoveFileAsync(item, staged, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { result.WasCancelled = true; }
        finally
        {
            if (list != null) TryDelete(list);
            try { Directory.Delete(staging, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Warning(ex, "Could not remove extraction staging folder"); }
        }
        tracker.Complete();
        return result;
    }

    // ------------------------------------------------------------------ testing

    public async Task<TestReport> TestAsync(ArchiveInfo archive, ArchivePassword? password, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var exe = RequireExe();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var report = new TestReport { EngineName = Name, TotalEntries = archive.FileCount };
        var tracker = new ProgressTracker(progress, archive.FileCount, archive.TotalUncompressedSize);
        var testable = archive.Entries.Where(e => !e.IsDirectory && (!e.IsEncrypted || password != null)).ToList();
        foreach (var e in archive.Entries.Where(e => !e.IsDirectory && e.IsEncrypted && password == null))
        {
            report.NotVerifiable++;
            report.Unverified.Add(new OperationFailure { EntryPath = e.Path, Message = "Encrypted – cannot be verified without the password." });
        }
        if (testable.Count == 0) { report.Duration = sw.Elapsed; return report; }

        string? list = null;
        try
        {
            var args = new List<string> { "t", "-y", "-sccUTF-8", "-scsUTF-8", "-bsp1", "-spd" };
            args.Add(FirstVolume(archive));
            if (testable.Count != archive.Entries.Count(e => !e.IsDirectory)) { list = WriteListFile(testable.Select(t => t.Path)); args.Add("@" + list); }
            var failed = new Dictionary<string, string>(StringComparer.Ordinal);
            var r = await ProcessRunner.RunAsync(exe, args, null, PwInput(password), seg =>
            {
                var m = PercentRegex.Match(seg);
                if (m.Success) tracker.SetOverallFraction(int.Parse(m.Groups[1].Value) / 100.0, m.Groups[2].Success ? m.Groups[2].Value : null);
                var em = ErrorLine.Match(seg);
                if (em.Success) failed[NormalizeListPath(em.Groups["path"].Value)] = em.Groups["why"].Value.Trim();
            }, ct).ConfigureAwait(false);

            if (failed.Count == 0 && r.ExitCode >= 2) throw Fail(r, password != null, ArchiveErrorKind.InvalidArchive);
            foreach (var (p, why) in failed) { report.Failed++; report.Errors.Add(new OperationFailure { EntryPath = p, Message = why }); }
            if (r.ExitCode != 0 && failed.Count == 0)
            {
                report.Failed++;
                report.Errors.Add(new OperationFailure { EntryPath = "(archive)", Message = "7-Zip reported a problem (exit code " + r.ExitCode + ")." });
            }
            report.Passed = Math.Max(0, testable.Count - failed.Count - (r.ExitCode != 0 && failed.Count == 0 ? testable.Count : 0));
            tracker.Complete();
        }
        catch (OperationCanceledException) { report.Cancelled = true; }
        finally { if (list != null) TryDelete(list); }
        if (archive.Format is ArchiveFormat.Tar or ArchiveFormat.TarGz or ArchiveFormat.TarBz2 or ArchiveFormat.TarXz)
            report.Notes.Add("TAR stores no per-file checksums; entries were verified as readable only.");
        report.Duration = sw.Elapsed;
        return report;
    }

    private static readonly Regex ErrorLine = ErrorRe();
    [GeneratedRegex(@"^ERROR:\s*(?<why>[^:]+?)\s*:\s*(?<path>.+)$")] private static partial Regex ErrorRe();

    // ------------------------------------------------------------------ single entry (preview)

    public async Task ReadEntryAsync(ArchiveInfo archive, ArchiveEntry entry, ArchivePassword? password, Stream destination, long maxBytes, CancellationToken ct)
    {
        var exe = RequireExe();
        if (entry.IsEncrypted && password is null) throw new PasswordRequiredException();
        var sink = new LimitedWriteStream(destination, maxBytes);
        var r = await ProcessRunner.RunToStreamAsync(exe, new[] { "e", "-so", "-y", "-spd", "-sccUTF-8", "-scsUTF-8", "--", FirstVolume(archive), entry.Path }, PwInput(password), sink, ct).ConfigureAwait(false);
        if (r.ExitCode >= 2) throw Fail(r, password != null, ArchiveErrorKind.ExtractionFailed);
    }

    // ------------------------------------------------------------------ creation

    private sealed record Group(string WorkDir, List<string> RelativePaths);

    private static List<Group> BuildGroups(IReadOnlyList<SourceFile> files)
    {
        var groups = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            var native = f.EntryName.Replace('/', Path.DirectorySeparatorChar);
            var full = Path.GetFullPath(f.FullPath);
            if (!full.EndsWith(native, StringComparison.OrdinalIgnoreCase))
                throw new ArchiveException(ArchiveErrorKind.UnsupportedOperation, "The 7-Zip engine cannot rename or flatten files while adding. Use ZIP/TAR with the built-in engine, or enable \"Preserve folder structure\".");
            var work = full[..^native.Length].TrimEnd(Path.DirectorySeparatorChar);
            if (work.Length == 0) work = Path.GetPathRoot(full)!;
            if (!groups.TryGetValue(work, out var g)) groups[work] = g = new Group(work, new List<string>());
            g.RelativePaths.Add(native);
        }
        return groups.Values.ToList();
    }

    private static string LevelArg(AppCompressionLevel l) => "-mx=" + l switch
    {
        AppCompressionLevel.Store => 0, AppCompressionLevel.Fastest => 1, AppCompressionLevel.Fast => 3,
        AppCompressionLevel.Normal => 5, AppCompressionLevel.Maximum => 7, _ => 9
    };

    public async Task CreateAsync(CreateRequest r, IReadOnlyList<SourceFile> files, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var exe = RequireExe();
        if (!CanCreate(r.Format)) throw new UnsupportedFormatException($"{r.Format} cannot be created.", r.Format);
        var groups = BuildGroups(files);
        if (groups.Count > 1 && r.SplitSizeBytes > 0)
            throw new ArchiveException(ArchiveErrorKind.UnsupportedOperation, "Split archives require all selected items to be in the same parent folder.");

        var tracker = new ProgressTracker(progress, files.Count(f => !f.IsDirectory), files.Sum(f => f.Size));
        var type = r.Format switch { ArchiveFormat.Zip => "zip", ArchiveFormat.SevenZip => "7z", _ => "tar" };
        var output = Path.GetFullPath(r.OutputPath);
        if (File.Exists(output))
        {
            if (!r.OverwriteExisting) throw new ArchiveException(ArchiveErrorKind.FileExists, "The archive already exists.");
            File.Delete(output);
        }
        var hasPw = r.Password is { IsEmpty: false };
        var lists = new List<string>();
        try
        {
            foreach (var g in groups)
            {
                var list = WriteListFile(g.RelativePaths); lists.Add(list);
                var args = new List<string> { "a", "-t" + type, "-y", "-sccUTF-8", "-scsUTF-8", "-bsp1", "-spd", LevelArg(r.Level) };
                if (r.ThreadCount > 0) args.Add("-mmt=" + r.ThreadCount);
                if (r.Format == ArchiveFormat.Zip)
                {
                    args.Add("-mm=" + (r.Method switch { CompressionMethod.BZip2 => "BZip2", CompressionMethod.LZMA => "LZMA", CompressionMethod.PPMd => "PPMd", _ => "Deflate" }));
                    if (hasPw) args.Add("-mem=AES256");
                }
                else if (r.Format == ArchiveFormat.SevenZip)
                {
                    args.Add("-m0=" + (r.Method switch { CompressionMethod.LZMA => "LZMA", CompressionMethod.PPMd => "PPMd", CompressionMethod.BZip2 => "BZip2", _ => "LZMA2" }));
                    if (hasPw && r.EncryptFileNames) args.Add("-mhe=on");
                }
                if (hasPw) args.Add("-p");
                if (r.SplitSizeBytes > 0) args.Add("-v" + r.SplitSizeBytes + "b");
                args.Add(output); args.Add("@" + list);

                tracker.Message("Compressing…", false);
                var res = await ProcessRunner.RunAsync(exe, args, g.WorkDir, PwInput(r.Password, 2), seg =>
                {
                    var m = PercentRegex.Match(seg);
                    if (m.Success) tracker.SetOverallFraction(int.Parse(m.Groups[1].Value) / 100.0, m.Groups[2].Success ? m.Groups[2].Value : null);
                }, ct).ConfigureAwait(false);
                if (res.ExitCode >= 2) throw Fail(res, false, ArchiveErrorKind.CompressionFailed);
                if (res.ExitCode == 1) _log.Warning("7-Zip finished creating archive with warnings");
            }
            tracker.Complete();
        }
        catch (Exception ex)
        {
            DeleteOutputAndVolumes(output);
            if (ex is OperationCanceledException or ArchiveException) throw;
            throw ErrorMapper.Map(ex, ArchiveErrorKind.CompressionFailed);
        }
        finally { foreach (var l in lists) TryDelete(l); }
    }

    private static void DeleteOutputAndVolumes(string output)
    {
        TryDelete(output);
        for (var i = 1; i < 10000; i++) { var v = $"{output}.{i:000}"; if (!File.Exists(v)) break; TryDelete(v); }
    }

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { /* best effort */ } catch (UnauthorizedAccessException) { /* best effort */ } }

    // ------------------------------------------------------------------ in-place modification

    public async Task<ModifyResult> ModifyAsync(ArchiveInfo archive, ModifyRequest req, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var exe = RequireExe();
        if (archive.IsMultiVolume) throw new ArchiveException(ArchiveErrorKind.UnsupportedOperation, "Split archives cannot be modified in place.") { SuggestRebuild = true };
        if (!CanModify(archive.Format, archive.HasEncryptedEntries)) throw new ArchiveException(ArchiveErrorKind.UnsupportedOperation, $"{archive.Format} archives cannot be modified directly.") { SuggestRebuild = true };
        var pw = PwInput(req.Password, 2);
        var common = new List<string> { "-y", "-sccUTF-8", "-scsUTF-8", "-spd" };
        if (req.Password is { IsEmpty: false }) common.Add("-p");
        var tracker = new ProgressTracker(progress, 0, 0);
        var lists = new List<string>();
        try
        {
            ProcessResult res;
            switch (req.Operation)
            {
                case ModifyOperation.Delete:
                {
                    var doomed = archive.Entries.Where(e => req.EntryPaths.Any(p => e.Path == p.TrimEnd('/') || e.Path.StartsWith(p.TrimEnd('/') + "/", StringComparison.Ordinal))).Select(e => e.Path).ToList();
                    var list = WriteListFile(doomed); lists.Add(list);
                    res = await ProcessRunner.RunAsync(exe, new[] { "d" }.Concat(common).Concat(new[] { req.ArchivePath, "@" + list }), null, pw, null, ct).ConfigureAwait(false);
                    if (res.ExitCode >= 2) throw Fail(res, req.Password != null, ArchiveErrorKind.CompressionFailed);
                    return new ModifyResult { Affected = req.EntryPaths.Count, EngineName = Name };
                }
                case ModifyOperation.Rename:
                {
                    if (req.EntryPaths.Count != 1 || string.IsNullOrWhiteSpace(req.NewName)) throw new ArgumentException("Rename needs one entry and a new name.");
                    var old = req.EntryPaths[0];
                    var parent = old.Contains('/') ? old[..old.LastIndexOf('/')] + "/" : "";
                    res = await ProcessRunner.RunAsync(exe, new[] { "rn" }.Concat(common).Concat(new[] { "--", req.ArchivePath, old, parent + req.NewName }), null, pw, null, ct).ConfigureAwait(false);
                    if (res.ExitCode >= 2) throw Fail(res, req.Password != null, ArchiveErrorKind.CompressionFailed);
                    return new ModifyResult { Affected = 1, EngineName = Name };
                }
                default:
                {
                    var create = new CreateRequest { OutputPath = req.ArchivePath, Format = archive.Format, Sources = req.Sources };
                    var files = SourceEnumerator.Enumerate(create);
                    var topLevel = files.Select(f => f.EntryName.Split('/')[0]).Distinct().ToList();
                    foreach (var g in BuildGroups(files))
                    {
                        var list = WriteListFile(g.RelativePaths); lists.Add(list);
                        var args = new List<string> { "a", LevelArg(req.Level), "-bsp1" }.Concat(common).Concat(new[] { req.ArchivePath, "@" + list }).ToList();
                        res = await ProcessRunner.RunAsync(exe, args, g.WorkDir, pw, null, ct).ConfigureAwait(false);
                        if (res.ExitCode >= 2) throw Fail(res, req.Password != null, ArchiveErrorKind.CompressionFailed);
                    }
                    if (req.TargetFolder.Length > 0)
                    {
                        // 7-Zip adds relative to the working folder; move the new top-level items into the requested archive folder.
                        var pairs = topLevel.SelectMany(n => new[] { n, req.TargetFolder.TrimEnd('/') + "/" + n });
                        res = await ProcessRunner.RunAsync(exe, new[] { "rn" }.Concat(common).Concat(new[] { "--", req.ArchivePath }).Concat(pairs), null, pw, null, ct).ConfigureAwait(false);
                        if (res.ExitCode >= 2) throw Fail(res, req.Password != null, ArchiveErrorKind.CompressionFailed);
                    }
                    return new ModifyResult { Affected = files.Count(f => !f.IsDirectory), EngineName = Name };
                }
            }
        }
        finally { foreach (var l in lists) TryDelete(l); }
    }
}
