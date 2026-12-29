using AturArchive.Core.Abstractions;
using AturArchive.Core.Enums;
using AturArchive.Core.Exceptions;
using AturArchive.Core.Models;

namespace AturArchive.Tests.Integration;

public class RoundTripTests
{
    private static async Task<ExtractResult> RoundTrip(TestEnvironment env, ArchiveFormat format, string archiveName, Action<CreateRequest>? _ = null)
    {
        var src = env.MakeSampleTree();
        var archive = Path.Combine(env.Root, archiveName);
        await env.Archives.CreateAsync(new CreateRequest { OutputPath = archive, Format = format, Sources = new[] { src } }, null, default);
        Assert.True(File.Exists(archive));
        var info = await env.Archives.OpenAsync(archive, null, default);
        Assert.Equal(format, info.Format);
        var dest = env.Dir("out");
        var result = await env.Archives.ExtractAsync(info, env.Extract(archive, dest), null, default);
        Assert.True(result.Success, string.Join("; ", result.Failures.Select(f => f.Message)));
        TestEnvironment.AssertTreesEqual(src, Path.Combine(dest, "src"));
        return result;
    }

    [Theory]
    [InlineData(ArchiveFormat.Zip, "t.zip")]
    [InlineData(ArchiveFormat.SevenZip, "t.7z")]
    [InlineData(ArchiveFormat.Tar, "t.tar")]
    [InlineData(ArchiveFormat.TarGz, "t.tar.gz")]
    [InlineData(ArchiveFormat.TarBz2, "t.tar.bz2")]
    public async Task Create_and_extract_roundtrip_with_unicode_nested_and_empty_folders(ArchiveFormat f, string name)
    {
        using var env = new TestEnvironment();
        await RoundTrip(env, f, name);
    }

    [Fact]
    public async Task Gzip_and_Bzip2_compress_single_file_and_multi_file_is_refused()
    {
        using var env = new TestEnvironment();
        var src = env.MakeSampleTree();
        var file = Path.Combine(src, "docs", "a.txt");
        foreach (var (fmt, name) in new[] { (ArchiveFormat.GZip, "a.txt.gz"), (ArchiveFormat.BZip2, "a.txt.bz2") })
        {
            var arc = Path.Combine(env.Root, name);
            await env.Archives.CreateAsync(new CreateRequest { OutputPath = arc, Format = fmt, Sources = new[] { file } }, null, default);
            var info = await env.Archives.OpenAsync(arc, null, default);
            var dest = env.Dir("o-" + fmt);
            var r = await env.Archives.ExtractAsync(info, env.Extract(arc, dest), null, default);
            Assert.True(r.Success);
            var extracted = Directory.GetFiles(dest, "*", SearchOption.AllDirectories).Single();
            Assert.Equal(TestEnvironment.Hash(file), TestEnvironment.Hash(extracted));
            var ex = await Assert.ThrowsAsync<ArchiveException>(() => env.Archives.CreateAsync(
                new CreateRequest { OutputPath = Path.Combine(env.Root, "m" + name), Format = fmt, Sources = new[] { src }, OverwriteExisting = true }, null, default));
            Assert.Equal(ArchiveErrorKind.UnsupportedOperation, ex.Kind);
            Assert.False(File.Exists(Path.Combine(env.Root, "m" + name)));
        }
    }

    [Theory]
    [InlineData(CompressionLevel.Store)]
    [InlineData(CompressionLevel.Fastest)]
    [InlineData(CompressionLevel.Maximum)]
    public async Task Zip_levels_work_and_store_is_not_smaller(CompressionLevel level)
    {
        using var env = new TestEnvironment();
        var src = env.MakeSampleTree();
        var arc = Path.Combine(env.Root, $"l-{level}.zip");
        await env.Archives.CreateAsync(new CreateRequest { OutputPath = arc, Format = ArchiveFormat.Zip, Sources = new[] { src }, Level = level }, null, default);
        var info = await env.Archives.OpenAsync(arc, null, default);
        var big = info.Entries.Single(e => e.Path.EndsWith("a.txt"));
        if (level == CompressionLevel.Store) Assert.True(big.PackedSize >= big.Size); else Assert.True(big.PackedSize < big.Size);
        var report = await env.Archives.TestAsync(info, null, null, default);
        Assert.Equal(TestStatus.Verified, report.Status);
    }

