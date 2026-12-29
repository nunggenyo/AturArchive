using System.IO.Compression;
using System.Text.RegularExpressions;
using AturArchive.Core.Enums;
using AturArchive.Core.Interfaces;

namespace AturArchive.Infrastructure.Services;

/// <summary>Detects formats from magic bytes first (never trusting extensions alone) and recognizes multi-volume sets.</summary>
public sealed partial class ArchiveFormatDetector : IArchiveFormatDetector
{
    private static readonly string[] KnownExtensions =
    {
        ".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".bz2", ".tbz2", ".tbz", ".xz", ".txz", ".cab", ".iso", ".001", ".z01", ".r00", ".jar", ".cbz", ".cbr"
    };

    public bool IsKnownArchiveExtension(string path) => KnownExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public ArchiveFormat Detect(string path)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();
        var magic = DetectMagic(path);
        if (magic == ArchiveFormat.GZip && (name.EndsWith(".tar.gz") || name.EndsWith(".tgz") || GZipContainsTar(path))) return ArchiveFormat.TarGz;
        if (magic == ArchiveFormat.BZip2 && (name.EndsWith(".tar.bz2") || name.EndsWith(".tbz2") || name.EndsWith(".tbz"))) return ArchiveFormat.TarBz2;
        if (magic == ArchiveFormat.XZ && (name.EndsWith(".tar.xz") || name.EndsWith(".txz"))) return ArchiveFormat.TarXz;
        if (magic != ArchiveFormat.Unknown) return magic;
        // Extension fallback only when content gave no answer (e.g. empty/odd files).
        if (name.EndsWith(".tar")) return ArchiveFormat.Tar;
        return ArchiveFormat.Unknown;
    }

    private static ArchiveFormat DetectMagic(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[16];
            var n = fs.Read(head, 0, head.Length);
            if (n >= 4 && head[0] == 'P' && head[1] == 'K' && (head[2] is 3 or 5 or 7) && (head[3] is 4 or 6 or 8)) return ArchiveFormat.Zip;
            if (n >= 7 && head[0] == 'R' && head[1] == 'a' && head[2] == 'r' && head[3] == '!' && head[4] == 0x1A && head[5] == 0x07)
                return head[6] == 0x01 ? ArchiveFormat.Rar5 : ArchiveFormat.Rar;
            if (n >= 6 && head[0] == '7' && head[1] == 'z' && head[2] == 0xBC && head[3] == 0xAF && head[4] == 0x27 && head[5] == 0x1C) return ArchiveFormat.SevenZip;
            if (n >= 3 && head[0] == 0x1F && head[1] == 0x8B) return ArchiveFormat.GZip;
            if (n >= 3 && head[0] == 'B' && head[1] == 'Z' && head[2] == 'h') return ArchiveFormat.BZip2;
            if (n >= 6 && head[0] == 0xFD && head[1] == '7' && head[2] == 'z' && head[3] == 'X' && head[4] == 'Z' && head[5] == 0) return ArchiveFormat.XZ;
            if (n >= 4 && head[0] == 'M' && head[1] == 'S' && head[2] == 'C' && head[3] == 'F') return ArchiveFormat.Cab;
            if (fs.Length > 262 && HasAt(fs, 257, "ustar")) return ArchiveFormat.Tar;
            if (fs.Length > 0x8006 && HasAt(fs, 0x8001, "CD001")) return ArchiveFormat.Iso;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw; }
        return ArchiveFormat.Unknown;
    }

    private static bool HasAt(FileStream fs, long offset, string text)
    {
        fs.Position = offset;
        var buf = new byte[text.Length];
        return fs.Read(buf, 0, buf.Length) == buf.Length && System.Text.Encoding.ASCII.GetString(buf) == text;
    }

    private static bool GZipContainsTar(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            var buf = new byte[512];
            var read = 0;
            while (read < buf.Length) { var r = gz.Read(buf, read, buf.Length - read); if (r == 0) break; read += r; }
            return read >= 262 && System.Text.Encoding.ASCII.GetString(buf, 257, 5) == "ustar";
        }
        catch (InvalidDataException) { return false; }
    }

    [GeneratedRegex(@"^(?<base>.+)\.part(?<n>\d+)\.rar$", RegexOptions.IgnoreCase)] private static partial Regex RarPartRegex();
    [GeneratedRegex(@"^(?<base>.+)\.(?<ext>7z|zip|rar|tar|gz)\.(?<n>\d{3})$", RegexOptions.IgnoreCase)] private static partial Regex NumberedRegex();
    [GeneratedRegex(@"^(?<base>.+)\.[rs](?<n>\d{2})$", RegexOptions.IgnoreCase)] private static partial Regex OldRarRegex();
    [GeneratedRegex(@"^(?<base>.+)\.z(?<n>\d{2})$", RegexOptions.IgnoreCase)] private static partial Regex ZipSpanRegex();

    public VolumeSet? InspectVolumes(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
        var file = Path.GetFileName(path);
        string[] siblings;
        try { siblings = Directory.GetFiles(dir); } catch (IOException) { return null; }

        // RAR new style: name.part1.rar, name.part2.rar ...
        var m = RarPartRegex().Match(file);
        if (m.Success)
        {
            var width = m.Groups["n"].Length;
            var rx = new Regex("^" + Regex.Escape(m.Groups["base"].Value) + @"\.part(?<n>\d+)\.rar$", RegexOptions.IgnoreCase);
            return Build(dir, siblings, rx, "RAR multi-volume", n => $"{m.Groups["base"].Value}.part{n.ToString().PadLeft(width, '0')}.rar", 1);
        }
        m = NumberedRegex().Match(file);
        if (m.Success)
        {
            var rx = new Regex("^" + Regex.Escape(m.Groups["base"].Value + "." + m.Groups["ext"].Value) + @"\.(?<n>\d{3})$", RegexOptions.IgnoreCase);
            var ext = m.Groups["ext"].Value;
            return Build(dir, siblings, rx, $"Split {ext.ToUpperInvariant()}", n => $"{m.Groups["base"].Value}.{ext}.{n:000}", 1);
        }
        // RAR old style: name.rar + name.r00, r01...
        m = OldRarRegex().Match(file);
        var rarBase = m.Success ? m.Groups["base"].Value : file.EndsWith(".rar", StringComparison.OrdinalIgnoreCase) ? file[..^4] : null;
        if (rarBase != null && siblings.Any(s => Regex.IsMatch(Path.GetFileName(s), "^" + Regex.Escape(rarBase) + @"\.r\d{2}$", RegexOptions.IgnoreCase)))
        {
            var vols = new List<string> { Path.Combine(dir, rarBase + ".rar") };
            var missing = new List<string>();
            if (!File.Exists(vols[0])) { missing.Add(rarBase + ".rar"); }
            var existing = siblings.Where(s => Regex.IsMatch(Path.GetFileName(s), "^" + Regex.Escape(rarBase) + @"\.r\d{2}$", RegexOptions.IgnoreCase)).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
            var max = existing.Count;
            for (var i = 0; i < max; i++)
            {
                var expected = Path.Combine(dir, $"{rarBase}.r{i:00}");
                if (File.Exists(expected)) vols.Add(expected); else missing.Add(Path.GetFileName(expected));
            }
            return new VolumeSet(vols[0], vols, missing, "RAR multi-volume (old style)");
        }
        // Split ZIP: name.z01, name.z02 ... name.zip (last)
        m = ZipSpanRegex().Match(file);
        var zipBase = m.Success ? m.Groups["base"].Value : file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? file[..^4] : null;
        if (zipBase != null && siblings.Any(s => Regex.IsMatch(Path.GetFileName(s), "^" + Regex.Escape(zipBase) + @"\.z\d{2}$", RegexOptions.IgnoreCase)))
        {
            var parts = siblings.Where(s => Regex.IsMatch(Path.GetFileName(s), "^" + Regex.Escape(zipBase) + @"\.z\d{2}$", RegexOptions.IgnoreCase)).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
            var missing = new List<string>();
            for (var i = 1; i <= parts.Count; i++)
                if (!File.Exists(Path.Combine(dir, $"{zipBase}.z{i:00}"))) missing.Add($"{zipBase}.z{i:00}");
            var last = Path.Combine(dir, zipBase + ".zip");
            if (!File.Exists(last)) missing.Add(zipBase + ".zip");
            return new VolumeSet(parts[0], parts.Append(last).ToList(), missing, "Split ZIP (spanned)");
        }
        return null;
    }

    private static VolumeSet? Build(string dir, string[] siblings, Regex rx, string kind, Func<int, string> nameOf, int firstIndex)
    {
        var indexes = siblings.Select(s => rx.Match(Path.GetFileName(s))).Where(x => x.Success)
            .Select(x => int.Parse(x.Groups["n"].Value)).OrderBy(x => x).ToList();
        if (indexes.Count == 0) return null;
        var missing = new List<string>();
        var vols = new List<string>();
        for (var i = firstIndex; i <= indexes[^1]; i++)
        {
            var p = Path.Combine(dir, nameOf(i));
            if (File.Exists(p)) vols.Add(p); else missing.Add(nameOf(i));
        }
        var first = Path.Combine(dir, nameOf(firstIndex));
        return new VolumeSet(first, vols, missing, kind);
    }
}
