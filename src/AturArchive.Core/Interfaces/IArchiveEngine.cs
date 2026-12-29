using AturArchive.Core.Abstractions;
using AturArchive.Core.Enums;
using AturArchive.Core.Models;

namespace AturArchive.Core.Interfaces;

/// <summary>An interchangeable archive processing back end (SharpCompress, 7-Zip, ...).</summary>
public interface IArchiveEngine
{
    string Name { get; }
    bool IsAvailable { get; }
    string? UnavailableReason { get; }
    bool CanRead(ArchiveFormat format);
    bool CanCreate(ArchiveFormat format);
    bool CanModify(ArchiveFormat format, bool encrypted);
    CreateCapabilities GetCreateCapabilities(ArchiveFormat format);

    Task<ArchiveInfo> OpenAsync(string path, ArchiveFormat format, ArchivePassword? password, CancellationToken ct);

    /// <summary>Extracts only the pre-validated items. Engines never decide destination paths themselves.</summary>
    Task<ExtractResult> ExtractAsync(ArchiveInfo archive, IReadOnlyList<ExtractItem> items, ExtractRequest request,
        IProgress<OperationProgress>? progress, CancellationToken ct);

    Task<TestReport> TestAsync(ArchiveInfo archive, ArchivePassword? password, IProgress<OperationProgress>? progress, CancellationToken ct);

    /// <summary>Copies one entry into <paramref name="destination"/>, never more than <paramref name="maxBytes"/> bytes.</summary>
    Task ReadEntryAsync(ArchiveInfo archive, ArchiveEntry entry, ArchivePassword? password, Stream destination, long maxBytes, CancellationToken ct);

    Task CreateAsync(CreateRequest request, IReadOnlyList<SourceFile> files, IProgress<OperationProgress>? progress, CancellationToken ct);

    Task<ModifyResult> ModifyAsync(ArchiveInfo archive, ModifyRequest request, IProgress<OperationProgress>? progress, CancellationToken ct);
}
