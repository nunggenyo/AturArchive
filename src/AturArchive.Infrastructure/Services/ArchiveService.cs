using AturArchive.Core.Abstractions;
using AturArchive.Core.Enums;
using AturArchive.Core.Exceptions;
using AturArchive.Core.Interfaces;
using AturArchive.Core.Models;
using AturArchive.Infrastructure.Storage;
using Serilog;
using System.Diagnostics;

namespace AturArchive.Infrastructure.Services;

/// <summary>Facade that selects engines, enforces security rules and orchestrates all archive workflows.</summary>
public sealed class ArchiveService : IArchiveService
{
    private const long MaxTempExtractBytes = 1L * 1024 * 1024 * 1024;
    private readonly IArchiveFormatDetector _detector;
    private readonly IArchiveSecurityService _security;
    private readonly ISettingsService _settings;
    private readonly AppPaths _paths;
    private readonly ILogger _log;

    public IReadOnlyList<IArchiveEngine> Engines { get; }

    public ArchiveService(IEnumerable<IArchiveEngine> engines, IArchiveFormatDetector detector, IArchiveSecurityService security,
        ISettingsService settings, AppPaths paths, ILogger log)
    {
        Engines = engines.ToList(); _detector = detector; _security = security; _settings = settings; _paths = paths; _log = log;
    }

    private IArchiveEngine? Sc => Engines.FirstOrDefault(e => e.Name == "SharpCompress");

    private IEnumerable<IArchiveEngine> Ordered(IEnumerable<IArchiveEngine> engines, bool prefer7z)
    {
        var list = engines.ToList();
        var pref = _settings.Current.Engine;
        if (pref == EnginePreference.SevenZip || prefer7z) return list.OrderBy(e => e.Name == "7-Zip" ? 0 : 1);
        return list.OrderBy(e => e.Name == "SharpCompress" ? 0 : 1);
    }

    // ------------------------------------------------------------------ open

    public async Task<ArchiveInfo> OpenAsync(string path, ArchivePassword? password, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        if (!File.Exists(path)) throw new ArchiveException(ArchiveErrorKind.InvalidArchive, "The file does not exist. It may have been moved or deleted.");
        var vols = _detector.InspectVolumes(path);
        if (vols is { Missing.Count: > 0 })
            throw new MissingVolumeException($"{vols.Kind}: missing volume(s): {string.Join(", ", vols.Missing)}. Place all parts in the same folder and try again.", vols.Missing);
        var probe = vols != null && File.Exists(vols.FirstVolume) ? vols.FirstVolume : path;
        var format = _detector.Detect(probe);
        if (format == ArchiveFormat.Unknown)
            throw new UnsupportedFormatException("This file is not a recognized archive format.");

        var candidates = Ordered(Engines.Where(e => e.CanRead(format)), vols != null && !vols.Kind.StartsWith("RAR", StringComparison.Ordinal)).ToList();
        if (candidates.Count == 0)
        {
            var reason = Engines.FirstOrDefault(e => !e.IsAvailable)?.UnavailableReason;
            throw new UnsupportedFormatException($"{format} archives require the 7-Zip engine, which is not available. {reason}", format);
        }

        ArchiveException? first = null;
        ArchiveException? passwordIssue = null;
        foreach (var engine in candidates)
        {
            try
            {
                var info = await engine.OpenAsync(path, format, password, ct).ConfigureAwait(false);
                _log.Information("Opened {Archive} as {Format} with {Engine}: {Count} entries in {Ms} ms", Path.GetFileName(path), format, engine.Name, info.Entries.Count, sw.ElapsedMilliseconds);
                return info;
            }
            catch (ArchiveException ex) when (ex.Kind == ArchiveErrorKind.MissingVolume) { throw; }
            catch (ArchiveException ex) when (ex.Kind is ArchiveErrorKind.PasswordRequired or ArchiveErrorKind.WrongPassword)
            {
                // The managed engine can only guess that a failure is password related; give another engine a chance to confirm.
                passwordIssue ??= ex;
                if (engine == candidates[^1]) throw passwordIssue;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                var mapped = ErrorMapper.Map(ex, ArchiveErrorKind.InvalidArchive);
                _log.Warning(ex, "Engine {Engine} could not open {Archive}", engine.Name, Path.GetFileName(path));
                first ??= mapped;
            }
        }
        if (passwordIssue != null && first is null) throw passwordIssue;
        throw passwordIssue ?? first ?? new ArchiveException(ArchiveErrorKind.InvalidArchive, "The archive could not be opened.");
    }

