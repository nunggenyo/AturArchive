using System.Collections.ObjectModel;
using System.Windows.Input;
using AturArchive.App.Services;
using AturArchive.Core.Abstractions;
using AturArchive.Core.Enums;
using AturArchive.Core.Interfaces;
using AturArchive.Core.Models;

namespace AturArchive.App.ViewModels;

public sealed record Choice<T>(T Value, string Label);

// ------------------------------------------------------------------ extract dialog
public sealed class ExtractDialogViewModel : ViewModelBase
{
    private readonly Func<string?, string?> _browse;
    private string _destination;
    private string? _error;

    public string ArchiveName { get; }
    public string ArchiveFolder { get; }
    public int SelectedCount { get; }
    public bool HasSelection => SelectedCount > 0;
    public bool SelectedOnly { get; set; }
    public bool OpenAfter { get; set; }
    public bool PreserveStructure { get; set; }
    public IReadOnlyList<Choice<OverwriteMode>> OverwriteChoices { get; } = new[]
    {
        new Choice<OverwriteMode>(OverwriteMode.Ask, "Ask every time"),
        new Choice<OverwriteMode>(OverwriteMode.Always, "Always overwrite"),
        new Choice<OverwriteMode>(OverwriteMode.Skip, "Skip existing files"),
        new Choice<OverwriteMode>(OverwriteMode.Rename, "Rename extracted files"),
        new Choice<OverwriteMode>(OverwriteMode.OnlyIfNewer, "Overwrite only if newer"),
    };
    public OverwriteMode Overwrite { get; set; }
    public string Destination { get => _destination; set { Set(ref _destination, value); Error = null; } }
    public string? Error { get => _error; private set => Set(ref _error, value); }
    public ICommand BrowseCommand { get; }
    public ICommand SameFolderCommand { get; }
    public ICommand NewFolderCommand { get; }

    public ExtractDialogViewModel(string archivePath, int selectedCount, AppSettings s, Func<string?, string?> browse)
    {
        _browse = browse;
        ArchiveName = Path.GetFileName(archivePath);
        ArchiveFolder = Path.GetDirectoryName(archivePath) ?? "";
        SelectedCount = selectedCount; SelectedOnly = selectedCount > 0;
        OpenAfter = s.OpenExtractedFolder; PreserveStructure = s.PreserveFolderStructure; Overwrite = s.DefaultOverwrite;
        _destination = !string.IsNullOrWhiteSpace(s.DefaultExtractionFolder) ? s.DefaultExtractionFolder
            : s.RememberLastFolder && !string.IsNullOrWhiteSpace(s.LastExtractionFolder) ? s.LastExtractionFolder : ArchiveFolder;
        BrowseCommand = new RelayCommand(() => { var p = _browse(Destination); if (p != null) Destination = p; });
        SameFolderCommand = new RelayCommand(() => Destination = ArchiveFolder);
        NewFolderCommand = new RelayCommand(() => Destination = Path.Combine(ArchiveFolder, StripExtension(ArchiveName)));
    }

    public static string StripExtension(string name)
    {
        foreach (var e in new[] { ".tar.gz", ".tar.bz2", ".tar.xz" }) if (name.EndsWith(e, StringComparison.OrdinalIgnoreCase)) return name[..^e.Length];
        var r = Path.GetFileNameWithoutExtension(name);
        return r.Length == 0 ? "extracted" : r;
    }

    public bool Validate()
    {
        if (string.IsNullOrWhiteSpace(Destination)) { Error = "Choose a destination folder."; return false; }
        if (Destination.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathRooted(Destination)) { Error = "The destination must be a full, valid folder path."; return false; }
        if (File.Exists(Destination)) { Error = "The destination is an existing file, not a folder."; return false; }
        return true;
    }

    public ExtractDialogResult ToResult() => new(Path.GetFullPath(Destination), OpenAfter, PreserveStructure, Overwrite, SelectedOnly && HasSelection);
}

