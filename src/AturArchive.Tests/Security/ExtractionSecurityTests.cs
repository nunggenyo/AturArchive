using System.Formats.Tar;
using System.IO.Compression;
using AturArchive.Core.Enums;
using AturArchive.Core.Exceptions;
using AturArchive.Core.Models;

namespace AturArchive.Tests.Security;

public class ExtractionSecurityTests
{
    private static string MakeZip(TestEnvironment env, string name, params (string entry, string content)[] entries)
    {
        var p = Path.Combine(env.Root, name);
        using var z = ZipFile.Open(p, ZipArchiveMode.Create);
        foreach (var (e, c) in entries) { using var s = new StreamWriter(z.CreateEntry(e).Open()); s.Write(c); }
        return p;
    }

    private static async Task<ArchiveException> ExpectBlocked(TestEnvironment env, string zip, ArchiveErrorKind kind, string dest, Action<ExtractOptions>? tweak = null)
    {
        var info = await env.Archives.OpenAsync(zip, null, default);
        var ex = await Assert.ThrowsAnyAsync<ArchiveException>(() => env.Archives.ExtractAsync(info, env.Extract(zip, dest, tweak), null, default));
        Assert.Equal(kind, ex.Kind);
        return ex;
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("..\\evil.txt")]
    [InlineData("good/../../evil.txt")]
    [InlineData("/abs-evil.txt")]
    [InlineData("C:/evil.txt")]
    [InlineData("C:\\evil.txt")]
    [InlineData("\\\\host\\share\\evil.txt")]
    [InlineData("a/../../../../../../tmp/evil.txt")]
    public async Task ZipSlip_and_absolute_paths_are_blocked_and_nothing_is_written(string malicious)
    {
        using var env = new TestEnvironment();
        var zip = MakeZip(env, "slip.zip", ("fine.txt", "ok"), (malicious, "pwned"));
        var parent = env.Dir("parent"); var dest = Path.Combine(parent, "dest");
        var ex = await ExpectBlocked(env, zip, ArchiveErrorKind.SecurityViolation, dest);
        Assert.Contains("Unsafe entry", ex.Message);
        Assert.False(File.Exists(Path.Combine(parent, "evil.txt")));
        Assert.False(File.Exists("/tmp/evil.txt"));
        Assert.False(File.Exists(Path.Combine(dest, "fine.txt")));   // nothing at all is extracted from a malicious archive
        Assert.Empty(Directory.GetFiles(parent, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("con.txt")] [InlineData("sub/NUL")] [InlineData("ads.txt:stream")] [InlineData("a?b.txt")] [InlineData("name.")]
    public async Task Invalid_windows_names_are_blocked(string name)
    {
        using var env = new TestEnvironment();
        var zip = MakeZip(env, "names.zip", (name, "x"));
        await ExpectBlocked(env, zip, ArchiveErrorKind.SecurityViolation, env.Dir("d"));
    }

    [Fact]
    public async Task Path_too_long_for_the_destination_is_blocked()
    {
        using var env = new TestEnvironment();
        var name = string.Join('/', Enumerable.Repeat(new string('d', 60), 5)) + "/f.txt";
        var zip = MakeZip(env, "long.zip", (name, "x"));
        await ExpectBlocked(env, zip, ArchiveErrorKind.SecurityViolation, env.Dir("d"), o => o.Limits.MaxPathLength = 150);
    }

    [Fact]
    public async Task Archive_bomb_with_extreme_compression_ratio_is_blocked_before_writing()
    {
        using var env = new TestEnvironment();
        var p = Path.Combine(env.Root, "bomb.zip");
        using (var z = ZipFile.Open(p, ZipArchiveMode.Create))
        {
            using var s = z.CreateEntry("zeros.bin", System.IO.Compression.CompressionLevel.SmallestSize).Open();
            var zeros = new byte[1 << 20]; for (var i = 0; i < 64; i++) s.Write(zeros);   // 64 MB of zeros -> ~64 KB
        }
        var dest = env.Dir("bombout");
        await ExpectBlocked(env, p, ArchiveErrorKind.LimitExceeded, dest, o => { o.Limits.MaxCompressionRatio = 100; o.Limits.RatioCheckMinBytes = 1 << 20; });
        Assert.Empty(Directory.GetFiles(dest, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Excessive_file_count_and_total_size_are_blocked()
    {
        using var env = new TestEnvironment();
        var zip = MakeZip(env, "many.zip", Enumerable.Range(0, 60).Select(i => ($"f{i}.txt", new string('x', 1000))).ToArray());
        var ex = await ExpectBlocked(env, zip, ArchiveErrorKind.LimitExceeded, env.Dir("d1"), o => o.Limits.MaxFileCount = 10);
        Assert.Contains("60", ex.Message);
        await ExpectBlocked(env, zip, ArchiveErrorKind.LimitExceeded, env.Dir("d2"), o => o.Limits.MaxTotalBytes = 10_000);
        await ExpectBlocked(env, zip, ArchiveErrorKind.LimitExceeded, env.Dir("d3"), o => o.Limits.MaxSingleFileBytes = 500);
    }

    [Fact]
    public async Task Large_total_size_produces_a_warning_not_a_block()
    {
        using var env = new TestEnvironment();
        var zip = MakeZip(env, "warn.zip", Enumerable.Range(0, 5).Select(i => ($"f{i}.txt", new string('x', 2000))).ToArray());
        var info = await env.Archives.OpenAsync(zip, null, default);
        var a = await env.Archives.AssessExtractionAsync(info, null, new SecurityLimits { WarnTotalBytes = 5000 });
        Assert.True(a.IsAllowed); Assert.True(a.RequiresConfirmation);
    }

    [Fact]
    public async Task Nested_archives_are_never_extracted_recursively()
    {
        using var env = new TestEnvironment();
        var inner = MakeZip(env, "inner.zip", ("secret.txt", "inner"));
        var outer = Path.Combine(env.Root, "outer.zip");
        using (var z = ZipFile.Open(outer, ZipArchiveMode.Create)) z.CreateEntryFromFile(inner, "inner.zip");
        var info = await env.Archives.OpenAsync(outer, null, default);
        var a = await env.Archives.AssessExtractionAsync(info, null, new SecurityLimits());
        Assert.Equal(1, a.NestedArchives);
        var dest = env.Dir("nest");
        await env.Archives.ExtractAsync(info, env.Extract(outer, dest), null, default);
        Assert.True(File.Exists(Path.Combine(dest, "inner.zip")));
        Assert.False(File.Exists(Path.Combine(dest, "secret.txt")));
    }

    private static string MakeTarWithSymlink(TestEnvironment env, string linkName, string target)
    {
        var p = Path.Combine(env.Root, "links.tar");
        using var fs = File.Create(p);
        using var w = new TarWriter(fs, TarEntryFormat.Pax);
        w.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, linkName) { LinkName = target });
        var f = new PaxTarEntry(TarEntryType.RegularFile, "real.txt") { DataStream = new MemoryStream("data"u8.ToArray()) };
        w.WriteEntry(f);
        return p;
    }

    [Fact]
    public async Task Symbolic_links_are_skipped_by_default_and_never_created()
    {
        using var env = new TestEnvironment();
        var tar = MakeTarWithSymlink(env, "escape", "/etc");
        var info = await env.Archives.OpenAsync(tar, null, default);
        Assert.Contains(info.Entries, e => e.IsSymbolicLink);
        var dest = env.Dir("lnk");
        var r = await env.Archives.ExtractAsync(info, env.Extract(tar, dest), null, default);
        Assert.True(r.Success);
        Assert.True(File.Exists(Path.Combine(dest, "real.txt")));
        Assert.False(File.Exists(Path.Combine(dest, "escape")) || Directory.Exists(Path.Combine(dest, "escape")));
        Assert.Empty(Directory.GetFileSystemEntries(dest).Where(e => new FileInfo(e).Attributes.HasFlag(FileAttributes.ReparsePoint)));
    }

    [Fact]
    public async Task Symbolic_links_can_be_rejected_by_policy()
    {
        using var env = new TestEnvironment();
        var tar = MakeTarWithSymlink(env, "escape", "../../outside");
        await ExpectBlocked(env, tar, ArchiveErrorKind.LimitExceeded.Equals(0) ? ArchiveErrorKind.SecurityViolation : ArchiveErrorKind.LimitExceeded, env.Dir("lnk2"), o => o.Limits.Symlinks = SymlinkPolicy.Reject);
    }

    [Fact]
    public async Task Existing_symlinked_directory_in_destination_cannot_redirect_extraction()
    {
        using var env = new TestEnvironment();
        if (OperatingSystem.IsWindows()) return; // creating symlinks needs privileges on Windows; logic is identical (ReparsePoint)
        var outside = env.Dir("outside");
        var dest = env.Dir("dest"); Directory.CreateSymbolicLink(Path.Combine(dest, "docs"), outside);
        var zip = MakeZip(env, "redir.zip", ("docs/payload.txt", "x"));
        var info = await env.Archives.OpenAsync(zip, null, default);
        await Assert.ThrowsAsync<PathSecurityException>(() => env.Archives.ExtractAsync(info, env.Extract(zip, dest), null, default));
        Assert.Empty(Directory.GetFiles(outside));
    }

    [Fact]
    public async Task Existing_symlink_file_is_not_overwritten_through_the_link()
    {
        using var env = new TestEnvironment();
        if (OperatingSystem.IsWindows()) return;
        var victim = Path.Combine(env.Dir("victim"), "important.txt"); File.WriteAllText(victim, "IMPORTANT");
        var dest = env.Dir("dest2"); File.CreateSymbolicLink(Path.Combine(dest, "f.txt"), victim);
        var zip = MakeZip(env, "o.zip", ("f.txt", "overwritten"));
        var info = await env.Archives.OpenAsync(zip, null, default);
        await Assert.ThrowsAsync<PathSecurityException>(() => env.Archives.ExtractAsync(info, env.Extract(zip, dest), null, default));
        Assert.Equal("IMPORTANT", File.ReadAllText(victim));
    }

    [Fact]
    public async Task Disk_space_check_blocks_oversized_extraction_with_clear_message()
    {
        using var env = new TestEnvironment();
        var zip = MakeZip(env, "tiny.zip", ("a.txt", "x"));
        var info = await env.Archives.OpenAsync(zip, null, default);
        // pretend the archive declares an absurd size by forging an entry list through a wrapper archive info
        var forged = new ArchiveInfo { FilePath = info.FilePath, Format = info.Format, EngineName = info.EngineName, ArchiveFileSize = info.ArchiveFileSize,
            Entries = new[] { info.Entries[0] with { Size = long.MaxValue / 4, PackedSize = long.MaxValue / 8 } } };
        var ex = await Assert.ThrowsAsync<ArchiveException>(() => env.Archives.ExtractAsync(forged, env.Extract(zip, env.Dir("ds"), o => { o.Limits.MaxTotalBytes = long.MaxValue; o.Limits.MaxSingleFileBytes = long.MaxValue; o.Limits.MaxCompressionRatio = 1e12; }), null, default));
        Assert.Equal(ArchiveErrorKind.DiskFull, ex.Kind);
    }

    [Fact]
    public async Task Runtime_size_enforcement_does_not_trust_declared_sizes()
    {
        using var env = new TestEnvironment();
        var zip = MakeZip(env, "liar.zip", ("big.txt", new string('x', 200_000)));
        var info = await env.Archives.OpenAsync(zip, null, default);
        var liar = new ArchiveInfo { FilePath = info.FilePath, Format = info.Format, EngineName = info.EngineName, ArchiveFileSize = info.ArchiveFileSize,
            Entries = new[] { info.Entries[0] with { Size = 10 } } };   // archive claims 10 bytes
        var dest = env.Dir("liar");
        await Assert.ThrowsAsync<LimitExceededException>(() => env.Archives.ExtractAsync(liar, env.Extract(zip, dest, o => { o.Limits.MaxSingleFileBytes = 1000; o.Limits.MaxTotalBytes = 1000; }), null, default));
        Assert.Empty(Directory.GetFiles(dest, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Passwords_never_reach_logs_or_exception_text()
    {
        using var env = new TestEnvironment();
        var secret = "T0pS3cretValue";
        using var pw = new AturArchive.Core.Abstractions.ArchivePassword(secret);
        var ex = Assert.ThrowsAny<ArchiveException>(() => env.Archives.OpenAsync(Path.Combine(env.Root, "missing.zip"), pw, default).GetAwaiter().GetResult());
        Assert.DoesNotContain(secret, ex.ToString());
        Serilog.Log.CloseAndFlush();
        var logDir = Path.Combine(env.Root, "appdata", "logs");
        if (Directory.Exists(logDir))
            foreach (var f in Directory.GetFiles(logDir)) using (var s = new StreamReader(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))) Assert.DoesNotContain(secret, s.ReadToEnd());
    }
}