    private IArchiveEngine EngineFor(ArchiveInfo archive)
        => Engines.FirstOrDefault(e => e.Name == archive.EngineName && e.IsAvailable)
           ?? Engines.First(e => e.CanRead(archive.Format));

    // ------------------------------------------------------------------ extract

    private static IReadOnlyList<ArchiveEntry> Select(ArchiveInfo archive, IReadOnlyList<string>? selected)
    {
        if (selected is null) return archive.Entries;
        var sel = selected.Select(AturArchive.Core.Models.ArchiveTree.Normalize).ToList();
        return archive.Entries.Where(e =>
        {
            var p = AturArchive.Core.Models.ArchiveTree.Normalize(e.Path);
            return sel.Any(s => p == s || p.StartsWith(s + "/", StringComparison.Ordinal));
        }).ToList();
    }

    public Task<SecurityAssessment> AssessExtractionAsync(ArchiveInfo archive, IReadOnlyList<string>? selectedPaths, SecurityLimits limits)
        => Task.FromResult(_security.Assess(archive, Select(archive, selectedPaths), limits));

    private List<ExtractItem> BuildPlan(IReadOnlyList<ArchiveEntry> selected, ExtractRequest request)
    {
        var limits = request.Options.Limits;
        var prefix = request.Options.StripPrefix?.Replace('\\', '/').Trim('/');
        var items = new List<ExtractItem>();
        foreach (var e in selected)
        {
            if (e.IsSymbolicLink) continue; // policy "Reject" was already enforced by Assess; "Skip" drops them here
            var rel = _security.NormalizeEntryPath(e.Path);
            if (rel.Length == 0) continue;
            if (!string.IsNullOrEmpty(prefix))
            {
                if (rel == prefix) continue;
                if (rel.StartsWith(prefix + "/", StringComparison.Ordinal)) rel = rel[(prefix.Length + 1)..];
            }
            if (!request.Options.PreserveStructure)
            {
                if (e.IsDirectory) continue;
                rel = rel[(rel.LastIndexOf('/') + 1)..];
            }
            var dest = _security.ResolveDestination(rel, request.DestinationRoot, limits);
            items.Add(new ExtractItem(e, dest));
        }
        return items;
    }

    public async Task<ExtractResult> ExtractAsync(ArchiveInfo archive, ExtractRequest request, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var selected = Select(archive, request.SelectedPaths);
        var assessment = _security.Assess(archive, selected, request.Options.Limits);
        if (!assessment.IsAllowed)
        {
            _log.Warning("Extraction of {Archive} blocked: {Violations}", archive.Name, assessment.Violations.Count);
            var kind = assessment.Violations.Any(v => v.StartsWith("Unsafe entry", StringComparison.Ordinal)) ? ArchiveErrorKind.SecurityViolation : ArchiveErrorKind.LimitExceeded;
            throw new ArchiveException(kind, "Extraction was blocked for your safety:\n• " + string.Join("\n• ", assessment.Violations.Take(5)) + (assessment.Violations.Count > 5 ? $"\n… and {assessment.Violations.Count - 5} more." : ""));
        }
        if (string.IsNullOrWhiteSpace(request.DestinationRoot) || request.DestinationRoot.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            throw new ArchiveException(ArchiveErrorKind.InvalidDestination, "The destination folder is not valid.");
        var root = Path.GetFullPath(request.DestinationRoot);
        try { Directory.CreateDirectory(root); }
        catch (Exception ex) { throw ErrorMapper.Map(ex, ArchiveErrorKind.InvalidDestination); }
        EnsureFreeSpace(root, assessment.TotalBytes);

        var plan = BuildPlan(selected, new ExtractRequest
        {
            ArchivePath = request.ArchivePath, DestinationRoot = root, Options = request.Options, Password = request.Password, SelectedPaths = request.SelectedPaths
        });
        var engine = EngineFor(archive);
        _log.Information("Extracting {Count} entries from {Archive} to folder with {Engine}", plan.Count, archive.Name, engine.Name);
        var result = await engine.ExtractAsync(archive, plan, new ExtractRequest
        {
            ArchivePath = request.ArchivePath, DestinationRoot = root, Options = request.Options, Password = request.Password, SelectedPaths = request.SelectedPaths
        }, progress, ct).ConfigureAwait(false);
        result.Duration = sw.Elapsed;
        result.Warnings.AddRange(assessment.Warnings);
        _log.Information("Extraction finished: {Files} files, {Skipped} skipped, {Failed} failed, cancelled={Cancelled}, {Ms} ms",
            result.ExtractedFiles, result.SkippedFiles, result.Failures.Count, result.WasCancelled, sw.ElapsedMilliseconds);
        return result;
    }

    private void EnsureFreeSpace(string root, long needed)
    {
        if (needed <= 0) return;
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(root)!);
            if (drive.IsReady && drive.AvailableFreeSpace < needed + 16L * 1024 * 1024)
                throw new ArchiveException(ArchiveErrorKind.DiskFull,
                    $"Not enough free space on {drive.Name}: {ArchiveSecurity.FormatSize(needed)} needed, {ArchiveSecurity.FormatSize(drive.AvailableFreeSpace)} available.");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { _log.Debug(ex, "Free space check skipped"); }
    }