// ------------------------------------------------------------------ create dialog
public sealed class CreateArchiveViewModel : ViewModelBase
{
    private readonly IArchiveService _archives;
    private readonly Func<string?, string?> _browse;
    private readonly Func<string[]?> _pickFiles;
    private ArchiveFormat _format;
    private CreateCapabilities _caps = new();
    private string _name = "Archive";
    private string _destination;
    private string? _error;
    private Choice<CompressionLevel>? _level;
    private Choice<CompressionMethod>? _method;
    private Choice<long>? _split;
    private bool _showPassword;

    public ObservableCollection<string> Sources { get; } = new();
    public IReadOnlyList<Choice<ArchiveFormat>> Formats { get; } = new[]
    {
        new Choice<ArchiveFormat>(ArchiveFormat.Zip, "ZIP (.zip)"), new Choice<ArchiveFormat>(ArchiveFormat.SevenZip, "7-Zip (.7z)"),
        new Choice<ArchiveFormat>(ArchiveFormat.Tar, "TAR (.tar)"), new Choice<ArchiveFormat>(ArchiveFormat.TarGz, "TAR + GZip (.tar.gz)"),
        new Choice<ArchiveFormat>(ArchiveFormat.TarBz2, "TAR + BZip2 (.tar.bz2)"), new Choice<ArchiveFormat>(ArchiveFormat.GZip, "GZip (.gz) – single file"),
        new Choice<ArchiveFormat>(ArchiveFormat.BZip2, "BZip2 (.bz2) – single file"),
    };
    public ObservableCollection<Choice<CompressionLevel>> Levels { get; } = new();
    public ObservableCollection<Choice<CompressionMethod>> Methods { get; } = new();
    public IReadOnlyList<Choice<long>> SplitChoices { get; } = new[]
    {
        new Choice<long>(0, "Do not split"), new Choice<long>(10L << 20, "10 MB"), new Choice<long>(100L << 20, "100 MB"),
        new Choice<long>(650L << 20, "650 MB (CD)"), new Choice<long>(700L << 20, "700 MB (CD)"), new Choice<long>(4000L << 20, "4000 MB (FAT32 safe)"),
        new Choice<long>(-1, "Custom size (MB)…")
    };

    public Choice<ArchiveFormat> SelectedFormat { get => Formats.First(f => f.Value == _format); set { if (value != null && value.Value != _format) { _format = value.Value; RefreshCaps(); OnPropertyChanged(); OnPropertyChanged(nameof(OutputFileName)); } } }
    public Choice<CompressionLevel>? SelectedLevel { get => _level; set => Set(ref _level, value); }
    public Choice<CompressionMethod>? SelectedMethod { get => _method; set => Set(ref _method, value); }
    public Choice<long>? SelectedSplit { get => _split; set { Set(ref _split, value); OnPropertyChanged(nameof(IsCustomSplit)); } }
    public bool IsCustomSplit => _split?.Value == -1;
    public string CustomSplitMb { get; set; } = "100";
    public string Name { get => _name; set { Set(ref _name, value); OnPropertyChanged(nameof(OutputFileName)); Error = null; } }
    public string Destination { get => _destination; set { Set(ref _destination, value); Error = null; } }
    public string? Error { get => _error; set => Set(ref _error, value); }
    public string Password { get; set; } = "";
    public string ConfirmPassword { get; set; } = "";
    public bool ShowPassword { get => _showPassword; set => Set(ref _showPassword, value); }
    public bool EncryptFileNames { get; set; }
    public bool PreserveStructure { get; set; } = true;
    public bool ExcludeHidden { get; set; }
    public string ExcludedExtensions { get; set; } = "";
    public bool SupportsPassword => _caps.SupportsPassword;
    public bool SupportsNames => _caps.SupportsFileNameEncryption;
    public bool SupportsSplit => _caps.SupportsSplit;
    public bool SupportsFlatten => _caps.SupportsFlatten;
    public bool HasMethods => Methods.Count > 1;
    public bool HasLevels => Levels.Count > 1;
    public string? EncryptionNote => _caps.EncryptionNote;
    public string? SingleFileNote => _caps.SingleFileOnly ? "This format compresses exactly one file. Use TAR.GZ, TAR.BZ2, ZIP or 7Z for several files or folders." : null;
    public string OutputFileName => Name.Trim() + Extension(_format);
    public ICommand BrowseCommand { get; }
    public ICommand AddFilesCommand { get; }
    public ICommand AddFolderCommand { get; }
    public ICommand RemoveSourceCommand { get; }
    private readonly Func<string?> _pickFolderForSource;

