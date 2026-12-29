using AturArchive.Core.Enums;
using AturArchive.Core.Exceptions;
using AturArchive.Core.Models;

namespace AturArchive.Tests.Integration;

public class OverwriteAndCorruptionTests
{
    private static async Task<(TestEnvironment env, string arc, ArchiveInfo info)> Prepare()
    {
        var env = new TestEnvironment();
        var src = env.Dir("s"); File.WriteAllText(Path.Combine(src, "f.txt"), "NEW CONTENT");
        File.SetLastWriteTime(Path.Combine(src, "f.txt"), DateTime.Now.AddDays(-1));
        var arc = Path.Combine(env.Root, "o.zip");
        await env.Archives.CreateAsync(new CreateRequest { OutputPath = arc, Format = ArchiveFormat.Zip, Sources = new[] { Path.Combine(src, "f.txt") } }, null, default);
        return (env, arc, await env.Archives.OpenAsync(arc, null, default));
    }

    private static string Existing(TestEnvironment env, DateTime? time = null)
    {
        var d = env.Dir("dest"); var f = Path.Combine(d, "f.txt");
        File.WriteAllText(f, "OLD CONTENT"); if (time != null) File.SetLastWriteTime(f, time.Value);
        return d;
    }

    [Fact] public async Task Always_overwrites() { var (env, arc, info) = await Prepare(); using (env) { var d = Existing(env);
        await env.Archives.ExtractAsync(info, env.Extract(arc, d, o => o.Overwrite = OverwriteMode.Always), null, default);
        Assert.Equal("NEW CONTENT", File.ReadAllText(Path.Combine(d, "f.txt"))); } }

    [Fact] public async Task Skip_keeps_existing() { var (env, arc, info) = await Prepare(); using (env) { var d = Existing(env);
        var r = await env.Archives.ExtractAsync(info, env.Extract(arc, d, o => o.Overwrite = OverwriteMode.Skip), null, default);
        Assert.Equal("OLD CONTENT", File.ReadAllText(Path.Combine(d, "f.txt"))); Assert.Equal(1, r.SkippedFiles); } }

    [Fact] public async Task Rename_keeps_both() { var (env, arc, info) = await Prepare(); using (env) { var d = Existing(env);
        await env.Archives.ExtractAsync(info, env.Extract(arc, d, o => o.Overwrite = OverwriteMode.Rename), null, default);
        Assert.Equal("OLD CONTENT", File.ReadAllText(Path.Combine(d, "f.txt")));
        Assert.Equal("NEW CONTENT", File.ReadAllText(Path.Combine(d, "f (1).txt"))); } }

    [Fact] public async Task OnlyIfNewer_skips_when_existing_is_newer() { var (env, arc, info) = await Prepare(); using (env) { var d = Existing(env, DateTime.Now);
        await env.Archives.ExtractAsync(info, env.Extract(arc, d, o => o.Overwrite = OverwriteMode.OnlyIfNewer), null, default);
        Assert.Equal("OLD CONTENT", File.ReadAllText(Path.Combine(d, "f.txt"))); } }

    [Fact] public async Task OnlyIfNewer_overwrites_when_archive_is_newer() { var (env, arc, info) = await Prepare(); using (env) { var d = Existing(env, DateTime.Now.AddYears(-1));
        await env.Archives.ExtractAsync(info, env.Extract(arc, d, o => o.Overwrite = OverwriteMode.OnlyIfNewer), null, default);
        Assert.Equal("NEW CONTENT", File.ReadAllText(Path.Combine(d, "f.txt"))); } }

    [Theory]
    [InlineData(ConflictDecision.Overwrite, "NEW CONTENT")]
    [InlineData(ConflictDecision.Skip, "OLD CONTENT")]
    [InlineData(ConflictDecision.SkipAll, "OLD CONTENT")]
    public async Task Ask_uses_the_resolver(ConflictDecision decision, string expected) { var (env, arc, info) = await Prepare(); using (env) { var d = Existing(env);
        ConflictInfo? seen = null;
        await env.Archives.ExtractAsync(info, env.Extract(arc, d, o => { o.Overwrite = OverwriteMode.Ask; o.ConflictResolver = c => { seen = c; return Task.FromResult(decision); }; }), null, default);
        Assert.NotNull(seen); Assert.Equal(Path.Combine(d, "f.txt"), seen!.ExistingPath);
        Assert.Equal(expected, File.ReadAllText(Path.Combine(d, "f.txt"))); } }