    public async Task<string> ExtractToTempAsync(ArchiveInfo archive, IReadOnlyList<string> entryPaths, ArchivePassword? password, string? stripPrefix, CancellationToken ct)
    {
        var dir = _paths.NewTempDirectory("x");
        try
        {
            var opts = _settings.Current.ToExtractOptions();
            opts.Overwrite = OverwriteMode.Rename; opts.PreserveStructure = true; opts.StripPrefix = stripPrefix;
            opts.Limits.MaxTotalBytes = MaxTempExtractBytes; opts.Limits.MaxSingleFileBytes = MaxTempExtractBytes;
            var r = await ExtractAsync(archive, new ExtractRequest { ArchivePath = archive.FilePath, DestinationRoot = dir, SelectedPaths = entryPaths, Options = opts, Password = password }, null, ct).ConfigureAwait(false);
            if (r.Failures.Count > 0) throw new ArchiveException(ArchiveErrorKind.ExtractionFailed, r.Failures[0].Message);
            return dir;
        }
        catch { TryDeleteDir(dir); throw; }
    }

    private static void TryDeleteDir(string dir) { try { Directory.Delete(dir, true); } catch (IOException) { /* temp */ } catch (UnauthorizedAccessException) { /* temp */ } }

    // ------------------------------------------------------------------ test

    public async Task<TestReport> TestAsync(ArchiveInfo archive, ArchivePassword? password, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var engine = EngineFor(archive);
        _log.Information("Testing {Archive} with {Engine}", archive.Name, engine.Name);
        var r = await engine.TestAsync(archive, password, progress, ct).ConfigureAwait(false);
        _log.Information("Test finished: status={Status} passed={Passed} failed={Failed} unverified={Unverified} in {Ms} ms", r.Status, r.Passed, r.Failed, r.NotVerifiable, (long)r.Duration.TotalMilliseconds);
        return r;
    }

    // ------------------------------------------------------------------ create

    private bool Supports(IArchiveEngine e, CreateRequest r)
    {
        if (!e.CanCreate(r.Format)) return false;
        var c = e.GetCreateCapabilities(r.Format);
        if (!c.IsAvailable) return false;
        if (r.Password is { IsEmpty: false } && !c.SupportsPassword) return false;
        if (r.EncryptFileNames && !c.SupportsFileNameEncryption) return false;
        if (r.SplitSizeBytes > 0 && !c.SupportsSplit) return false;
        if (!r.PreserveFolderStructure && !c.SupportsFlatten) return false;
        if (LevelMatters(r.Format) && !c.Levels.Contains(r.Level)) return false;
        if (r.Method != CompressionMethod.Default && c.Methods.Count > 0 && !c.Methods.Contains(r.Method)) return false;
        return true;
    }

    private static bool LevelMatters(ArchiveFormat f) => f is ArchiveFormat.Zip or ArchiveFormat.SevenZip or ArchiveFormat.TarGz or ArchiveFormat.GZip;