    public CreateArchiveViewModel(IArchiveService archives, AppSettings s, IEnumerable<string> sources, Func<string?, string?> browse,
        Func<string[]?> pickFiles, Func<string?> pickFolderForSource)
    {
        _archives = archives; _browse = browse; _pickFiles = pickFiles; _pickFolderForSource = pickFolderForSource;
        foreach (var src in sources) Sources.Add(src);
        _format = new[] { ArchiveFormat.Zip, ArchiveFormat.SevenZip, ArchiveFormat.Tar, ArchiveFormat.TarGz, ArchiveFormat.TarBz2, ArchiveFormat.GZip, ArchiveFormat.BZip2 }.Contains(s.DefaultFormat) ? s.DefaultFormat : ArchiveFormat.Zip;
        PreserveStructure = s.PreserveFolderStructure;
        var first = Sources.FirstOrDefault();
        _destination = !string.IsNullOrWhiteSpace(s.DefaultCreationFolder) ? s.DefaultCreationFolder
            : s.RememberLastFolder && !string.IsNullOrWhiteSpace(s.LastCreationFolder) ? s.LastCreationFolder
            : first != null ? (Path.GetDirectoryName(first.TrimEnd('\\', '/')) ?? "") : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (first != null) _name = Sources.Count == 1 ? new DirectoryInfo(first.TrimEnd('\\', '/')).Name is { Length: > 0 } n && Directory.Exists(first) ? n : Path.GetFileNameWithoutExtension(first) : new DirectoryInfo(Path.GetDirectoryName(first.TrimEnd('\\', '/')) ?? "").Name;
        if (string.IsNullOrWhiteSpace(_name)) _name = "Archive";
        RefreshCaps(s);
        BrowseCommand = new RelayCommand(() => { var p = _browse(Destination); if (p != null) Destination = p; });
        AddFilesCommand = new RelayCommand(() => { var f = _pickFiles(); if (f != null) foreach (var x in f) if (!Sources.Contains(x)) Sources.Add(x); });
        AddFolderCommand = new RelayCommand(() => { var f = _pickFolderForSource(); if (f != null && !Sources.Contains(f)) Sources.Add(f); });
        RemoveSourceCommand = new RelayCommand(o => { if (o is string x) Sources.Remove(x); });
    }

    public static string Extension(ArchiveFormat f) => f switch
    {
        ArchiveFormat.Zip => ".zip", ArchiveFormat.SevenZip => ".7z", ArchiveFormat.Tar => ".tar", ArchiveFormat.TarGz => ".tar.gz",
        ArchiveFormat.TarBz2 => ".tar.bz2", ArchiveFormat.GZip => ".gz", ArchiveFormat.BZip2 => ".bz2", _ => ""
    };

    private static string LevelLabel(CompressionLevel l) => l switch
    {
        CompressionLevel.Store => "Store (no compression)", CompressionLevel.Fastest => "Fastest", CompressionLevel.Fast => "Fast",
        CompressionLevel.Normal => "Normal", CompressionLevel.Maximum => "Maximum", _ => "Ultra"
    };

    private static string MethodLabel(CompressionMethod m) => m switch { CompressionMethod.Default => "Automatic (recommended)", CompressionMethod.PPMd => "PPMd", CompressionMethod.BZip2 => "BZip2", _ => m.ToString() };

