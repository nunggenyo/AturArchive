using AturArchive.Core.Abstractions;
using AturArchive.Core.Enums;
using AturArchive.Core.Exceptions;
using AturArchive.Core.Models;

namespace AturArchive.Tests.Integration;

/// <summary>RAR / RAR5 (real samples), passwords, split volumes, modification and preview.</summary>
public class EngineFeatureTests
{
    [Theory]
    [InlineData("Rar.rar", ArchiveFormat.Rar)]
    [InlineData("Rar5.rar", ArchiveFormat.Rar5)]
    public async Task Rar_and_Rar5_open_list_extract_and_test(string fixture, ArchiveFormat format)
    {
        using var env = new TestEnvironment();
        var path = TestEnvironment.Fixture(fixture);
        var info = await env.Archives.OpenAsync(path, null, default);
        Assert.Equal(format, info.Format);
        Assert.Equal(3, info.FileCount);
        Assert.Contains(info.Entries, e => e.Path == "тест.txt" || e.Path.EndsWith("тест.txt"));
        var dest = env.Dir("rar");
        var r = await env.Archives.ExtractAsync(info, env.Extract(path, dest), null, default);
        Assert.True(r.Success, string.Join(";", r.Failures.Select(f => f.Message)));
        Assert.Equal(3, Directory.GetFiles(dest, "*", SearchOption.AllDirectories).Length);
        Assert.Equal(40372, new FileInfo(Path.Combine(dest, "jpg", "test.jpg")).Length);
        var report = await env.Archives.TestAsync(info, null, null, default);
        Assert.Equal(TestStatus.Verified, report.Status);
    }

    [Theory]
    [InlineData("Rar.encrypted_filesAndHeader.rar")]
    [InlineData("Rar5.encrypted_filesAndHeader.rar")]
    public async Task Encrypted_rar_requires_password_rejects_wrong_one_and_opens_with_right_one(string fixture)
    {
        using var env = new TestEnvironment();
        var path = TestEnvironment.Fixture(fixture);
        await Assert.ThrowsAsync<PasswordRequiredException>(() => env.Archives.OpenAsync(path, null, default));
        using (var wrong = new ArchivePassword("wrong"))
            await Assert.ThrowsAsync<WrongPasswordException>(() => env.Archives.OpenAsync(path, wrong, default));
        using var ok = new ArchivePassword("test");
        var info = await env.Archives.OpenAsync(path, ok, default);
        Assert.Equal(3, info.FileCount);
        var dest = env.Dir("e");
        var r = await env.Archives.ExtractAsync(info, env.Extract(path, dest, null, null, ok), null, default);
        Assert.True(r.Success);
        Assert.Equal(40372, new FileInfo(Path.Combine(dest, "jpg", "test.jpg")).Length);
    }

    [Theory]
    [InlineData("Rar.multi.part01.rar")]
    [InlineData("Rar5.multi.part01.rar")]
    public async Task Multi_volume_rar_is_extracted_and_missing_part_is_reported(string first)
    {
        using var env = new TestEnvironment();
        var prefix = first[..^"part01.rar".Length];
        var dir = env.Dir("mv");
        foreach (var f in Directory.GetFiles(Path.GetDirectoryName(TestEnvironment.Fixture(first))!, prefix + "part*.rar")) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
        var info = await env.Archives.OpenAsync(Path.Combine(dir, first), null, default);
        Assert.True(info.IsMultiVolume);
        Assert.Equal(6, info.VolumePaths.Count);
        var dest = env.Dir("mvout");
        var r = await env.Archives.ExtractAsync(info, env.Extract(info.FilePath, dest), null, default);
        Assert.True(r.Success);
        Assert.NotEmpty(Directory.GetFiles(dest, "*", SearchOption.AllDirectories));

        File.Delete(Path.Combine(dir, prefix + "part03.rar"));
        var ex = await Assert.ThrowsAsync<MissingVolumeException>(() => env.Archives.OpenAsync(Path.Combine(dir, first), null, default));
        Assert.Contains("part03", string.Join(",", ex.MissingVolumes));
    }