    public CreateCapabilities GetCreateCapabilities(ArchiveFormat format)
    {
        var caps = Engines.Where(e => e.CanCreate(format)).Select(e => e.GetCreateCapabilities(format)).Where(c => c.IsAvailable).ToList();
        if (caps.Count == 0)
            return new CreateCapabilities { IsAvailable = false, UnavailableReason = $"{format} archives cannot be created." };
        var levels = caps.SelectMany(c => c.Levels).Distinct().OrderBy(l => (int)l).ToList();
        var seven = Engines.FirstOrDefault(e => e.Name == "7-Zip");
        var sevenOk = seven is { IsAvailable: true } && seven.CanCreate(format);
        return new CreateCapabilities
        {
            IsAvailable = true, Levels = levels, Methods = caps.SelectMany(c => c.Methods).Distinct().ToList(),
            SupportsPassword = caps.Any(c => c.SupportsPassword), SupportsFileNameEncryption = caps.Any(c => c.SupportsFileNameEncryption),
            SupportsSplit = caps.Any(c => c.SupportsSplit), SupportsFlatten = caps.Any(c => c.SupportsFlatten),
            SingleFileOnly = caps.All(c => c.SingleFileOnly),
            EncryptionNote = caps.Select(c => c.EncryptionNote).FirstOrDefault(n => n != null)
                ?? (format is ArchiveFormat.Zip or ArchiveFormat.SevenZip && !sevenOk ? "Password protection and split volumes need the 7-Zip engine (tools/7z.exe), which was not found." : null)
        };
    }

