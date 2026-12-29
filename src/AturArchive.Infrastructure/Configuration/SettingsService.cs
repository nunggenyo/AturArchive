using System.Text.Json;
using System.Text.Json.Serialization;
using AturArchive.Core.Enums;
using AturArchive.Core.Interfaces;
using AturArchive.Core.Models;
using AturArchive.Infrastructure.Storage;
using Serilog;

namespace AturArchive.Infrastructure.Configuration;

public sealed class SettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly AppPaths _paths;
    private readonly ILogger _log;
    private readonly object _lock = new();

    public AppSettings Current { get; private set; } = new();
    public event EventHandler? Changed;
    public string SettingsFilePath => _paths.SettingsFile;

    public SettingsService(AppPaths paths, ILogger log)
    {
        _paths = paths;
        _log = log;
        Reload();
    }

    public void Reload()
    {
        lock (_lock)
        {
            Current = Load();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private AppSettings Load()
    {
        var file = _paths.SettingsFile;
        if (!File.Exists(file)) return new AppSettings();
        try
        {
            var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file), JsonOptions) ?? new AppSettings();
            // Invalid persisted values are repaired individually instead of discarding the whole file.
            return Sanitize(loaded);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _log.Warning(ex, "Settings file could not be read; a backup is kept and defaults are used");
            try { File.Copy(file, file + ".corrupt", true); } catch (Exception copyEx) { _log.Warning(copyEx, "Could not back up corrupt settings"); }
            return new AppSettings();
        }
    }

    public IReadOnlyList<string> Validate(AppSettings s)
    {
        var errors = new List<string>();
        if (s.UiScale is < 0.75 or > 2.0) errors.Add("UI scale must be between 75% and 200%.");
        if (s.MaxExtractionSizeMb < 1) errors.Add("Maximum extraction size must be at least 1 MB.");
        if (s.MaxFileCount < 1) errors.Add("Maximum file count must be at least 1.");
        if (s.ThreadCount is < 0 or > 64) errors.Add("Thread count must be between 0 (automatic) and 64.");
        if (s.BufferSizeKb is < 4 or > 16384) errors.Add("Buffer size must be between 4 KB and 16384 KB.");
        if (s.DefaultSplitSizeMb < 0) errors.Add("Split size cannot be negative.");
        CheckFolder(s.DefaultExtractionFolder, "Default extraction folder", errors);
        CheckFolder(s.DefaultCreationFolder, "Default archive creation folder", errors);
        if (!string.IsNullOrWhiteSpace(s.SevenZipPath) && !File.Exists(s.SevenZipPath)) errors.Add("The configured 7-Zip executable does not exist.");
        if (!Enum.IsDefined(s.DefaultFormat) || s.DefaultFormat is ArchiveFormat.Unknown or ArchiveFormat.Rar or ArchiveFormat.Rar5 or ArchiveFormat.Cab or ArchiveFormat.Iso or ArchiveFormat.XZ or ArchiveFormat.TarXz)
            errors.Add("The default archive format cannot be created by Atur Archive.");
        return errors;
    }

    private static void CheckFolder(string path, string label, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) { errors.Add($"{label} contains invalid characters."); return; }
        if (!Path.IsPathRooted(path)) errors.Add($"{label} must be an absolute path.");
    }

    private static AppSettings Sanitize(AppSettings s)
    {
        var d = new AppSettings();
        if (s.UiScale is < 0.75 or > 2.0 || double.IsNaN(s.UiScale)) s.UiScale = d.UiScale;
        if (s.MaxExtractionSizeMb < 1) s.MaxExtractionSizeMb = d.MaxExtractionSizeMb;
        if (s.MaxFileCount < 1) s.MaxFileCount = d.MaxFileCount;
        if (s.ThreadCount is < 0 or > 64) s.ThreadCount = d.ThreadCount;
        if (s.BufferSizeKb is < 4 or > 16384) s.BufferSizeKb = d.BufferSizeKb;
        if (s.DefaultSplitSizeMb < 0) s.DefaultSplitSizeMb = 0;
        if (!Enum.IsDefined(s.Theme)) s.Theme = d.Theme;
        return s;
    }

    public void Save(AppSettings settings)
    {
        var errors = Validate(settings);
        if (errors.Count > 0) throw new ArgumentException(string.Join(Environment.NewLine, errors));
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_paths.SettingsFile)!);
            var tmp = _paths.SettingsFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions));
            File.Move(tmp, _paths.SettingsFile, true);
            Current = settings.Clone();
        }
        _log.Information("Settings saved");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ResetToDefaults() => Save(new AppSettings());
}
