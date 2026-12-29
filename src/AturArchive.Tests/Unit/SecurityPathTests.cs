using AturArchive.Core.Exceptions;
using AturArchive.Core.Models;
using AturArchive.Infrastructure.Security;

namespace AturArchive.Tests.Unit;

public class SecurityPathTests
{
    private readonly ArchiveSecurityService _s = new();
    private readonly SecurityLimits _l = new();

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("..\\..\\evil.txt")]
    [InlineData("a/../../b.txt")]
    [InlineData("a/b/../../../c")]
    [InlineData("/etc/passwd")]
    [InlineData("\\Windows\\system32\\x.dll")]
    [InlineData("C:\\Windows\\x.dll")]
    [InlineData("c:evil.txt")]
    [InlineData("\\\\server\\share\\x")]
    [InlineData("//server/share/x")]
    [InlineData("con.txt")]
    [InlineData("dir/NUL")]
    [InlineData("dir/aux.tar.gz")]
    [InlineData("COM1")]
    [InlineData("file.txt:hidden")]
    [InlineData("what?.txt")]
    [InlineData("star*.txt")]
    [InlineData("pipe|name")]
    [InlineData("trailing.")]
    [InlineData("trailing ")]
    [InlineData("bad\0name")]
    [InlineData("ctrl\u0007char")]
    public void Dangerous_paths_are_rejected(string path)
    {
        Assert.Throws<PathSecurityException>(() => _s.ValidateEntryPath(path, _l));
        Assert.False(_s.IsSafeEntryPath(path, out var reason));
        Assert.NotEmpty(reason);
    }

    [Theory]
    [InlineData("a.txt")]
    [InlineData("a/b/c.txt")]
    [InlineData("./a/b.txt")]
    [InlineData("dir with space/file name.txt")]
    [InlineData("ünï/файл.txt")]
    [InlineData("日本語/ファイル.txt")]
    [InlineData("a\\b\\c.txt")]
    [InlineData("folder/")]
    [InlineData("..hidden/file")]
    [InlineData("name..with..dots.txt")]
    public void Normal_paths_are_accepted(string path) => Assert.True(_s.IsSafeEntryPath(path, out _));

    [Fact]
    public void Segment_longer_than_255_is_rejected() =>
        Assert.Throws<PathSecurityException>(() => _s.ValidateEntryPath(new string('a', 256), _l));

    [Fact]
    public void Excessive_nesting_is_rejected()
    {
        var deep = string.Join('/', Enumerable.Repeat("d", 100)) + "/f.txt";
        Assert.Throws<PathSecurityException>(() => _s.ValidateEntryPath(deep, _l));
    }

    [Fact]
    public void ResolveDestination_stays_inside_root_and_canonicalizes()
    {
        var root = Path.Combine(Path.GetTempPath(), "atur-root-" + Guid.NewGuid().ToString("N")[..6]);
        var full = _s.ResolveDestination("a\\b/./c.txt", root, _l);
        Assert.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, full);
        Assert.EndsWith(Path.Combine("a", "b", "c.txt"), full);
    }

    [Fact]
    public void ResolveDestination_rejects_sibling_prefix_trick()
    {
        var root = Path.Combine(Path.GetTempPath(), "atur-x");
        Assert.Throws<PathSecurityException>(() => _s.ResolveDestination("../atur-x-evil/f.txt", root, _l));
    }

    [Fact]
    public void ResolveDestination_enforces_max_path_length()
    {
        var root = Path.Combine(Path.GetTempPath(), "atur-len");
        var name = string.Join('/', Enumerable.Repeat(new string('x', 50), 6)) + "/f.txt";
        Assert.Throws<PathSecurityException>(() => _s.ResolveDestination(name, root, new SecurityLimits { MaxPathLength = 120 }));
    }

    [Theory]
    [InlineData("a\\b\\c", "a/b/c")]
    [InlineData("./a//b/", "a/b")]
    [InlineData("/", "")]
    public void Normalize_entry_path(string raw, string expected) => Assert.Equal(expected, _s.NormalizeEntryPath(raw));
}