    [RequiresSevenZipFact]
    public async Task Split_7z_fixture_is_extracted_with_7zip_and_missing_volume_is_reported()
    {
        using var env = new TestEnvironment();
        var dir = env.Dir("sp");
        foreach (var f in Directory.GetFiles(Path.GetDirectoryName(TestEnvironment.Fixture("Original.7z.001"))!, "Original.7z.00*")) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
        var info = await env.Archives.OpenAsync(Path.Combine(dir, "Original.7z.001"), null, default);
        Assert.True(info.IsMultiVolume); Assert.Equal("7-Zip", info.EngineName);
        var r = await env.Archives.ExtractAsync(info, env.Extract(info.FilePath, env.Dir("spo")), null, default);
        Assert.True(r.Success, string.Join(";", r.Failures.Select(f => f.Message)));
        Assert.NotEmpty(Directory.GetFiles(env.Dir("spo"), "*", SearchOption.AllDirectories));
        Assert.Equal(TestStatus.Verified, (await env.Archives.TestAsync(info, null, null, default)).Status);

        File.Delete(Path.Combine(dir, "Original.7z.004"));
        Assert.Contains("Original.7z.004", (await Assert.ThrowsAsync<MissingVolumeException>(() => env.Archives.OpenAsync(Path.Combine(dir, "Original.7z.001"), null, default))).MissingVolumes);
    }

    [RequiresSevenZipFact]
    public async Task Created_split_archive_roundtrips_and_requires_all_volumes()
    {
        using var env = new TestEnvironment();
        var src = env.Dir("spsrc"); var rnd = new Random(7); var b = new byte[3 << 20]; rnd.NextBytes(b);
        File.WriteAllBytes(Path.Combine(src, "r.bin"), b);
        var arc = Path.Combine(env.Root, "split.7z");
        await env.Archives.CreateAsync(new CreateRequest { OutputPath = arc, Format = ArchiveFormat.SevenZip, Sources = new[] { Path.Combine(src, "r.bin") }, SplitSizeBytes = 1 << 20 }, null, default);
        Assert.True(File.Exists(arc + ".001")); Assert.True(File.Exists(arc + ".002")); Assert.False(File.Exists(arc));
        var info = await env.Archives.OpenAsync(arc + ".001", null, default);
        var dest = env.Dir("splitout");
        Assert.True((await env.Archives.ExtractAsync(info, env.Extract(info.FilePath, dest), null, default)).Success);
        Assert.Equal(TestEnvironment.Hash(Path.Combine(src, "r.bin")), TestEnvironment.Hash(Path.Combine(dest, "r.bin")));
        File.Delete(arc + ".003");
        await Assert.ThrowsAsync<MissingVolumeException>(() => env.Archives.OpenAsync(arc + ".001", null, default));
    }

    [RequiresSevenZipFact]
    public async Task Zip_and_7z_with_AES256_password_roundtrip_and_wrong_password_is_rejected()
    {
        using var env = new TestEnvironment();
        var src = env.MakeSampleTree();
        foreach (var (fmt, name, hideNames) in new[] { (ArchiveFormat.Zip, "p.zip", false), (ArchiveFormat.SevenZip, "p.7z", false), (ArchiveFormat.SevenZip, "ph.7z", true) })
        {
            var arc = Path.Combine(env.Root, name);
            using (var pw = new ArchivePassword("Passw0rd-Secret_42"))
                await env.Archives.CreateAsync(new CreateRequest { OutputPath = arc, Format = fmt, Sources = new[] { src }, Password = pw.Clone(), EncryptFileNames = hideNames }, null, default);

            if (hideNames)
                await Assert.ThrowsAsync<PasswordRequiredException>(() => env.Archives.OpenAsync(arc, null, default)); // names are hidden
            else
            {
                var plain = await env.Archives.OpenAsync(arc, null, default);
                Assert.True(plain.HasEncryptedEntries);
                var rep = await env.Archives.TestAsync(plain, null, null, default);
                Assert.Equal(TestStatus.PartiallyVerified, rep.Status);      // never "verified" when entries cannot be checked
                Assert.True(rep.NotVerifiable > 0);
                await Assert.ThrowsAsync<PasswordRequiredException>(() => env.Archives.ExtractAsync(plain, env.Extract(arc, env.Dir("nop-" + name)), null, default));
            }
            using (var bad = new ArchivePassword("nope"))
                await Assert.ThrowsAsync<WrongPasswordException>(() => env.Archives.OpenAsync(arc, bad, default));

            using var good = new ArchivePassword("Passw0rd-Secret_42");
            var info = await env.Archives.OpenAsync(arc, good, default);
            var dest = env.Dir("pout-" + name);
            var r = await env.Archives.ExtractAsync(info, env.Extract(arc, dest, null, null, good), null, default);
            Assert.True(r.Success, string.Join(";", r.Failures.Select(f => f.Message)));
            TestEnvironment.AssertTreesEqual(src, Path.Combine(dest, "src"));
            Assert.Equal(TestStatus.Verified, (await env.Archives.TestAsync(info, good, null, default)).Status);
        }
    }