    private void RefreshCaps(AppSettings? s = null)
    {
        _caps = _archives.GetCreateCapabilities(_format);
        var prevLevel = SelectedLevel?.Value ?? s?.DefaultLevel ?? CompressionLevel.Normal;
        Levels.Clear(); foreach (var l in _caps.Levels) Levels.Add(new Choice<CompressionLevel>(l, LevelLabel(l)));
        SelectedLevel = Levels.FirstOrDefault(x => x.Value == prevLevel) ?? Levels.FirstOrDefault(x => x.Value == CompressionLevel.Normal) ?? Levels.FirstOrDefault();
        var prevMethod = SelectedMethod?.Value ?? s?.DefaultMethod ?? CompressionMethod.Default;
        Methods.Clear();
        if (_caps.Methods.Count > 0) { Methods.Add(new Choice<CompressionMethod>(CompressionMethod.Default, MethodLabel(CompressionMethod.Default))); foreach (var m in _caps.Methods) Methods.Add(new Choice<CompressionMethod>(m, MethodLabel(m))); }
        SelectedMethod = Methods.FirstOrDefault(x => x.Value == prevMethod) ?? Methods.FirstOrDefault();
        if (_split is null) SelectedSplit = SplitChoices.FirstOrDefault(c => c.Value == (s?.DefaultSplitSizeMb ?? 0) * 1024L * 1024L) ?? SplitChoices[0];
        if (!_caps.SupportsSplit) SelectedSplit = SplitChoices[0];
        foreach (var n in new[] { nameof(SupportsPassword), nameof(SupportsNames), nameof(SupportsSplit), nameof(SupportsFlatten), nameof(HasMethods), nameof(HasLevels), nameof(EncryptionNote), nameof(SingleFileNote) }) OnPropertyChanged(n);
    }

    public bool TryBuild(out CreateRequest? request)
    {
        request = null;
        if (Sources.Count == 0) { Error = "Add at least one file or folder."; return false; }
        if (string.IsNullOrWhiteSpace(Name) || Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { Error = "The archive name contains invalid characters."; return false; }
        if (string.IsNullOrWhiteSpace(Destination) || !Path.IsPathRooted(Destination) || Destination.IndexOfAny(Path.GetInvalidPathChars()) >= 0) { Error = "Choose a valid destination folder."; return false; }
        long split = SupportsSplit ? SelectedSplit?.Value ?? 0 : 0;
        if (split == -1)
        {
            if (!long.TryParse(CustomSplitMb, out var mb) || mb < 1) { Error = "Enter the split size as a whole number of megabytes."; return false; }
            split = mb * 1024 * 1024;
        }
        ArchivePassword? pw = null;
        if (SupportsPassword && (Password.Length > 0 || ConfirmPassword.Length > 0))
        {
            if (Password != ConfirmPassword) { Error = "The passwords do not match."; return false; }
            pw = new ArchivePassword(Password);
        }
        request = new CreateRequest
        {
            OutputPath = Path.Combine(Path.GetFullPath(Destination), OutputFileName), Format = _format, Sources = Sources.ToList(),
            Level = SelectedLevel?.Value ?? CompressionLevel.Normal, Method = SelectedMethod?.Value ?? CompressionMethod.Default,
            Password = pw, EncryptFileNames = pw != null && SupportsNames && EncryptFileNames, SplitSizeBytes = split,
            PreserveFolderStructure = !SupportsFlatten || PreserveStructure, ExcludeHidden = ExcludeHidden,
            ExcludedExtensions = ExcludedExtensions.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
        };
        Password = ""; ConfirmPassword = "";
        return true;
    }
}

// ------------------------------------------------------------------ progress
public sealed class ProgressViewModel : ViewModelBase
{
    private string _title = "", _current = "", _files = "", _processed = "", _elapsed = "00:00", _eta = "—";
    private double _overall, _currentPct;
    private bool _indeterminate = true, _cancelling;

