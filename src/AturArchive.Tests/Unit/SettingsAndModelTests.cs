using AturArchive.Core.Abstractions;
using AturArchive.Core.Enums;
using AturArchive.Core.Models;
using AturArchive.Infrastructure.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace AturArchive.Tests.Unit;

public class SettingsAndModelTests
{
    [Fact]
    public void Settings_persist_and_reload_from_json()
    {
        using var env = new TestEnvironment();
        var s = env.Settings.Current.Clone();
        s.Theme = ThemeMode.Dark; s.UiScale = 1.25; s.DefaultFormat = ArchiveFormat.SevenZip; s.DefaultOverwrite = OverwriteMode.Rename;
        s.MaxFileCount = 1234; s.DefaultExtractionFolder = env.Dir("out");
        env.Settings.Save(s);

        var fresh = new SettingsService(env.Services.GetRequiredService<AturArchive.Infrastructure.Storage.AppPaths>(), new LoggerConfiguration().CreateLogger());
        Assert.Equal(ThemeMode.Dark, fresh.Current.Theme);
        Assert.Equal(1.25, fresh.Current.UiScale);
        Assert.Equal(ArchiveFormat.SevenZip, fresh.Current.DefaultFormat);
        Assert.Equal(OverwriteMode.Rename, fresh.Current.DefaultOverwrite);
        Assert.Equal(1234, fresh.Current.MaxFileCount);
        Assert.Contains("\"Theme\": \"Dark\"", File.ReadAllText(fresh.SettingsFilePath));
    }

    [Fact]
    public void Invalid_settings_are_rejected_and_not_saved()
    {
        using var env = new TestEnvironment();
        var s = env.Settings.Current.Clone();
        s.UiScale = 9; s.MaxFileCount = 0; s.BufferSizeKb = 1; s.DefaultExtractionFolder = "relative/path";
        var errors = env.Settings.Validate(s);
        Assert.True(errors.Count >= 4);
        Assert.Throws<ArgumentException>(() => env.Settings.Save(s));
        Assert.False(File.Exists(env.Settings.SettingsFilePath));
    }

    [Fact]
    public void Older_partial_json_with_unknown_fields_still_loads_with_defaults()
    {
        using var env = new TestEnvironment();
        File.WriteAllText(env.Settings.SettingsFilePath, "{ \"Theme\": \"Light\", \"SomeFutureSetting\": 5, \"UiScale\": 99 }");
        env.Settings.Reload();
        Assert.Equal(ThemeMode.Light, env.Settings.Current.Theme);
        Assert.Equal(1.0, env.Settings.Current.UiScale);          // invalid value repaired
        Assert.True(env.Settings.Current.PreserveFolderStructure); // missing value defaulted
    }

    [Fact]
    public void Corrupt_settings_file_falls_back_to_defaults_and_keeps_backup()
    {
        using var env = new TestEnvironment();
        File.WriteAllText(env.Settings.SettingsFilePath, "{ not json");
        env.Settings.Reload();
        Assert.Equal(new AppSettings().Theme, env.Settings.Current.Theme);
        Assert.True(File.Exists(env.Settings.SettingsFilePath + ".corrupt"));
    }

    [Fact]
    public void Reset_restores_defaults()
    {
        using var env = new TestEnvironment();
        var s = env.Settings.Current.Clone(); s.Theme = ThemeMode.Dark; env.Settings.Save(s);
        env.Settings.ResetToDefaults();
        Assert.Equal(ThemeMode.System, env.Settings.Current.Theme);
    }

    [Fact]
    public void Recent_archives_persist_remove_and_clear()
    {
        using var env = new TestEnvironment();
        var r = env.Services.GetRequiredService<AturArchive.Core.Interfaces.IRecentArchivesService>();
        r.Add("C:\\a.zip", ArchiveFormat.Zip); r.Add("C:\\b.7z", ArchiveFormat.SevenZip); r.Add("C:\\A.zip", ArchiveFormat.Zip);
        Assert.Equal(2, r.Items.Count);
        Assert.Equal("C:\\A.zip", r.Items[0].Path);
        var again = new RecentArchivesService(env.Services.GetRequiredService<AturArchive.Infrastructure.Storage.AppPaths>(), new LoggerConfiguration().CreateLogger());
        Assert.Equal(2, again.Items.Count);
        r.Remove("C:\\b.7z"); Assert.Single(r.Items);
        r.Clear(); Assert.Empty(r.Items);
    }

