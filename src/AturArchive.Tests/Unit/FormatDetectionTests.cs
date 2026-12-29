using System.IO.Compression;
using AturArchive.Core.Enums;
using AturArchive.Infrastructure.Services;

namespace AturArchive.Tests.Unit;

public class FormatDetectionTests
{
    private readonly ArchiveFormatDetector _d = new();

    [Theory]
    [InlineData("Rar.rar", ArchiveFormat.Rar)]
    [InlineData("Rar5.rar", ArchiveFormat.Rar5)]
    [InlineData("Original.7z.001", ArchiveFormat.SevenZip)]
    [InlineData("7Zip.LZMA2.Aes.7z", ArchiveFormat.SevenZip)]
    public void Detects_real_fixtures_by_content(string fixture, ArchiveFormat expected) =>
        Assert.Equal(expected, _d.Detect(TestEnvironment.Fixture(fixture)));

    [Fact]
    public void Content_wins_over_wrong_extension()
    {
        using var env = new TestEnvironment();
        var p = Path.Combine(env.Root, "notazip.txt");
        using (var z = ZipFile.Open(p, ZipArchiveMode.Create)) z.CreateEntry("a.txt");
        Assert.Equal(ArchiveFormat.Zip, _d.Detect(p));
    }

    [Fact]
    public void Random_data_is_unknown()
    {
        using var env = new TestEnvironment();
        var p = Path.Combine(env.Root, "random.zip");
        File.WriteAllBytes(p, new byte[2000].Select((_, i) => (byte)(i * 31 % 251)).ToArray());
        Assert.Equal(ArchiveFormat.Unknown, _d.Detect(p));
    }

    [Fact]
    public async Task Detects_gzip_tar_gz_bzip2_and_tar_created_by_the_app()
    {
        using var env = new TestEnvironment();
        var src = env.MakeSampleTree();
        var single = Path.Combine(src, "root.txt");
        async Task<ArchiveFormat> Make(string name, ArchiveFormat f, string source)
        {
            var o = Path.Combine(env.Root, name);
            await env.Archives.CreateAsync(new AturArchive.Core.Models.CreateRequest { OutputPath = o, Format = f, Sources = new[] { source } }, null, default);
            return _d.Detect(o);
        }
        Assert.Equal(ArchiveFormat.TarGz, await Make("a.tar.gz", ArchiveFormat.TarGz, src));
        Assert.Equal(ArchiveFormat.TarBz2, await Make("a.tar.bz2", ArchiveFormat.TarBz2, src));
        Assert.Equal(ArchiveFormat.Tar, await Make("a.tar", ArchiveFormat.Tar, src));
        Assert.Equal(ArchiveFormat.GZip, await Make("root.txt.gz", ArchiveFormat.GZip, single));
        Assert.Equal(ArchiveFormat.BZip2, await Make("root.txt.bz2", ArchiveFormat.BZip2, single));
        Assert.Equal(ArchiveFormat.SevenZip, await Make("a.7z", ArchiveFormat.SevenZip, src));
        Assert.Equal(ArchiveFormat.Zip, await Make("a.zip", ArchiveFormat.Zip, src));
    }

    [Fact]
    public void Recognizes_multipart_sets_and_missing_volumes()
    {
        using var env = new TestEnvironment();
        var d = env.Dir("vols");
        foreach (var n in new[] { "x.part1.rar", "x.part2.rar", "x.part4.rar" }) File.WriteAllBytes(Path.Combine(d, n), new byte[10]);
        var set = _d.InspectVolumes(Path.Combine(d, "x.part1.rar"))!;
        Assert.Equal(new[] { "x.part3.rar" }, set.Missing);

        foreach (var n in new[] { "y.7z.001", "y.7z.002" }) File.WriteAllBytes(Path.Combine(d, n), new byte[10]);
        var s7 = _d.InspectVolumes(Path.Combine(d, "y.7z.001"))!;
        Assert.Empty(s7.Missing); Assert.Equal(2, s7.Volumes.Count); Assert.Contains("7Z", s7.Kind);

        foreach (var n in new[] { "z.rar", "z.r00", "z.r02" }) File.WriteAllBytes(Path.Combine(d, n), new byte[10]);
        var old = _d.InspectVolumes(Path.Combine(d, "z.rar"))!;
        Assert.Contains("z.r01", old.Missing);

        foreach (var n in new[] { "s.z01", "s.zip" }) File.WriteAllBytes(Path.Combine(d, n), new byte[10]);
        Assert.Equal("Split ZIP (spanned)", _d.InspectVolumes(Path.Combine(d, "s.zip"))!.Kind);
        Assert.Null(_d.InspectVolumes(Path.Combine(d, "plain.zip")));
    }
}