    public async Task CreateAsync(CreateRequest request, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        if (request.Sources.Count == 0) throw new ArchiveException(ArchiveErrorKind.CompressionFailed, "Nothing was selected to add to the archive.");
        if (string.IsNullOrWhiteSpace(request.OutputPath) || Path.GetFileName(request.OutputPath).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArchiveException(ArchiveErrorKind.InvalidDestination, "The archive file name is not valid.");
        var dir = Path.GetDirectoryName(Path.GetFullPath(request.OutputPath))!;
        try { Directory.CreateDirectory(dir); } catch (Exception ex) { throw ErrorMapper.Map(ex, ArchiveErrorKind.InvalidDestination); }
        if (File.Exists(request.OutputPath) && !request.OverwriteExisting)
            throw new ArchiveException(ArchiveErrorKind.FileExists, $"\"{Path.GetFileName(request.OutputPath)}\" already exists.");

        var engine = Ordered(Engines.Where(e => e.IsAvailable), false).FirstOrDefault(e => Supports(e, request));
        if (engine is null)
        {
            var needs7z = request.Password is { IsEmpty: false } || request.SplitSizeBytes > 0 || request.Level == CompressionLevel.Ultra;
            var seven = Engines.FirstOrDefault(e => e.Name == "7-Zip");
            throw new ArchiveException(needs7z && seven is { IsAvailable: false } ? ArchiveErrorKind.EngineUnavailable : ArchiveErrorKind.UnsupportedOperation,
                needs7z && seven is { IsAvailable: false }
                    ? "The selected options (password, split volumes or Ultra level) need the 7-Zip engine, which was not found. " + seven.UnavailableReason
                    : $"The selected combination of options is not supported for {request.Format}.");
        }

        var files = SourceEnumerator.Enumerate(request);
        if (files.Count == 0) throw new ArchiveException(ArchiveErrorKind.CompressionFailed, "All selected items were excluded by the filters, so there is nothing to compress.");
        _log.Information("Creating {Format} archive {Name} from {Count} files with {Engine} (level {Level}, encrypted={Enc}, split={Split})",
            request.Format, Path.GetFileName(request.OutputPath), files.Count, engine.Name, request.Level, request.Password is { IsEmpty: false }, request.SplitSizeBytes);
        await engine.CreateAsync(request, files, progress, ct).ConfigureAwait(false);
        _log.Information("Archive created in {Ms} ms", sw.ElapsedMilliseconds);
    }

    // ------------------------------------------------------------------ modify / rebuild

    public bool CanModifyDirectly(ArchiveInfo archive)
        => !archive.IsMultiVolume && Engines.Any(e => e.IsAvailable && e.CanModify(archive.Format, archive.HasEncryptedEntries));

    public async Task<ModifyResult> ModifyAsync(ArchiveInfo archive, ModifyRequest request, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var engine = Ordered(Engines.Where(e => e.IsAvailable && e.CanModify(archive.Format, archive.HasEncryptedEntries)), false)
            .FirstOrDefault(e => request.Operation != ModifyOperation.Rename || e.Name == "7-Zip");
        if (engine is null || archive.IsMultiVolume)
            throw new ArchiveException(ArchiveErrorKind.UnsupportedOperation,
                $"{archive.FormatDetail} archives cannot be modified directly with the available engines. Atur Archive can rebuild the archive into a new file instead; the original stays untouched.") { SuggestRebuild = true };
        _log.Information("Modifying {Archive}: {Op} with {Engine}", archive.Name, request.Operation, engine.Name);
        // never operate on the only copy without a safety net
        var backup = request.ArchivePath + ".atur-backup";
        File.Copy(request.ArchivePath, backup, true);
        try
        {
            var r = await engine.ModifyAsync(archive, request, progress, ct).ConfigureAwait(false);
            TryDeleteFile(backup);
            return r;
        }
        catch
        {
            try { File.Move(backup, request.ArchivePath, true); } catch (IOException ex) { _log.Error(ex, "Could not restore backup after failed modification"); }
            throw;
        }
    }

    private static void TryDeleteFile(string p) { try { File.Delete(p); } catch (IOException) { /* temp */ } }

    public async Task RebuildAsync(ArchiveInfo archive, ModifyRequest request, string newArchivePath, ArchiveFormat newFormat, ArchivePassword? newPassword,
        IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        if (string.Equals(Path.GetFullPath(newArchivePath), Path.GetFullPath(archive.FilePath), StringComparison.OrdinalIgnoreCase))
            throw new ArchiveException(ArchiveErrorKind.InvalidDestination, "Choose a different file name; the rebuild never overwrites the original archive.");
        var temp = _paths.NewTempDirectory("rebuild");
        try
        {
            var opts = _settings.Current.ToExtractOptions();
            opts.Overwrite = OverwriteMode.Always;
            var er = await ExtractAsync(archive, new ExtractRequest { ArchivePath = archive.FilePath, DestinationRoot = temp, Options = opts, Password = request.Password }, progress, ct).ConfigureAwait(false);
            if (!er.Success) throw new ArchiveException(ArchiveErrorKind.ExtractionFailed, er.WasCancelled ? "Cancelled." : "Rebuild stopped because some entries could not be extracted: " + er.Failures.FirstOrDefault()?.Message);

            var limits = opts.Limits;
            switch (request.Operation)
            {
                case ModifyOperation.Delete:
                    foreach (var p in request.EntryPaths)
                    {
                        var full = _security.ResolveDestination(p, temp, limits);
                        if (Directory.Exists(full)) Directory.Delete(full, true); else if (File.Exists(full)) File.Delete(full);
                    }
                    break;
                case ModifyOperation.Rename:
                {
                    var from = _security.ResolveDestination(request.EntryPaths[0], temp, limits);
                    var parent = Path.GetDirectoryName(from)!;
                    var to = _security.ResolveDestination(Path.GetRelativePath(temp, Path.Combine(parent, request.NewName!)).Replace('\\', '/'), temp, limits);
                    if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to, false);
                    break;
                }
                default:
                {
                    var targetDir = request.TargetFolder.Length > 0 ? _security.ResolveDestination(request.TargetFolder, temp, limits) : temp;
                    Directory.CreateDirectory(targetDir);
                    foreach (var s in request.Sources) CopyInto(s, targetDir);
                    break;
                }
            }

            var create = new CreateRequest
            {
                OutputPath = newArchivePath, Format = newFormat, Level = request.Level, Password = newPassword,
                Sources = Directory.EnumerateFileSystemEntries(temp).ToList(), OverwriteExisting = false,
                BufferSize = opts.BufferSize, ThreadCount = _settings.Current.ThreadCount
            };
            await CreateAsync(create, progress, ct).ConfigureAwait(false);
        }
        finally { TryDeleteDir(temp); }
    }

    private static void CopyInto(string source, string targetDir)
    {
        if (File.Exists(source)) { File.Copy(source, Path.Combine(targetDir, Path.GetFileName(source)), true); return; }
        if (!Directory.Exists(source)) return;
        var dest = Path.Combine(targetDir, new DirectoryInfo(source).Name);
        Directory.CreateDirectory(dest);
        foreach (var f in Directory.EnumerateFiles(source, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            var rel = Path.GetRelativePath(source, f);
            var target = Path.Combine(dest, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(f, target, true);
        }
    }
}

internal static class ArchiveSecurity
{
    public static string FormatSize(long bytes) => AturArchive.Infrastructure.Security.ArchiveSecurityService.FormatSize(bytes);
}