    public string Title { get => _title; set => Set(ref _title, value); }
    public string Current { get => _current; private set => Set(ref _current, value); }
    public string Files { get => _files; private set => Set(ref _files, value); }
    public string Processed { get => _processed; private set => Set(ref _processed, value); }
    public string Elapsed { get => _elapsed; private set => Set(ref _elapsed, value); }
    public string Eta { get => _eta; private set => Set(ref _eta, value); }
    public double Overall { get => _overall; private set { Set(ref _overall, value); OnPropertyChanged(nameof(OverallText)); } }
    public double CurrentPct { get => _currentPct; private set => Set(ref _currentPct, value); }
    public bool Indeterminate { get => _indeterminate; private set => Set(ref _indeterminate, value); }
    public bool Cancelling { get => _cancelling; set { Set(ref _cancelling, value); OnPropertyChanged(nameof(CancelLabel)); } }
    public string OverallText => $"{Overall:0}%";
    public string CancelLabel => Cancelling ? "Cancelling…" : "Cancel";
    public ICommand CancelCommand { get; }

    public ProgressViewModel(string title, Action cancel) { _title = title; CancelCommand = new RelayCommand(() => { Cancelling = true; cancel(); }, () => !Cancelling); }

    public void Update(OperationProgress p)
    {
        if (p.CurrentEntry != null) Current = p.CurrentEntry;
        else if (p.Message != null) Current = p.Message;
        Indeterminate = p.IsIndeterminate && p.TotalBytes == 0 && p.TotalFiles == 0;
        Overall = p.OverallFraction * 100; CurrentPct = p.CurrentFraction * 100;
        Files = p.TotalFiles > 0 ? $"{p.FilesProcessed:N0} of {p.TotalFiles:N0} files" : "";
        Processed = p.TotalBytes > 0 ? $"{Formatting.Size(p.BytesProcessed)} of {Formatting.Size(p.TotalBytes)}  ·  {Formatting.Size(p.RemainingBytes)} remaining" : "";
        Elapsed = Formatting.Duration(p.Elapsed);
        Eta = p.Remaining is { } r ? Formatting.Duration(r) : "calculating…";
    }
}

// ------------------------------------------------------------------ settings
public sealed class SettingsViewModel : ViewModelBase
{
    private readonly ISettingsService _settings;
    private readonly IRecentArchivesService _recent;
    private readonly ILogLocationProvider _logs;
    private readonly IShellIntegrationService _shell;
    private readonly IShellService _shellUi;
    private readonly IDialogService _dialogs;
    private readonly IArchiveService _archives;
    private string _status = "";
    private IReadOnlyList<string> _errors = Array.Empty<string>();

    public AppSettings S { get; private set; }
    public IReadOnlyList<ThemeMode> Themes { get; } = Enum.GetValues<ThemeMode>();
    public IReadOnlyList<ListDensity> Densities { get; } = Enum.GetValues<ListDensity>();
    public IReadOnlyList<OverwriteMode> Overwrites { get; } = Enum.GetValues<OverwriteMode>();
    public IReadOnlyList<SymlinkPolicy> SymlinkPolicies { get; } = Enum.GetValues<SymlinkPolicy>();
    public IReadOnlyList<ArchiveFormat> CreatableFormats { get; } = new[] { ArchiveFormat.Zip, ArchiveFormat.SevenZip, ArchiveFormat.Tar, ArchiveFormat.TarGz, ArchiveFormat.TarBz2, ArchiveFormat.GZip, ArchiveFormat.BZip2 };
    public IReadOnlyList<CompressionLevel> LevelList { get; } = Enum.GetValues<CompressionLevel>();
    public IReadOnlyList<CompressionMethod> MethodList { get; } = Enum.GetValues<CompressionMethod>();
    public IReadOnlyList<EnginePreference> Engines { get; } = Enum.GetValues<EnginePreference>();
    public IReadOnlyList<LogLevelSetting> LogLevels { get; } = Enum.GetValues<LogLevelSetting>();
    public IReadOnlyList<Choice<double>> Scales { get; } = new[] { 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0 }.Select(d => new Choice<double>(d, $"{d * 100:0}%")).ToList();
    public string Status { get => _status; private set => Set(ref _status, value); }
    public IReadOnlyList<string> Errors { get => _errors; private set { Set(ref _errors, value); OnPropertyChanged(nameof(HasErrors)); } }
    public bool HasErrors => Errors.Count > 0;
    public string SettingsFile => _settings.SettingsFilePath;
    public string EngineStatus { get; private set; } = "";
    public ICommand SaveCommand { get; }
    public ICommand ResetCommand { get; }
    public ICommand ClearRecentCommand { get; }
    public ICommand OpenLogsCommand { get; }
    public ICommand BrowseExtractCommand { get; }
    public ICommand BrowseCreateCommand { get; }
    public ICommand Browse7zCommand { get; }
    public ICommand RegisterMenuCommand { get; }
    public ICommand UnregisterMenuCommand { get; }
    public ICommand RegisterAssocCommand { get; }
    public ICommand UnregisterAssocCommand { get; }
    public event EventHandler? RequestClose;
    public bool Saved { get; private set; }