    [Fact]
    public async Task Sevenzip_store_level_and_methods_create_readable_archives()
    {
        using var env = new TestEnvironment();
        var src = env.MakeSampleTree();
        var supported = env.Archives.GetCreateCapabilities(ArchiveFormat.SevenZip).Levels;
        foreach (var (level, method) in new[] { (CompressionLevel.Store, CompressionMethod.Default), (CompressionLevel.Ultra, CompressionMethod.LZMA2), (CompressionLevel.Fast, CompressionMethod.LZMA) })
        {
            if (!supported.Contains(level)) continue; // Store needs the 7-Zip engine; it is never offered otherwise
            var arc = Path.Combine(env.Root, $"m-{level}-{method}.7z");
            await env.Archives.CreateAsync(new CreateRequest { OutputPath = arc, Format = ArchiveFormat.SevenZip, Sources = new[] { src }, Level = level, Method = method }, null, default);
            var info = await env.Archives.OpenAsync(arc, null, default);
            var dest = env.Dir("o-" + level);
            Assert.True((await env.Archives.ExtractAsync(info, env.Extract(arc, dest), null, default)).Success);
            TestEnvironment.AssertTreesEqual(src, Path.Combine(dest, "src"));
        }
    }

    [Fact]
    public async Task Preserve_structure_off_flattens_files_and_never_overwrites_duplicates()
    {
        using var env = new TestEnvironment();
        var src = env.MakeSampleTree();
        File.WriteAllText(Path.Combine(src, "docs", "root.txt"), "duplicate name");
        var arc = Path.Combine(env.Root, "flat.tar");
        await env.Archives.CreateAsync(new CreateRequest { OutputPath = arc, Format = ArchiveFormat.Tar, Sources = new[] { src }, PreserveFolderStructure = false }, null, default);
        var info = await env.Archives.OpenAsync(arc, null, default);
        Assert.All(info.Entries, e => Assert.DoesNotContain('/', e.Path));
        Assert.Equal(5, info.Entries.Count(e => e.Name.StartsWith("root")) + 3);
    }

    [Fact]
    public async Task Extract_without_folder_structure_and_selected_subfolder_only()
    {
        using var env = new TestEnvironment();
        var src = env.MakeSampleTree();
        var arc = Path.Combine(env.Root, "t.zip");
        await env.Archives.CreateAsync(new CreateRequest { OutputPath = arc, Format = ArchiveFormat.Zip, Sources = new[] { src } }, null, default);
        var info = await env.Archives.OpenAsync(arc, null, default);

        var flat = env.Dir("flat");
        await env.Archives.ExtractAsync(info, env.Extract(arc, flat, o => o.PreserveStructure = false), null, default);
        Assert.True(File.Exists(Path.Combine(flat, "b.csv")));
        Assert.True(File.Exists(Path.Combine(flat, "root.txt")));

        var sel = env.Dir("sel");
        await env.Archives.ExtractAsync(info, env.Extract(arc, sel, null, new[] { "src/docs" }), null, default);
        Assert.True(File.Exists(Path.Combine(sel, "src", "docs", "deep", "b.csv")));
        Assert.False(File.Exists(Path.Combine(sel, "src", "root.txt")));

        var rel = env.Dir("rel");
        await env.Archives.ExtractAsync(info, env.Extract(arc, rel, o => o.StripPrefix = "src/docs", new[] { "src/docs/deep" }), null, default);
        Assert.True(File.Exists(Path.Combine(rel, "deep", "b.csv")));
    }

    [Fact]
    public async Task Large_file_streams_without_loading_into_memory_and_roundtrips()
    {
        using var env = new TestEnvironment();
        var src = env.Dir("big");
        var big = Path.Combine(src, "big.bin");
        var rnd = new Random(42); var buf = new byte[1 << 20];
        using (var fs = File.Create(big)) for (var i = 0; i < 96; i++) { rnd.NextBytes(buf.AsSpan(0, 4096)); fs.Write(buf, 0, buf.Length); } // 96 MB, mostly compressible
        var arc = Path.Combine(env.Root, "big.zip");
        await env.Archives.CreateAsync(new CreateRequest { OutputPath = arc, Format = ArchiveFormat.Zip, Sources = new[] { big } }, null, default);
        var info = await env.Archives.OpenAsync(arc, null, default);
        var dest = env.Dir("bigout");
        var progress = new List<OperationProgress>();
        var allocBefore = GC.GetTotalAllocatedBytes(true);
        var r = await env.Archives.ExtractAsync(info, env.Extract(arc, dest), new Progress<OperationProgress>(progress.Add), default);
        var allocated = GC.GetTotalAllocatedBytes(true) - allocBefore;
        Assert.True(r.Success);
        Assert.Equal(TestEnvironment.Hash(big), TestEnvironment.Hash(Path.Combine(dest, "big.bin")));
        Assert.True(allocated < 64L * 1024 * 1024, $"allocated {allocated / 1024 / 1024} MB while extracting a 96 MB file: it must be streamed");
        await Task.Delay(100);
    }