    [RequiresSevenZipFact]
    public async Task Zip_AES_created_by_7zip_is_readable_by_the_managed_engine()
    {
        using var env = new TestEnvironment();
        var src = env.MakeSampleTree();
        var arc = Path.Combine(env.Root, "x.zip");
        using var pw = new ArchivePassword("secret");
        await env.Archives.CreateAsync(new CreateRequest { OutputPath = arc, Format = ArchiveFormat.Zip, Sources = new[] { src }, Password = pw.Clone() }, null, default);
        var sc = env.Archives.Engines.First(e => e.Name == "SharpCompress");
        var info = await sc.OpenAsync(arc, ArchiveFormat.Zip, pw, default);
        Assert.True(info.HasEncryptedEntries);
        await Assert.ThrowsAsync<WrongPasswordException>(() => sc.OpenAsync(arc, ArchiveFormat.Zip, new ArchivePassword("bad"), default));
        var rep = await sc.TestAsync(info, pw, null, default);
        Assert.Equal(TestStatus.Verified, rep.Status);
    }

    [Fact]
    public async Task Existing_7z_AES_fixture_requires_password()
    {
        using var env = new TestEnvironment();
        var path = TestEnvironment.Fixture("7Zip.LZMA2.Aes.7z");
        ArchiveInfo info;
        try { info = await env.Archives.OpenAsync(path, null, default); }
        catch (PasswordRequiredException) { return; } // engines without 7-Zip cannot tell encrypted headers from damage and ask for a password
        Assert.True(info.HasEncryptedEntries);
        var rep = await env.Archives.TestAsync(info, null, null, default);
        Assert.NotEqual(TestStatus.Verified, rep.Status);
    }

    [Fact]
    public async Task Zip_can_have_files_added_and_deleted_in_place()
    {
        using var env = new TestEnvironment();
        var src = env.MakeSampleTree();
        var arc = Path.Combine(env.Root, "m.zip");
        await env.Archives.CreateAsync(new CreateRequest { OutputPath = arc, Format = ArchiveFormat.Zip, Sources = new[] { src } }, null, default);
        var info = await env.Archives.OpenAsync(arc, null, default);
        Assert.True(env.Archives.CanModifyDirectly(info));
        var extra = Path.Combine(env.Root, "extra.txt"); File.WriteAllText(extra, "added later");
        await env.Archives.ModifyAsync(info, new ModifyRequest { ArchivePath = arc, Operation = ModifyOperation.Add, Sources = new[] { extra }, TargetFolder = "src/docs" }, null, default);
        info = await env.Archives.OpenAsync(arc, null, default);
        Assert.Contains(info.Entries, e => e.Path == "src/docs/extra.txt");
        await env.Archives.ModifyAsync(info, new ModifyRequest { ArchivePath = arc, Operation = ModifyOperation.Delete, EntryPaths = new[] { "src/docs/deep", "src/root.txt" } }, null, default);
        info = await env.Archives.OpenAsync(arc, null, default);
        Assert.DoesNotContain(info.Entries, e => e.Path.StartsWith("src/docs/deep") || e.Path == "src/root.txt");
        Assert.Contains(info.Entries, e => e.Path == "src/docs/a.txt");
        Assert.False(File.Exists(arc + ".atur-backup"));
    }

    [RequiresSevenZipFact]
    public async Task Sevenzip_engine_renames_and_deletes_in_place()
    {
        using var env = new TestEnvironment();
        var src = env.MakeSampleTree();
        var arc = Path.Combine(env.Root, "m.7z");
        await env.Archives.CreateAsync(new CreateRequest { OutputPath = arc, Format = ArchiveFormat.SevenZip, Sources = new[] { src } }, null, default);
        var info = await env.Archives.OpenAsync(arc, null, default);
        await env.Archives.ModifyAsync(info, new ModifyRequest { ArchivePath = arc, Operation = ModifyOperation.Rename, EntryPaths = new[] { "src/root.txt" }, NewName = "renamed.txt" }, null, default);
        info = await env.Archives.OpenAsync(arc, null, default);
        Assert.Contains(info.Entries, e => e.Path == "src/renamed.txt"); Assert.DoesNotContain(info.Entries, e => e.Path == "src/root.txt");
        await env.Archives.ModifyAsync(info, new ModifyRequest { ArchivePath = arc, Operation = ModifyOperation.Delete, EntryPaths = new[] { "src/docs" } }, null, default);
        info = await env.Archives.OpenAsync(arc, null, default);
        Assert.DoesNotContain(info.Entries, e => e.Path.StartsWith("src/docs/"));
    }

