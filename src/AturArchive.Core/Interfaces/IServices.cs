using AturArchive.Core.Abstractions;
using AturArchive.Core.Enums;
using AturArchive.Core.Models;

namespace AturArchive.Core.Interfaces;

public interface IArchiveFormatDetector
{
    ArchiveFormat Detect(string path);
    bool IsKnownArchiveExtension(string path);
    VolumeSet? InspectVolumes(string path);
}

public sealed record VolumeSet(string FirstVolume, IReadOnlyList<string> Volumes, IReadOnlyList<string> Missing, string Kind);

public interface IArchiveSecurityService
{
    /// <summary>Validates and canonicalizes an entry path. Throws <see cref="Exceptions.PathSecurityException"/> when unsafe.</summary>
    string ResolveDestination(string entryPath, string destinationRoot, SecurityLimits limits);
    void ValidateEntryPath(string entryPath, SecurityLimits limits);
    bool IsSafeEntryPath(string entryPath, out string reason);
    SecurityAssessment Assess(ArchiveInfo archive, IReadOnlyList<ArchiveEntry> selected, SecurityLimits limits);
    string NormalizeEntryPath(string raw);
    void EnsureNoReparsePointsInPath(string destinationRoot, string fullPath);
}

public interface IArchiveService
{
    IReadOnlyList<IArchiveEngine> Engines { get; }
    Task<ArchiveInfo> OpenAsync(string path, ArchivePassword? password, CancellationToken ct);
    Task<ExtractResult> ExtractAsync(ArchiveInfo archive, ExtractRequest request, IProgress<OperationProgress>? progress, CancellationToken ct);
    Task<SecurityAssessment> AssessExtractionAsync(ArchiveInfo archive, IReadOnlyList<string>? selectedPaths, SecurityLimits limits);
    Task<TestReport> TestAsync(ArchiveInfo archive, ArchivePassword? password, IProgress<OperationProgress>? progress, CancellationToken ct);
    Task CreateAsync(CreateRequest request, IProgress<OperationProgress>? progress, CancellationToken ct);
    CreateCapabilities GetCreateCapabilities(ArchiveFormat format);
    Task<ModifyResult> ModifyAsync(ArchiveInfo archive, ModifyRequest request, IProgress<OperationProgress>? progress, CancellationToken ct);
    bool CanModifyDirectly(ArchiveInfo archive);
    /// <summary>Safe rebuild: extract to temp, apply the change, write a brand new archive and keep the original untouched.</summary>
    Task RebuildAsync(ArchiveInfo archive, ModifyRequest request, string newArchivePath, ArchiveFormat newFormat, ArchivePassword? newPassword,
        IProgress<OperationProgress>? progress, CancellationToken ct);
    Task<string> ExtractToTempAsync(ArchiveInfo archive, IReadOnlyList<string> entryPaths, ArchivePassword? password, string? stripPrefix, CancellationToken ct);
}

public interface IPreviewService
{
    Task<PreviewResult> PreviewAsync(ArchiveInfo archive, ArchiveEntry entry, ArchivePassword? password, CancellationToken ct);
}

public interface ISettingsService
{
    AppSettings Current { get; }
    event EventHandler? Changed;
    IReadOnlyList<string> Validate(AppSettings settings);
    void Save(AppSettings settings);
    void Reload();
    void ResetToDefaults();
    string SettingsFilePath { get; }
}

public interface IRecentArchivesService
{
    IReadOnlyList<RecentArchive> Items { get; }
    event EventHandler? Changed;
    void Add(string path, ArchiveFormat format);
    void Remove(string path);
    void Clear();
}

public interface IShellIntegrationService
{
    bool IsContextMenuRegistered { get; }
    bool AreAssociationsRegistered { get; }
    void RegisterContextMenu(string exePath);
    void UnregisterContextMenu();
    void RegisterAssociations(string exePath);
    void UnregisterAssociations();
}

public interface ILogLocationProvider
{
    string LogDirectory { get; }
    void SetLevel(LogLevelSetting level);
}