    [Fact]
    public async Task Progress_reports_files_bytes_and_completes()
    {
        using var env = new TestEnvironment();
        var src = env.MakeSampleTree();
        var arc = Path.Combine(env.Root, "p.zip");
        var created = new List<OperationProgress>();
        await env.Archives.CreateAsync(new CreateRequest { OutputPath = arc, Format = ArchiveFormat.Zip, Sources = new[] { src } }, new SyncProgress<OperationProgress>(created.Add), default);
        Assert.NotEmpty(created);
        var info = await env.Archives.OpenAsync(arc, null, default);
        var list = new List<OperationProgress>();
        await env.Archives.ExtractAsync(info, env.Extract(arc, env.Dir("po")), new SyncProgress<OperationProgress>(list.Add), default);
        var last = list.Last();
        Assert.Equal(info.FileCount, last.TotalFiles);
        Assert.Equal(1.0, last.OverallFraction, 2);
        Assert.Contains(list, p => p.CurrentEntry != null);
    }

    [Fact]
    public async Task Creating_over_existing_archive_requires_explicit_overwrite()
    {
        using var env = new TestEnvironment();
        var src = env.MakeSampleTree();
        var arc = Path.Combine(env.Root, "t.zip");
        var req = new CreateRequest { OutputPath = arc, Format = ArchiveFormat.Zip, Sources = new[] { src } };
        await env.Archives.CreateAsync(req, null, default);
        var ex = await Assert.ThrowsAsync<ArchiveException>(() => env.Archives.CreateAsync(req, null, default));
        Assert.Equal(ArchiveErrorKind.FileExists, ex.Kind);
        await env.Archives.CreateAsync(new CreateRequest { OutputPath = arc, Format = ArchiveFormat.Zip, Sources = new[] { src }, OverwriteExisting = true }, null, default);
    }

    [Fact]
    public async Task Cancellation_stops_extraction_and_leaves_no_partial_files()
    {
        using var env = new TestEnvironment();
        var src = env.Dir("cbig");
        var rnd = new Random(1);
        for (var i = 0; i < 6; i++) { var b = new byte[8 << 20]; rnd.NextBytes(b); File.WriteAllBytes(Path.Combine(src, $"f{i}.bin"), b); }
        var arc = Path.Combine(env.Root, "c.zip");
        await env.Archives.CreateAsync(new CreateRequest { OutputPath = arc, Format = ArchiveFormat.Zip, Sources = new[] { src }, Level = CompressionLevel.Store }, null, default);
        var info = await env.Archives.OpenAsync(arc, null, default);
        using var cts = new CancellationTokenSource();
        var dest = env.Dir("cout");
        var progress = new SyncProgress<OperationProgress>(p => { if (p.FilesProcessed >= 1) cts.Cancel(); });
        var r = await env.Archives.ExtractAsync(info, env.Extract(arc, dest), progress, cts.Token);
        Assert.True(r.WasCancelled);
        Assert.True(Directory.GetFiles(dest, "*", SearchOption.AllDirectories).Count() < 6);
        Assert.Empty(Directory.GetFiles(dest, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Cancellation_during_creation_removes_the_partial_archive()
    {
        using var env = new TestEnvironment();
        var src = env.Dir("cc");
        var rnd = new Random(2);
        for (var i = 0; i < 4; i++) { var b = new byte[8 << 20]; rnd.NextBytes(b); File.WriteAllBytes(Path.Combine(src, $"f{i}.bin"), b); }
        var arc = Path.Combine(env.Root, "cc.zip");
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress<OperationProgress>(p => { if (p.FilesProcessed >= 1) cts.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => env.Archives.CreateAsync(new CreateRequest { OutputPath = arc, Format = ArchiveFormat.Zip, Sources = new[] { src } }, progress, cts.Token));
        Assert.False(File.Exists(arc));
        Assert.Empty(Directory.GetFiles(env.Root, "*.tmp"));
    }

    [Fact]
    public async Task Unrecognized_and_missing_files_give_clear_errors()
    {
        using var env = new TestEnvironment();
        var junk = Path.Combine(env.Root, "junk.zip"); File.WriteAllText(junk, "this is not an archive at all");
        var ex = await Assert.ThrowsAsync<UnsupportedFormatException>(() => env.Archives.OpenAsync(junk, null, default));
        Assert.Equal(ArchiveErrorKind.UnsupportedFormat, ex.Kind);
        var missing = await Assert.ThrowsAsync<ArchiveException>(() => env.Archives.OpenAsync(Path.Combine(env.Root, "nope.zip"), null, default));
        Assert.Equal(ArchiveErrorKind.InvalidArchive, missing.Kind);
    }
}

/// <summary>Synchronous IProgress so assertions don't race with the thread pool.</summary>
public sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}