    public SettingsViewModel(ISettingsService settings, IRecentArchivesService recent, ILogLocationProvider logs, IShellIntegrationService shell,
        IShellService shellUi, IDialogService dialogs, IArchiveService archives)
    {
        _settings = settings; _recent = recent; _logs = logs; _shell = shell; _shellUi = shellUi; _dialogs = dialogs; _archives = archives;
        S = settings.Current.Clone();
        RefreshEngineStatus();
        SaveCommand = new RelayCommand(Save);
        ResetCommand = new RelayCommand(() =>
        {
            if (!_dialogs.Confirm("Reset settings", "Restore all settings to their defaults?", "Reset", true)) return;
            S = new AppSettings(); OnPropertyChanged(nameof(S)); Status = "Defaults restored. Press Save to apply them.";
        });
        ClearRecentCommand = new RelayCommand(() => { _recent.Clear(); Status = "Recent archives cleared."; });
        OpenLogsCommand = new RelayCommand(() => { Directory.CreateDirectory(_logs.LogDirectory); _shellUi.OpenFolder(_logs.LogDirectory); });
        BrowseExtractCommand = new RelayCommand(() => { var p = _dialogs.PickFolder("Default extraction folder", S.DefaultExtractionFolder); if (p != null) { S.DefaultExtractionFolder = p; OnPropertyChanged(nameof(S)); } });
        BrowseCreateCommand = new RelayCommand(() => { var p = _dialogs.PickFolder("Default archive folder", S.DefaultCreationFolder); if (p != null) { S.DefaultCreationFolder = p; OnPropertyChanged(nameof(S)); } });
        Browse7zCommand = new RelayCommand(() => { var f = _dialogs.PickFiles("Select 7z.exe"); if (f is { Length: > 0 }) { S.SevenZipPath = f[0]; OnPropertyChanged(nameof(S)); } });
        RegisterMenuCommand = new RelayCommand(() => Integrate(() => _shell.RegisterContextMenu(_shellUi.ExecutablePath), "Explorer context menu entries were added for the current user."));
        UnregisterMenuCommand = new RelayCommand(() => Integrate(_shell.UnregisterContextMenu, "Explorer context menu entries were removed."));
        RegisterAssocCommand = new RelayCommand(() => Integrate(() => _shell.RegisterAssociations(_shellUi.ExecutablePath), "Atur Archive now appears in \"Open with\" for archive files. Choose it as default in Windows Settings if you wish."));
        UnregisterAssocCommand = new RelayCommand(() => Integrate(_shell.UnregisterAssociations, "File association entries were removed."));
    }

    private void RefreshEngineStatus()
    {
        var seven = _archives.Engines.FirstOrDefault(e => e.Name == "7-Zip");
        EngineStatus = "SharpCompress (built in): available\n" + (seven is { IsAvailable: true } ? "7-Zip: available (password creation, split volumes, CAB/ISO)" : "7-Zip: not found – " + seven?.UnavailableReason);
        OnPropertyChanged(nameof(EngineStatus));
    }

    private void Integrate(Action action, string ok)
    {
        try { action(); Status = ok; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { Status = "Windows refused the change: " + ex.Message; }
    }

    private void Save()
    {
        Errors = _settings.Validate(S);
        if (Errors.Count > 0) return;
        _settings.Save(S); Saved = true; RequestClose?.Invoke(this, EventArgs.Empty);
    }
}