    [Fact]
    public async Task Rar_cannot_be_modified_directly_and_rebuild_workflow_converts_it_without_touching_the_original()
    {
        using var env = new TestEnvironment();
        var rar = Path.Combine(env.Root, "orig.rar"); File.Copy(TestEnvironment.Fixture("Rar5.rar"), rar);
        var before = TestEnvironment.Hash(rar);
        var info = await env.Archives.OpenAsync(rar, null, default);
        Assert.False(env.Archives.CanModifyDirectly(info));
        var req = new ModifyRequest { ArchivePath = rar, Operation = ModifyOperation.Delete, EntryPaths = new[] { "jpg" } };
        var ex = await Assert.ThrowsAsync<ArchiveException>(() => env.Archives.ModifyAsync(info, req, null, default));
        Assert.True(ex.SuggestRebuild);
        var rebuilt = Path.Combine(env.Root, "rebuilt.zip");
        await env.Archives.RebuildAsync(info, req, rebuilt, ArchiveFormat.Zip, null, null, default);
        var ri = await env.Archives.OpenAsync(rebuilt, null, default);
        Assert.DoesNotContain(ri.Entries, e => e.Path.StartsWith("jpg"));
        Assert.Contains(ri.Entries, e => e.Path == "exe/test.exe");
        Assert.Equal(before, TestEnvironment.Hash(rar));
    }

    [Fact]
    public async Task Preview_returns_bounded_text_images_and_graceful_messages()
    {
        using var env = new TestEnvironment();
        var src = env.Dir("pv");
        File.WriteAllText(Path.Combine(src, "a.json"), "{\"a\":1}");
        File.WriteAllText(Path.Combine(src, "big.log"), new string('x', 2_500_000));
        File.WriteAllBytes(Path.Combine(src, "bin.txt"), new byte[] { 1, 2, 0, 3, 0, 0 });
        File.WriteAllText(Path.Combine(src, "doc.pdf"), "%PDF");
        File.WriteAllBytes(Path.Combine(src, "p.png"), Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
        var arc = Path.Combine(env.Root, "pv.zip");
        await env.Archives.CreateAsync(new CreateRequest { OutputPath = arc, Format = ArchiveFormat.Zip, Sources = new[] { src } }, null, default);
        var info = await env.Archives.OpenAsync(arc, null, default);
        var pv = (AturArchive.Core.Interfaces.IPreviewService)env.Services.GetService(typeof(AturArchive.Core.Interfaces.IPreviewService))!;
        PreviewResult Get(string n) => pv.PreviewAsync(info, info.Entries.Single(e => e.Name == n), null, default).GetAwaiter().GetResult();
        Assert.Contains("\"a\": 1", Get("a.json").Text);
        var log = Get("big.log"); Assert.True(log.Truncated); Assert.Equal(1_048_576, log.Text!.Length);
        Assert.Equal(PreviewKind.None, Get("bin.txt").Kind);
        Assert.Equal(PreviewKind.None, Get("doc.pdf").Kind);
        Assert.Equal(PreviewKind.Image, Get("p.png").Kind);
    }
}

public class SevenZipPasswordLimitTests
{
    [RequiresSevenZipFact]
    public async Task Non_ascii_passwords_are_refused_clearly_by_the_7zip_engine_instead_of_failing_silently()
    {
        using var env = new TestEnvironment();
        var src = env.MakeSampleTree();
        using var pw = new ArchivePassword("Pässw0rd");
        var ex = await Assert.ThrowsAsync<ArchiveException>(() => env.Archives.CreateAsync(new CreateRequest { OutputPath = Path.Combine(env.Root, "u.zip"), Format = ArchiveFormat.Zip, Sources = new[] { src }, Password = pw.Clone() }, null, default));
        Assert.Equal(ArchiveErrorKind.UnsupportedOperation, ex.Kind);
        Assert.DoesNotContain("Pässw0rd", ex.Message);
        Assert.False(File.Exists(Path.Combine(env.Root, "u.zip")));
    }
}