    [Fact] public async Task Ask_cancel_cancels_the_extraction() { var (env, arc, info) = await Prepare(); using (env) { var d = Existing(env);
        var r = await env.Archives.ExtractAsync(info, env.Extract(arc, d, o => { o.Overwrite = OverwriteMode.Ask; o.ConflictResolver = _ => Task.FromResult(ConflictDecision.Cancel); }), null, default);
        Assert.True(r.WasCancelled); Assert.Equal("OLD CONTENT", File.ReadAllText(Path.Combine(d, "f.txt"))); } }

    [Fact]
    public async Task Corrupted_entry_is_detected_by_crc_and_never_reported_as_verified()
    {
        var (env, arc, _) = await Prepare();
        using (env)
        {
            // rebuild with Store so the payload is visible, then flip one byte inside the stored data
            var stored = Path.Combine(env.Root, "stored.zip");
            await env.Archives.CreateAsync(new CreateRequest { OutputPath = stored, Format = ArchiveFormat.Zip, Sources = new[] { Path.Combine(env.Root, "s", "f.txt") }, Level = CompressionLevel.Store }, null, default);
            var bytes = File.ReadAllBytes(stored);
            var needle = System.Text.Encoding.ASCII.GetBytes("NEW CONTENT");
            var at = bytes.AsSpan().IndexOf(needle);
            Assert.True(at > 0, "stored payload not found");
            bytes[at + 3] ^= 0x20;
            var corrupted = Path.Combine(env.Root, "bad.zip");
            File.WriteAllBytes(corrupted, bytes);
            var info = await env.Archives.OpenAsync(corrupted, null, default);
            var report = await env.Archives.TestAsync(info, null, null, default);
            Assert.Equal(TestStatus.Failed, report.Status);
            Assert.True(report.Failed >= 1);
            Assert.NotEmpty(report.Errors);
            var r = await env.Archives.ExtractAsync(info, env.Extract(corrupted, env.Dir("cx")), null, default);
            Assert.False(r.Success);
            Assert.Empty(Directory.GetFiles(Path.Combine(env.Root, "cx"), "*", SearchOption.AllDirectories));
        }
    }

    [Fact]
    public async Task Truncated_archive_raises_a_corruption_error()
    {
        var (env, arc, _) = await Prepare();
        using (env)
        {
            var bytes = File.ReadAllBytes(arc);
            var cut = Path.Combine(env.Root, "cut.zip");
            File.WriteAllBytes(cut, bytes[..(bytes.Length / 2)]);
            var ex = await Assert.ThrowsAnyAsync<ArchiveException>(() => env.Archives.OpenAsync(cut, null, default));
            Assert.Contains(ex.Kind, new[] { ArchiveErrorKind.Corrupted, ArchiveErrorKind.InvalidArchive, ArchiveErrorKind.UnsupportedFormat });
        }
    }

    [Fact]
    public async Task Locked_destination_file_is_reported_and_other_files_still_extract()
    {
        using var env = new TestEnvironment();
        if (!OperatingSystem.IsWindows()) { await Task.CompletedTask; return; } // share-mode locking is a Windows behaviour
        var src = env.MakeSampleTree();
        var arc = Path.Combine(env.Root, "l.zip");
        await env.Archives.CreateAsync(new CreateRequest { OutputPath = arc, Format = ArchiveFormat.Zip, Sources = new[] { src } }, null, default);
        var info = await env.Archives.OpenAsync(arc, null, default);
        var dest = env.Dir("lock"); Directory.CreateDirectory(Path.Combine(dest, "src"));
        using var locked = new FileStream(Path.Combine(dest, "src", "root.txt"), FileMode.Create, FileAccess.Write, FileShare.None);
        var r = await env.Archives.ExtractAsync(info, env.Extract(arc, dest), null, default);
        Assert.Single(r.Failures);
        Assert.True(File.Exists(Path.Combine(dest, "src", "docs", "a.txt")));
    }
}
