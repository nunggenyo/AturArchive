using System.Text;
using System.Text.Json;
using AturArchive.Core.Abstractions;
using AturArchive.Core.Enums;
using AturArchive.Core.Exceptions;
using AturArchive.Core.Interfaces;
using AturArchive.Core.Models;
using Serilog;

namespace AturArchive.Infrastructure.Services;

/// <summary>Creates bounded previews straight from the archive (no full extraction, nothing is ever executed).</summary>
public sealed class PreviewService : IPreviewService
{
    public const long MaxTextBytes = 1L * 1024 * 1024;
    public const long MaxImageBytes = 25L * 1024 * 1024;
    private static readonly HashSet<string> TextExt = new(StringComparer.OrdinalIgnoreCase) { ".txt", ".log", ".csv", ".json", ".xml", ".html", ".htm", ".md", ".ini", ".cfg", ".yml", ".yaml", ".cs", ".js", ".css", ".tsv", ".config" };
    private static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".bmp", ".gif" };
    private readonly IArchiveService _archives;
    private readonly ILogger _log;

    public PreviewService(IArchiveService archives, ILogger log) { _archives = archives; _log = log; }

    public async Task<PreviewResult> PreviewAsync(ArchiveInfo archive, ArchiveEntry entry, ArchivePassword? password, CancellationToken ct)
    {
        var ext = Path.GetExtension(entry.Path);
        PreviewResult Info(PreviewKind k, string msg) => new() { Kind = k, Message = msg, Size = entry.Size, Extension = ext };
        if (entry.IsDirectory) return Info(PreviewKind.None, "Folder");
        if (entry.IsSymbolicLink) return Info(PreviewKind.None, "Symbolic links are not previewed.");
        var isText = TextExt.Contains(ext); var isImage = ImageExt.Contains(ext);
        if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            return Info(PreviewKind.None, "PDF preview is not available (no PDF viewer component is bundled). Use \"Open with default app\" to view it.");
        if (!isText && !isImage) return Info(PreviewKind.None, "No preview is available for this file type.");
        if (entry.IsEncrypted && password is null) return Info(PreviewKind.Error, "This entry is encrypted. Enter the archive password to preview it.");
        if (isImage && entry.Size > MaxImageBytes) return Info(PreviewKind.TooLarge, $"The image is larger than the {MaxImageBytes / 1024 / 1024} MB preview limit.");
        var engine = _archives.Engines.FirstOrDefault(e => e.Name == archive.EngineName && e.IsAvailable) ?? _archives.Engines.First(e => e.IsAvailable && e.CanRead(archive.Format));
        var limit = isImage ? MaxImageBytes : MaxTextBytes;
        using var ms = new MemoryStream();
        var truncated = false;
        try
        {
            try { await engine.ReadEntryAsync(archive, entry, password, ms, limit, ct).ConfigureAwait(false); }
            catch (LimitExceededException) when (isText) { truncated = true; }
            catch (IOException ex) when (ex.InnerException is LimitExceededException || ex is IOException && ms.Length >= limit) { truncated = true; }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.Warning(ex, "Preview failed for {Entry}", entry.Name);
            return Info(PreviewKind.Error, ErrorMapper.Map(ex, ArchiveErrorKind.ExtractionFailed).Message);
        }
        if (isImage)
            return truncated ? Info(PreviewKind.TooLarge, "The image exceeds the preview limit.") : new PreviewResult { Kind = PreviewKind.Image, ImageBytes = ms.ToArray(), Size = entry.Size, Extension = ext };

        var bytes = ms.ToArray();
        if (bytes.AsSpan(0, Math.Min(bytes.Length, 4096)).Contains((byte)0) && !HasUtf16Bom(bytes))
            return Info(PreviewKind.None, "This file looks like binary data, so no text preview is shown.");
        var text = Decode(bytes);
        if (ext.Equals(".json", StringComparison.OrdinalIgnoreCase) && !truncated)
        {
            try { text = JsonSerializer.Serialize(JsonDocument.Parse(text).RootElement, new JsonSerializerOptions { WriteIndented = true }); }
            catch (JsonException) { /* show raw text when invalid JSON */ }
        }
        return new PreviewResult { Kind = PreviewKind.Text, Text = text, Size = entry.Size, Extension = ext, Truncated = truncated,
            Message = ext.StartsWith(".htm", StringComparison.OrdinalIgnoreCase) ? "HTML is shown as source text and is never rendered or executed." : null };
    }

    private static bool HasUtf16Bom(byte[] b) => b.Length >= 2 && (b[0] == 0xFF && b[1] == 0xFE || b[0] == 0xFE && b[1] == 0xFF);

    private static string Decode(byte[] b)
    {
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b, 2, b.Length - 2);
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2);
        try { return new UTF8Encoding(false, true).GetString(b); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(b); }
    }
}
