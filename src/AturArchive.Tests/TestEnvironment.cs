using AturArchive.Core.Interfaces;
using AturArchive.Core.Models;
using AturArchive.Infrastructure;
using AturArchive.Infrastructure.ArchiveEngines;
using AturArchive.Infrastructure.Services;
using AturArchive.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace AturArchive.Tests;

/// <summary>Isolated sandbox: own settings folder, own temp folder, never touches real user files.</summary>
public sealed class TestEnvironment : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "atur-tests-" + Guid.NewGuid().ToString("N")[..10]);
    public ServiceProvider Services { get; }
    public IArchiveService Archives => Services.GetRequiredService<IArchiveService>();
    public IArchiveSecurityService Security => Services.GetRequiredService<IArchiveSecurityService>();
    public ISettingsService Settings => Services.GetRequiredService<ISettingsService>();

    public static string? SevenZipPath => SevenZipLocator.Find(null);
    public static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "TestArchives", name);

    public TestEnvironment()
    {
        Directory.CreateDirectory(Root);
        var sc = new ServiceCollection();
        sc.AddAturInfrastructure(Path.Combine(Root, "appdata"));
        Services = sc.BuildServiceProvider();
    }

    public string Dir(string name) { var d = Path.Combine(Root, name); Directory.CreateDirectory(d); return d; }

    /// <summary>Creates a small deterministic tree: root.txt, docs/a.txt, docs/deep/b.csv, ünï/файл.txt and an empty folder.</summary>
    public string MakeSampleTree(string name = "src")
    {
        var d = Dir(name);
        File.WriteAllText(Path.Combine(d, "root.txt"), "root file");
        Directory.CreateDirectory(Path.Combine(d, "docs", "deep"));
        File.WriteAllText(Path.Combine(d, "docs", "a.txt"), new string('a', 5000));
        File.WriteAllText(Path.Combine(d, "docs", "deep", "b.csv"), "x,y\n1,2\n");
        Directory.CreateDirectory(Path.Combine(d, "ünï"));
        File.WriteAllText(Path.Combine(d, "ünï", "файл.txt"), "юникод");
        Directory.CreateDirectory(Path.Combine(d, "empty"));
        return d;
    }

    public ExtractRequest Extract(string archive, string dest, Action<ExtractOptions>? tweak = null, IReadOnlyList<string>? selected = null, AturArchive.Core.Abstractions.ArchivePassword? pw = null)
    {
        var o = Settings.Current.ToExtractOptions();
        o.Overwrite = AturArchive.Core.Enums.OverwriteMode.Always;
        tweak?.Invoke(o);
        return new ExtractRequest { ArchivePath = archive, DestinationRoot = dest, Options = o, SelectedPaths = selected, Password = pw };
    }

    public static string Hash(string file) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));

    public static void AssertTreesEqual(string expected, string actual, bool includeEmptyDirs = true)
    {
        var e = Directory.GetFiles(expected, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(expected, f)).OrderBy(x => x).ToList();
        var a = Directory.GetFiles(actual, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(actual, f)).OrderBy(x => x).ToList();
        Assert.Equal(e, a);
        foreach (var rel in e) Assert.Equal(Hash(Path.Combine(expected, rel)), Hash(Path.Combine(actual, rel)));
        if (includeEmptyDirs)
            foreach (var d in Directory.GetDirectories(expected, "*", SearchOption.AllDirectories))
                Assert.True(Directory.Exists(Path.Combine(actual, Path.GetRelativePath(expected, d))), "missing directory " + d);
    }

    public void Dispose()
    {
        Services.Dispose();
        try { Directory.Delete(Root, true); } catch (IOException) { /* temp */ }
    }
}

public sealed class RequiresSevenZipFactAttribute : FactAttribute
{
    public RequiresSevenZipFactAttribute()
    {
        if (TestEnvironment.SevenZipPath is null) Skip = "7-Zip executable not found (set ATUR_7Z_PATH or put 7z in tools/).";
    }
}
