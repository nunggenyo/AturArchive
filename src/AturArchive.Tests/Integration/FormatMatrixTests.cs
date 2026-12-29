using System.Diagnostics;
using AturArchive.Core.Enums;
using AturArchive.Core.Exceptions;
using AturArchive.Core.Models;

namespace AturArchive.Tests.Integration;

/// <summary>Verifies every format that is advertised as readable is actually opened, extracted and tested.</summary>
public class FormatMatrixTests
{
    [RequiresSevenZipFact]
    public async Task Cab_is_read_through_the_7zip_engine()
    {
        using var env = new TestEnvironment();
        var cab = TestEnvironment.Fixture("sample.cab");
        var info = await env.Archives.OpenAsync(cab, null, default);
        Assert.Equal(ArchiveFormat.Cab, info.Format); Assert.Equal("7-Zip", info.EngineName);
        Assert.Contains(info.Entries, e => e.Path == "dir1/file1" && e.Size == 60);
        var dest = env.Dir("cab");
        var r = await env.Archives.ExtractAsync(info, env.Extract(cab, dest), null, default);
        Assert.True(r.Success, string.Join(";", r.Failures.Select(f => f.Message)));
        Assert.Equal(60, new FileInfo(Path.Combine(dest, "dir1", "file1")).Length);
        Assert.Equal(78, new FileInfo(Path.Combine(dest, "dir2", "file2")).Length);
        Assert.Equal(TestStatus.Verified, (await env.Archives.TestAsync(info, null, null, default)).Status);
    }

    [RequiresSevenZipFact]
    public async Task Iso_is_read_through_the_7zip_engine_and_links_are_not_extracted()
    {
        using var env = new TestEnvironment();
        var iso = TestEnvironment.Fixture("joliet.iso");
        var info = await env.Archives.OpenAsync(iso, null, default);
        Assert.Equal(ArchiveFormat.Iso, info.Format);
        var dest = env.Dir("iso");
        var r = await env.Archives.ExtractAsync(info, env.Extract(iso, dest), null, default);
        Assert.True(r.Success, string.Join(";", r.Failures.Select(f => f.Message)));
        Assert.True(File.Exists(Path.Combine(dest, "long-joliet-file-name.textfile")));
        Assert.Empty(Directory.GetFileSystemEntries(dest).Where(p => new FileInfo(p).Attributes.HasFlag(FileAttributes.ReparsePoint)));
    }

    [Fact]
    public async Task Cab_without_7zip_is_reported_honestly_as_unsupported()
    {
        using var env = new TestEnvironment();
        if (TestEnvironment.SevenZipPath != null) { await Task.CompletedTask; return; }
        var ex = await Assert.ThrowsAsync<UnsupportedFormatException>(() => env.Archives.OpenAsync(TestEnvironment.Fixture("sample.cab"), null, default));
        Assert.Contains("7-Zip", ex.Message);
    }

    private static void Run7z(string exe, string workDir, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { WorkingDirectory = workDir, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!; p.StandardOutput.ReadToEnd(); p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    [RequiresSevenZipFact]
    public async Task Xz_and_tar_xz_files_produced_by_7zip_are_read_by_the_managed_engine()
    {
        using var env = new TestEnvironment();
        var work = env.Dir("xz"); File.WriteAllText(Path.Combine(work, "note.txt"), "xz payload");
        Run7z(TestEnvironment.SevenZipPath!, work, "a", "-txz", "note.txt.xz", "note.txt");
        var info = await env.Archives.OpenAsync(Path.Combine(work, "note.txt.xz"), null, default);
        Assert.Equal(ArchiveFormat.XZ, info.Format); Assert.Equal("SharpCompress", info.EngineName);
        var dest = env.Dir("xzout");
        var r = await env.Archives.ExtractAsync(info, env.Extract(info.FilePath, dest), null, default);
        Assert.True(r.Success, string.Join(";", r.Failures.Select(f => f.Message)));
        Assert.Equal("xz payload", File.ReadAllText(Directory.GetFiles(dest).Single()));
        Assert.Equal(TestStatus.Verified, (await env.Archives.TestAsync(info, null, null, default)).Status);

        var src = env.MakeSampleTree("xzsrc");
        Run7z(TestEnvironment.SevenZipPath!, env.Root, "a", "-ttar", Path.Combine(work, "t.tar"), "xzsrc");
        Run7z(TestEnvironment.SevenZipPath!, work, "a", "-txz", "t.tar.xz", "t.tar");
        var tinfo = await env.Archives.OpenAsync(Path.Combine(work, "t.tar.xz"), null, default);
        Assert.Equal(ArchiveFormat.TarXz, tinfo.Format);
        var tdest = env.Dir("txzout");
        Assert.True((await env.Archives.ExtractAsync(tinfo, env.Extract(tinfo.FilePath, tdest), null, default)).Success);
        TestEnvironment.AssertTreesEqual(src, Path.Combine(tdest, "xzsrc"));
    }

    [RequiresSevenZipFact]
    public async Task Split_zip_created_by_7zip_roundtrips()
    {
        using var env = new TestEnvironment();
        var src = env.Dir("szs"); var b = new byte[2500000]; new Random(3).NextBytes(b); File.WriteAllBytes(Path.Combine(src, "z.bin"), b);
        var arc = Path.Combine(env.Root, "sp.zip");
        await env.Archives.CreateAsync(new CreateRequest { OutputPath = arc, Format = ArchiveFormat.Zip, Sources = new[] { Path.Combine(src, "z.bin") }, SplitSizeBytes = 1_000_000 }, null, default);
        Assert.True(File.Exists(arc + ".001"));
        var info = await env.Archives.OpenAsync(arc + ".001", null, default);
        Assert.True(info.IsMultiVolume);
        var dest = env.Dir("szo");
        Assert.True((await env.Archives.ExtractAsync(info, env.Extract(info.FilePath, dest), null, default)).Success);
        Assert.Equal(TestEnvironment.Hash(Path.Combine(src, "z.bin")), TestEnvironment.Hash(Path.Combine(dest, "z.bin")));
    }
}