    [Fact]
    public void Password_is_masked_and_wiped()
    {
        var pw = new ArchivePassword("S3cret!");
        Assert.Equal("***", pw.ToString());
        Assert.DoesNotContain("S3cret", $"{pw}");
        Assert.Equal("S3cret!", pw.Reveal());
        var clone = pw.Clone();
        pw.Clear();
        Assert.True(pw.IsCleared);
        Assert.Throws<ObjectDisposedException>(() => pw.Reveal());
        Assert.Equal("S3cret!", clone.Reveal());
        Assert.Null(ArchivePassword.FromNullable(""));
    }

    [Fact]
    public void Capabilities_only_offer_supported_options()
    {
        using var env = new TestEnvironment();
        var zip = env.Archives.GetCreateCapabilities(ArchiveFormat.Zip);
        Assert.Contains(CompressionLevel.Store, zip.Levels);
        Assert.Contains(CompressionLevel.Maximum, zip.Levels);
        Assert.False(env.Archives.GetCreateCapabilities(ArchiveFormat.Tar).SupportsPassword);
        Assert.False(env.Archives.GetCreateCapabilities(ArchiveFormat.GZip).SupportsPassword);
        Assert.True(env.Archives.GetCreateCapabilities(ArchiveFormat.GZip).SingleFileOnly);
        Assert.False(env.Archives.GetCreateCapabilities(ArchiveFormat.Rar).IsAvailable);   // RAR creation is not offered
        Assert.False(env.Archives.GetCreateCapabilities(ArchiveFormat.Cab).IsAvailable);
        var sevenZipAvailable = TestEnvironment.SevenZipPath != null;
        Assert.Equal(sevenZipAvailable, zip.SupportsPassword);
        Assert.Equal(sevenZipAvailable, env.Archives.GetCreateCapabilities(ArchiveFormat.SevenZip).SupportsFileNameEncryption);
    }

    [Fact]
    public void Excluded_extensions_and_hidden_files_are_filtered()
    {
        using var env = new TestEnvironment();
        var src = env.MakeSampleTree();
        File.WriteAllText(Path.Combine(src, "skip.TMP"), "x"); File.WriteAllText(Path.Combine(src, "keep.txt"), "x");
        var req = new CreateRequest { OutputPath = Path.Combine(src, "out.zip"), Format = ArchiveFormat.Zip, Sources = new[] { src }, ExcludedExtensions = new[] { ".tmp", "csv" } };
        var names = Infrastructure.Services.SourceEnumerator.Enumerate(req).Select(f => f.EntryName).ToList();
        Assert.Contains("src/keep.txt", names);
        Assert.DoesNotContain("src/skip.TMP", names);
        Assert.DoesNotContain(names, n => n.EndsWith(".csv"));
        Assert.Contains("src/empty", names); // empty directories are preserved
    }

    [Fact]
    public void Destination_validation_rejects_invalid_targets()
    {
        using var env = new TestEnvironment();
        var zip = Path.Combine(env.Root, "t.zip");
        var src = env.MakeSampleTree();
        env.Archives.CreateAsync(new CreateRequest { OutputPath = zip, Format = ArchiveFormat.Zip, Sources = new[] { src } }, null, default).GetAwaiter().GetResult();
        var info = env.Archives.OpenAsync(zip, null, default).GetAwaiter().GetResult();
        var ex = Assert.Throws<AturArchive.Core.Exceptions.ArchiveException>(() =>
            env.Archives.ExtractAsync(info, env.Extract(zip, "bad\0path"), null, default).GetAwaiter().GetResult());
        Assert.Equal(ArchiveErrorKind.InvalidDestination, ex.Kind);
    }
}
