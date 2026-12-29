using System.Collections;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using AturArchive.App.Services;
using AturArchive.Core.Abstractions;
using AturArchive.Core.Enums;
using AturArchive.Core.Exceptions;
using AturArchive.Core.Interfaces;
using AturArchive.Core.Models;
using AturArchive.Infrastructure.Services;
using Serilog;

namespace AturArchive.App.ViewModels;

public sealed class MainViewModel : ViewModelBase
{
    private static readonly HashSet<string> NeverOpen = new(StringComparer.OrdinalIgnoreCase)
    { ".exe", ".bat", ".cmd", ".com", ".msi", ".scr", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".lnk", ".hta", ".reg", ".dll", ".jar", ".cpl", ".msc", ".pif", ".application", ".appx", ".msix" };

    private readonly IArchiveService _archives;
    private readonly IPreviewService _preview;
    private readonly ISettingsService _settings;
    private readonly IRecentArchivesService _recent;
    private readonly IDialogService _dialogs;
    private readonly IThemeService _theme;
    private readonly IShellService _shell;
    private readonly IArchiveFormatDetector _detector;
    private readonly ILogLocationProvider _logs;
    private readonly IShellIntegrationService _integration;
    private readonly ILogger _log;

    private ArchiveInfo? _archive;
    private ArchiveTree? _tree;
    private ArchivePassword? _password;
    private string _currentPath = "";
    private string _searchText = "";
    private string _sortColumn = "Name";
    private bool _sortAscending = true;
    private bool _isBusy;
    private string _busyText = "";
    private string _statusMessage = "";
    private IReadOnlyList<EntryViewModel> _selection = Array.Empty<EntryViewModel>();
    private readonly Stack<string> _back = new(), _forward = new();
    private CancellationTokenSource? _searchCts, _previewCts;
    private PreviewViewModel? _previewVm;
    private bool _showPreview;
    private double _uiScale = 1;
    private double _rowHeight = 20;
    private double _taskbarProgress;
    private TaskbarItemProgressState _taskbarState;
    private bool _isDark;

    public MainViewModel(IArchiveService archives, IPreviewService preview, ISettingsService settings, IRecentArchivesService recent, IDialogService dialogs,
        IThemeService theme, IShellService shell, IArchiveFormatDetector detector, ILogLocationProvider logs, IShellIntegrationService integration, ILogger log)
    {
        _archives = archives; _preview = preview; _settings = settings; _recent = recent; _dialogs = dialogs; _theme = theme; _shell = shell;
        _detector = detector; _logs = logs; _integration = integration; _log = log;
        _recent.Changed += (_, _) => { OnPropertyChanged(nameof(RecentItems)); OnPropertyChanged(nameof(HasRecent)); };
        ApplySettings();

        OpenCommand = new AsyncRelayCommand(OpenViaPickerAsync, null, HandleError);
        ExtractCommand = new AsyncRelayCommand(() => ExtractWithDialogAsync(), () => HasArchive, HandleError);
        ExtractHereCommand = new AsyncRelayCommand(() => ExtractQuickAsync(false), () => HasArchive, HandleError);
        ExtractToFolderCommand = new AsyncRelayCommand(() => ExtractQuickAsync(true), () => HasArchive, HandleError);
        AddFilesCommand = new AsyncRelayCommand(AddFilesAsync, () => HasArchive, HandleError);
        AddFolderCommand = new AsyncRelayCommand(AddFolderAsync, null, HandleError);
        DeleteCommand = new AsyncRelayCommand(DeleteAsync, () => HasArchive && Selection.Count > 0, HandleError);
        TestCommand = new AsyncRelayCommand(TestAsync, () => HasArchive, HandleError);
        CopyCommand = new AsyncRelayCommand(CopyAsync, () => HasArchive && Selection.Count > 0, HandleError);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => HasArchive, HandleError);
        RenameCommand = new AsyncRelayCommand(RenameAsync, () => HasArchive && Selection.Count == 1, HandleError);
        PropertiesCommand = new RelayCommand(ShowProperties, () => HasArchive);
        BackCommand = new RelayCommand(GoBack, () => _back.Count > 0);
        ForwardCommand = new RelayCommand(GoForward, () => _forward.Count > 0);
        UpCommand = new RelayCommand(GoUp, () => HasArchive && CurrentPath.Length > 0);
        OpenSelectedCommand = new AsyncRelayCommand(OpenSelectedAsync, () => HasArchive && Selection.Count > 0, HandleError);
        NavigateCommand = new RelayCommand(o => { if (o is string p) NavigateTo(p); });
        CreateCommand = new AsyncRelayCommand(() => CreateArchiveAsync(Array.Empty<string>(), null), null, HandleError);
        ToggleThemeCommand = new RelayCommand(ToggleTheme);
        SettingsCommand = new RelayCommand(OpenSettings);
        OpenRecentCommand = new AsyncRelayCommand(async o => { if (o is string p) await OpenArchiveAsync(p); }, null, HandleError);
        RemoveRecentCommand = new RelayCommand(o => { if (o is string p) _recent.Remove(p); });
        ClearRecentCommand = new RelayCommand(() => _recent.Clear());
        OpenLogFolderCommand = new RelayCommand(() => { Directory.CreateDirectory(_logs.LogDirectory); _shell.OpenFolder(_logs.LogDirectory); });
        EnterPasswordCommand = new AsyncRelayCommand(EnterPasswordAsync, () => HasArchive, HandleError);
        CloseArchiveCommand = new RelayCommand(CloseArchive, () => HasArchive);
        ClearSearchCommand = new RelayCommand(() => SearchText = "");
        TogglePreviewCommand = new RelayCommand(() => { ShowPreview = !ShowPreview; var s = _settings.Current.Clone(); s.ShowPreviewPane = ShowPreview; _settings.Save(s); if (ShowPreview) _ = UpdatePreviewAsync(); });
        ArchivePropertiesCommand = new RelayCommand(ShowArchiveProperties, () => HasArchive);
        OpenWithDefaultCommand = new AsyncRelayCommand(OpenSelectedAsync, () => HasArchive && Selection.Count == 1 && !Selection[0].IsFolder, HandleError);
    }

    // ------------------------------------------------------------------ bindable state
    public BulkCollection<EntryViewModel> Items { get; } = new();
    public BulkCollection<BreadcrumbItem> Breadcrumbs { get; } = new();
    public IReadOnlyList<RecentViewModel> RecentItems => _recent.Items.Select(r => new RecentViewModel(r)).ToList();
    public bool HasArchive => _archive != null;
    public bool HasRecent => _recent.Items.Count > 0;
    public IReadOnlyList<EntryViewModel> Selection { get => _selection; private set { _selection = value; OnPropertyChanged(); OnPropertyChanged(nameof(SelectedText)); CommandManager.InvalidateRequerySuggested(); } }
    public string CurrentPath { get => _currentPath; private set { Set(ref _currentPath, value); BuildBreadcrumbs(); CommandManager.InvalidateRequerySuggested(); } }
    public string SearchText { get => _searchText; set { if (Set(ref _searchText, value)) OnSearchChanged(); OnPropertyChanged(nameof(IsSearching)); } }
    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);
    public bool IsBusy { get => _isBusy; private set => Set(ref _isBusy, value); }
    public string BusyText { get => _busyText; private set => Set(ref _busyText, value); }
    public string StatusMessage { get => _statusMessage; private set => Set(ref _statusMessage, value); }
    public string Title => _archive == null ? "Atur Archive" : $"{_archive.Name} – Atur Archive";
    public bool NeedsPassword => _archive is { HasEncryptedEntries: true } && _password == null;
    public bool IsEncryptedArchive => _archive is { HasEncryptedEntries: true } || _archive is { HeadersEncrypted: true };
    public string FilesText => _tree == null ? "" : $"{_tree.FileCount:N0} files";
    public string FoldersText => _tree == null ? "" : $"{_tree.FolderCount:N0} folders";
    public string SelectedText => Selection.Count == 0 ? "" : $"{Selection.Count:N0} selected";
    public string TotalSizeText => _archive == null ? "" : $"{Formatting.Size(_archive.TotalUncompressedSize)} uncompressed";
    public string FormatText => _archive == null ? "" : $"{_archive.FormatDetail}{(_archive.IsSolid ? " (solid)" : "")}{(_archive.IsMultiVolume ? $" · {_archive.VolumePaths.Count} volumes" : "")} · {_archive.EngineName}";
    public bool ShowPreview { get => _showPreview; set => Set(ref _showPreview, value); }
    public PreviewViewModel? Preview { get => _previewVm; private set => Set(ref _previewVm, value); }
    public double UiScale { get => _uiScale; private set => Set(ref _uiScale, value); }
    public double RowHeight { get => _rowHeight; private set => Set(ref _rowHeight, value); }
    public double TaskbarProgress { get => _taskbarProgress; private set => Set(ref _taskbarProgress, value); }
    public TaskbarItemProgressState TaskbarState { get => _taskbarState; private set => Set(ref _taskbarState, value); }
    public string ThemeGlyph => _isDark ? "\uE706" : "\uE708";
    public string ThemeTip => _isDark ? "Switch to light theme" : "Switch to dark theme";
    public string SortColumn => _sortColumn;
    public bool SortAscending => _sortAscending;

    public ICommand OpenCommand { get; } public ICommand ExtractCommand { get; } public ICommand ExtractHereCommand { get; } public ICommand ExtractToFolderCommand { get; }
    public ICommand AddFilesCommand { get; } public ICommand AddFolderCommand { get; } public ICommand DeleteCommand { get; } public ICommand TestCommand { get; }
    public ICommand CopyCommand { get; } public ICommand RefreshCommand { get; } public ICommand RenameCommand { get; } public ICommand PropertiesCommand { get; }
    public ICommand BackCommand { get; } public ICommand ForwardCommand { get; } public ICommand UpCommand { get; } public ICommand OpenSelectedCommand { get; }
    public ICommand NavigateCommand { get; } public ICommand CreateCommand { get; } public ICommand ToggleThemeCommand { get; } public ICommand SettingsCommand { get; }
    public ICommand OpenRecentCommand { get; } public ICommand RemoveRecentCommand { get; } public ICommand ClearRecentCommand { get; } public ICommand OpenLogFolderCommand { get; }
    public ICommand EnterPasswordCommand { get; } public ICommand CloseArchiveCommand { get; } public ICommand ClearSearchCommand { get; } public ICommand TogglePreviewCommand { get; }
    public ICommand ArchivePropertiesCommand { get; } public ICommand OpenWithDefaultCommand { get; }

    // ------------------------------------------------------------------ settings / theme
    private void ApplySettings()
    {
        var s = _settings.Current;
        _theme.Apply(s.Theme); _isDark = _theme.IsDark;
        UiScale = s.UiScale; RowHeight = s.Density == ListDensity.Compact ? 20 : 24; ShowPreview = s.ShowPreviewPane;
        OnPropertyChanged(nameof(ThemeGlyph)); OnPropertyChanged(nameof(ThemeTip));
    }

    private void ToggleTheme()
    {
        var s = _settings.Current.Clone();
        s.Theme = _theme.IsDark ? ThemeMode.Light : ThemeMode.Dark;
        _settings.Save(s); ApplySettings();
    }

    private void OpenSettings()
    {
        var vm = new SettingsViewModel(_settings, _recent, _logs, _integration, _shell, _dialogs, _archives);
        if (_dialogs.ShowSettings(vm)) ApplySettings();
    }

    // ------------------------------------------------------------------ error handling
    public void HandleError(Exception ex)
    {
        if (ex is OperationCanceledException) return;
        if (ex is ArchiveException ae)
        {
            _log.Warning(ae, "Operation failed: {Kind}", ae.Kind);
            _dialogs.ShowError(ErrorMapper.Title(ae.Kind), ae.Message);
        }
        else
        {
            _log.Error(ex, "Unexpected error");
            _dialogs.ShowError("Unexpected error", ex.Message, ex.ToString());
        }
    }

    private async Task Busy(string text, Func<Task> work)
    {
        IsBusy = true; BusyText = text;
        try { await work(); } finally { IsBusy = false; BusyText = ""; }
    }

    private Task<T> Progress<T>(string title, Func<IProgress<OperationProgress>, CancellationToken, Task<T>> work)
        => _dialogs.RunWithProgressAsync(title, work, p =>
        {
            TaskbarState = p.IsIndeterminate && p.TotalBytes == 0 ? TaskbarItemProgressState.Indeterminate : TaskbarItemProgressState.Normal;
            TaskbarProgress = p.OverallFraction;
        }).ContinueWith(t => { TaskbarState = TaskbarItemProgressState.None; return t; }, TaskScheduler.FromCurrentSynchronizationContext()).Unwrap();

    // ------------------------------------------------------------------ opening
    private async Task OpenViaPickerAsync()
    {
        var path = _dialogs.PickArchiveFile(_settings.Current.RememberLastFolder ? _settings.Current.LastOpenFolder : null);
        if (path != null) await OpenArchiveAsync(path);
    }

    public async Task<bool> OpenArchiveAsync(string path)
    {
        ArchivePassword? password = null;
        var offered = false;
        try
        {
            for (;;)
            {
                ArchiveInfo? info = null;
                try
                {
                    await Busy("Opening archive…", async () => info = await _archives.OpenAsync(path, password, CancellationToken.None));
                    if (info!.HasEncryptedEntries && password == null && !offered)
                    {
                        offered = true;
                        var pw = _dialogs.AskPassword(info.Name, "This archive contains encrypted files. Enter the password to browse, preview and extract them (or cancel to only view the file list).");
                        if (pw != null) { password = pw; continue; }
                    }
                }
                catch (ArchiveException ex) when (ex.Kind is ArchiveErrorKind.PasswordRequired or ArchiveErrorKind.WrongPassword)
                {
                    password?.Dispose();
                    password = _dialogs.AskPassword(Path.GetFileName(path), ex.Kind == ArchiveErrorKind.WrongPassword ? "Incorrect password. Please try again." : ex.Message);
                    if (password == null) return false;
                    continue;
                }
                catch (MissingVolumeException ex)
                {
                    _dialogs.ShowError("Missing archive volume", ex.Message + "\n\nPlace all volumes of this archive in the same folder, then open the first volume again.");
                    return false;
                }
                catch (Exception ex) { HandleError(ex); if (_recent.Items.Any(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase)) && !File.Exists(path)) { if (_dialogs.Confirm("File not found", "This archive was moved or deleted. Remove it from the recent list?", "Remove")) _recent.Remove(path); } return false; }

                SetArchive(info!, password);
                password = null; // ownership moved
                return true;
            }
        }
        finally { password?.Dispose(); }
    }

    private void SetArchive(ArchiveInfo info, ArchivePassword? password)
    {
        _password?.Dispose(); _password = password;
        _archive = info; _tree = new ArchiveTree(info.Entries);
        _back.Clear(); _forward.Clear();
        _searchText = ""; OnPropertyChanged(nameof(SearchText)); OnPropertyChanged(nameof(IsSearching));
        _currentPath = ""; CurrentPath = "";
        RefreshItems();
        _recent.Add(info.FilePath, info.Format); _shell.AddToRecentJumpList(info.FilePath);
        if (_settings.Current.RememberLastFolder) { var s = _settings.Current.Clone(); s.LastOpenFolder = Path.GetDirectoryName(info.FilePath) ?? ""; _settings.Save(s); }
        StatusMessage = "";
        NotifyArchiveChanged();
        _ = UpdatePreviewAsync();
    }

    private void NotifyArchiveChanged()
    {
        foreach (var n in new[] { nameof(HasArchive), nameof(Title), nameof(NeedsPassword), nameof(IsEncryptedArchive), nameof(FilesText), nameof(FoldersText), nameof(TotalSizeText), nameof(FormatText) }) OnPropertyChanged(n);
        CommandManager.InvalidateRequerySuggested();
    }

    private void CloseArchive()
    {
        _password?.Dispose(); _password = null; _archive = null; _tree = null;
        _previewCts?.Cancel(); _searchCts?.Cancel(); _back.Clear(); _forward.Clear();
        _searchText = ""; OnPropertyChanged(nameof(SearchText)); OnPropertyChanged(nameof(IsSearching));
        Items.ReplaceAll(Array.Empty<EntryViewModel>()); Selection = Array.Empty<EntryViewModel>(); Preview = null; StatusMessage = "";
        _currentPath = ""; CurrentPath = ""; NotifyArchiveChanged();
    }

    private async Task EnterPasswordAsync()
    {
        if (_archive == null) return;
        var pw = _dialogs.AskPassword(_archive.Name, "Enter the archive password.");
        if (pw == null) return;
        try { await Busy("Verifying password…", async () => { var info = await _archives.OpenAsync(_archive.FilePath, pw, CancellationToken.None); SetArchive(info, pw); }); }
        catch (ArchiveException ex) when (ex.Kind == ArchiveErrorKind.WrongPassword) { pw.Dispose(); _dialogs.ShowError("Incorrect password", "The password did not unlock this archive."); }
        catch { pw.Dispose(); throw; }
    }

    private async Task RefreshAsync()
    {
        if (_archive == null) return;
        var path = _archive.FilePath; var cur = CurrentPath;
        var pw = _password?.Clone();
        try
        {
            await Busy("Refreshing…", async () => { var info = await _archives.OpenAsync(path, pw, CancellationToken.None); SetArchive(info, pw); pw = null; if (_tree!.FolderExists(cur)) NavigateTo(cur, false); });
        }
        finally { pw?.Dispose(); }
    }

    // ------------------------------------------------------------------ navigation / list
    private void NavigateTo(string path, bool recordHistory = true)
    {
        if (_tree == null) return;
        if (IsSearching) { _searchText = ""; OnPropertyChanged(nameof(SearchText)); OnPropertyChanged(nameof(IsSearching)); }
        if (recordHistory && path != CurrentPath) { _back.Push(CurrentPath); _forward.Clear(); }
        CurrentPath = path;
        RefreshItems();
    }

    private void GoBack() { if (_back.Count == 0) return; _forward.Push(CurrentPath); NavigateTo(_back.Pop(), false); }
    private void GoForward() { if (_forward.Count == 0) return; _back.Push(CurrentPath); NavigateTo(_forward.Pop(), false); }
    private void GoUp() { if (CurrentPath.Length == 0) return; NavigateTo(CurrentPath.Contains('/') ? CurrentPath[..CurrentPath.LastIndexOf('/')] : ""); }

    private void BuildBreadcrumbs()
    {
        var list = new List<BreadcrumbItem> { new() { Label = _archive?.Name ?? "Archive", Path = "", IsRoot = true } };
        var acc = "";
        foreach (var part in CurrentPath.Split('/', StringSplitOptions.RemoveEmptyEntries)) { acc = acc.Length == 0 ? part : acc + "/" + part; list.Add(new BreadcrumbItem { Label = part, Path = acc }); }
        Breadcrumbs.ReplaceAll(list);
    }

    private async void OnSearchChanged()
    {
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        try { await Task.Delay(200, cts.Token); RefreshItems(); } catch (OperationCanceledException) { /* superseded by a newer keystroke */ }
    }

    private void RefreshItems()
    {
        if (_tree == null) { Items.ReplaceAll(Array.Empty<EntryViewModel>()); return; }
        var searching = IsSearching;
        var nodes = searching ? _tree.Search(SearchText.Trim()) : _tree.Children(CurrentPath);
        var list = nodes.Select(n => new EntryViewModel(n, searching)).ToList();
        list.Sort(Compare);
        Items.ReplaceAll(list);
        StatusMessage = searching ? $"{list.Count:N0} match(es) for \"{SearchText.Trim()}\"" : "";
    }

    private int Compare(EntryViewModel a, EntryViewModel b)
    {
        if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1; // folders always first
        var r = _sortColumn switch
        {
            "Type" => string.Compare(a.TypeText, b.TypeText, StringComparison.CurrentCultureIgnoreCase),
            "Size" => a.SizeValue.CompareTo(b.SizeValue),
            "Packed Size" => a.PackedValue.CompareTo(b.PackedValue),
            "Modified" => Nullable.Compare(a.Modified, b.Modified),
            "Path" => string.Compare(a.PathText, b.PathText, StringComparison.CurrentCultureIgnoreCase),
            _ => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase)
        };
        if (r == 0) r = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
        return _sortAscending ? r : -r;
    }

    public void SortBy(string column)
    {
        if (_sortColumn == column) _sortAscending = !_sortAscending; else { _sortColumn = column; _sortAscending = true; }
        OnPropertyChanged(nameof(SortColumn)); OnPropertyChanged(nameof(SortAscending));
        RefreshItems();
    }

    public void SetSelection(IList items)
    {
        Selection = items.Cast<EntryViewModel>().ToList();
        _ = UpdatePreviewAsync();
    }

    // ------------------------------------------------------------------ preview
    private async Task UpdatePreviewAsync()
    {
        _previewCts?.Cancel();
        if (!ShowPreview || _archive == null) return;
        var cts = _previewCts = new CancellationTokenSource();
        var sel = Selection.Count == 1 ? Selection[0] : null;
        if (sel is null) { Preview = Selection.Count > 1 ? PreviewViewModel.Message($"{Selection.Count} items selected", "") : PreviewViewModel.Message(_archive.Name, $"{_archive.FileCount:N0} files · {Formatting.Size(_archive.TotalUncompressedSize)}"); return; }
        if (sel.Node.Entry is null || sel.IsFolder) { Preview = PreviewViewModel.Message(sel.Name, "Folder"); return; }
        try
        {
            await Task.Delay(150, cts.Token);
            Preview = PreviewViewModel.Loading(sel);
            var r = await _preview.PreviewAsync(_archive, sel.Node.Entry, _password, cts.Token);
            if (!cts.IsCancellationRequested) Preview = PreviewViewModel.From(sel, r);
        }
        catch (OperationCanceledException) { /* selection changed */ }
        catch (Exception ex) { _log.Warning(ex, "Preview failed"); Preview = PreviewViewModel.Message(sel.Name, "The preview could not be created: " + ex.Message); }
    }

    // ------------------------------------------------------------------ extraction
    private SecurityLimits Limits => _settings.Current.ToLimits();

    private IReadOnlyList<string>? SelectedPaths() => Selection.Count == 0 ? null : Selection.Select(s => s.Path).ToList();

    private async Task ExtractWithDialogAsync()
    {
        if (_archive == null) return;
        var dlg = new ExtractDialogViewModel(_archive.FilePath, Selection.Count, _settings.Current, start => _dialogs.PickFolder("Choose destination folder", start));
        var r = _dialogs.ShowExtract(dlg);
        if (r == null) return;
        await ExtractCoreAsync(r.SelectedOnly ? SelectedPaths() : null, r.Destination, r.OpenAfter, r.PreserveStructure, r.Overwrite);
    }

    private Task ExtractQuickAsync(bool newFolder)
    {
        if (_archive == null) return Task.CompletedTask;
        var folder = Path.GetDirectoryName(_archive.FilePath)!;
        var dest = newFolder ? Path.Combine(folder, ExtractDialogViewModel.StripExtension(_archive.Name)) : folder;
        var s = _settings.Current;
        return ExtractCoreAsync(Selection.Count > 0 ? SelectedPaths() : null, dest, s.OpenExtractedFolder, s.PreserveFolderStructure, s.DefaultOverwrite);
    }

    public async Task<bool> ExtractCoreAsync(IReadOnlyList<string>? selected, string destination, bool openAfter, bool preserve, OverwriteMode overwrite)
    {
        if (_archive == null) return false;
        var archive = _archive;
        var limits = Limits;
        var assess = await _archives.AssessExtractionAsync(archive, selected, limits);
        if (!assess.IsAllowed)
        {
            _dialogs.ShowError("Extraction blocked for your safety", string.Join("\n• ", assess.Violations.Prepend("This archive was not extracted because:").Take(8)) + "\n\nYou can raise the limits in Settings › Extraction if you trust this archive.");
            return false;
        }
        if (assess.RequiresConfirmation && !_dialogs.Confirm("Review before extracting", string.Join("\n\n", assess.Warnings), "Extract anyway")) return false;

        var opts = _settings.Current.ToExtractOptions();
        opts.Limits = limits; opts.PreserveStructure = preserve; opts.Overwrite = overwrite;
        opts.StripPrefix = selected != null ? CurrentPath : null;
        opts.ConflictResolver = _dialogs.AskConflictAsync;
        var req = new ExtractRequest { ArchivePath = archive.FilePath, DestinationRoot = destination, Options = opts, SelectedPaths = selected, Password = _password };
        var result = await Progress("Extracting", (p, ct) => _archives.ExtractAsync(archive, req, p, ct));

        if (_settings.Current.RememberLastFolder) { var s = _settings.Current.Clone(); s.LastExtractionFolder = destination; _settings.Save(s); }
        if (result.WasCancelled) { StatusMessage = $"Extraction cancelled. {result.ExtractedFiles:N0} file(s) were already extracted."; return false; }
        if (result.Failures.Count > 0)
            _dialogs.ShowError("Some files could not be extracted", string.Join("\n", result.Failures.Take(10).Select(f => $"• {f.EntryPath}: {f.Message}")) + (result.Failures.Count > 10 ? $"\n… and {result.Failures.Count - 10} more." : ""));
        else StatusMessage = $"Extracted {result.ExtractedFiles:N0} file(s) ({Formatting.Size(result.BytesWritten)}){(result.SkippedFiles > 0 ? $", skipped {result.SkippedFiles:N0}" : "")} in {Formatting.Duration(result.Duration)}.";
        if (openAfter && result.ExtractedFiles + result.FolderCount > 0) _shell.OpenFolder(destination);
        return result.Failures.Count == 0;
    }

    // ------------------------------------------------------------------ test
    private async Task TestAsync()
    {
        if (_archive == null) return;
        var a = _archive;
        var report = await Progress("Testing archive", (p, ct) => _archives.TestAsync(a, _password, p, ct));
        _dialogs.ShowTestResults(a.Name, report);
    }

    // ------------------------------------------------------------------ add / delete / rename (with safe rebuild fallback)
    private Task AddFilesAsync()
    {
        var files = _dialogs.PickFiles("Add files to archive");
        return files == null ? Task.CompletedTask : ModifyAsync(new ModifyRequest { ArchivePath = _archive!.FilePath, Operation = ModifyOperation.Add, Sources = files, TargetFolder = CurrentPath, Password = _password, Level = _settings.Current.DefaultLevel }, "Adding files");
    }

    private async Task AddFolderAsync()
    {
        var folder = _dialogs.PickFolder("Select a folder", null);
        if (folder == null) return;
        if (_archive == null) { await CreateArchiveAsync(new[] { folder }, null); return; }
        await ModifyAsync(new ModifyRequest { ArchivePath = _archive.FilePath, Operation = ModifyOperation.Add, Sources = new[] { folder }, TargetFolder = CurrentPath, Password = _password, Level = _settings.Current.DefaultLevel }, "Adding folder");
    }

    private Task DeleteAsync()
    {
        var names = Selection.Select(s => s.Name).Take(3).ToList();
        var what = Selection.Count == 1 ? $"\"{names[0]}\"" : $"{Selection.Count} items";
        if (!_dialogs.Confirm("Delete from archive", $"Permanently remove {what} from the archive?\nThis changes the archive file and cannot be undone.", "Delete", true)) return Task.CompletedTask;
        return ModifyAsync(new ModifyRequest { ArchivePath = _archive!.FilePath, Operation = ModifyOperation.Delete, EntryPaths = Selection.Select(s => s.Path).ToList(), Password = _password }, "Deleting");
    }

    private Task RenameAsync()
    {
        var item = Selection[0];
        var name = _dialogs.AskText("Rename", "New name:", item.Name);
        if (string.IsNullOrWhiteSpace(name) || name == item.Name) return Task.CompletedTask;
        if (name.IndexOfAny(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0) { _dialogs.ShowError("Invalid name", "A name cannot contain / \\ : * ? \" < > |"); return Task.CompletedTask; }
        return ModifyAsync(new ModifyRequest { ArchivePath = _archive!.FilePath, Operation = ModifyOperation.Rename, EntryPaths = new[] { item.Path }, NewName = name, Password = _password }, "Renaming");
    }

    private async Task ModifyAsync(ModifyRequest request, string title)
    {
        var archive = _archive!;
        try
        {
            var res = await Progress(title, (p, ct) => _archives.ModifyAsync(archive, request, p, ct));
            StatusMessage = $"{title} finished ({res.Affected:N0} item(s), {res.EngineName}).";
            await RefreshAsync();
        }
        catch (ArchiveException ex) when (ex.SuggestRebuild || ex.Kind == ArchiveErrorKind.UnsupportedOperation)
        {
            await OfferRebuildAsync(archive, request, ex.Message);
        }
    }

    private async Task OfferRebuildAsync(ArchiveInfo archive, ModifyRequest request, string reason)
    {
        var creatable = new[] { ArchiveFormat.SevenZip, ArchiveFormat.Zip }.First(f => _archives.GetCreateCapabilities(f).IsAvailable);
        var caps = _archives.GetCreateCapabilities(creatable);
        var warnPw = archive.HasEncryptedEntries && !caps.SupportsPassword ? "\n\nNote: the rebuilt copy cannot be password protected with the available engines." : "";
        if (!_dialogs.Confirm("Rebuild required", $"{reason}\n\nAtur Archive can create a new, modified copy ({creatable}). Your original archive stays untouched.{warnPw}", "Create rebuilt copy")) return;
        var ext = CreateArchiveViewModel.Extension(creatable);
        var suggested = ExtractDialogViewModel.StripExtension(archive.Name) + " (modified)" + ext;
        var target = _dialogs.PickSaveArchive(suggested, Path.GetDirectoryName(archive.FilePath), creatable == ArchiveFormat.Zip ? "ZIP archive|*.zip" : "7-Zip archive|*.7z|ZIP archive|*.zip", ext.TrimStart('.'));
        if (target == null) return;
        var fmt = target.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? ArchiveFormat.Zip : ArchiveFormat.SevenZip;
        using var pw = archive.HasEncryptedEntries && _archives.GetCreateCapabilities(fmt).SupportsPassword ? _password?.Clone() : null;
        await Progress("Rebuilding archive", async (p, ct) => { await _archives.RebuildAsync(archive, request, target, fmt, pw?.Clone(), p, ct); return true; });
        if (_dialogs.Confirm("Rebuild complete", "The modified copy was created. Open it now?", "Open")) await OpenArchiveAsync(target);
    }

    // ------------------------------------------------------------------ create
    public async Task CreateArchiveAsync(IEnumerable<string> sources, ArchiveFormat? preset)
    {
        var vm = new CreateArchiveViewModel(_archives, _settings.Current, sources, start => _dialogs.PickFolder("Destination folder", start),
            () => _dialogs.PickFiles("Add files"), () => _dialogs.PickFolder("Add folder", null));
        if (preset is { } f) vm.SelectedFormat = vm.Formats.First(x => x.Value == f);
        var request = _dialogs.ShowCreateArchive(vm);
        if (request == null) return;
        using var pw = request.Password;
        var s = _settings.Current.Clone(); if (s.RememberLastFolder) { s.LastCreationFolder = Path.GetDirectoryName(request.OutputPath) ?? ""; _settings.Save(s); }
        var tuned = new CreateRequest
        {
            OutputPath = request.OutputPath, Format = request.Format, Sources = request.Sources, Level = request.Level, Method = request.Method, Password = request.Password,
            EncryptFileNames = request.EncryptFileNames, SplitSizeBytes = request.SplitSizeBytes, PreserveFolderStructure = request.PreserveFolderStructure,
            ExcludedExtensions = request.ExcludedExtensions, ExcludeHidden = request.ExcludeHidden, OverwriteExisting = true,
            ThreadCount = _settings.Current.ThreadCount, BufferSize = Math.Clamp(_settings.Current.BufferSizeKb, 4, 16384) * 1024
        };
        await Progress("Creating archive", async (p, ct) => { await _archives.CreateAsync(tuned, p, ct); return true; });
        var openPath = request.SplitSizeBytes > 0 ? request.OutputPath + ".001" : request.OutputPath;
        StatusMessage = $"Created {Path.GetFileName(openPath)}.";
        if (_dialogs.Confirm("Archive created", $"\"{Path.GetFileName(request.OutputPath)}\" was created successfully.\nOpen it now?", "Open")) await OpenArchiveAsync(openPath);
    }

    // ------------------------------------------------------------------ open items / clipboard / drag
    private async Task OpenSelectedAsync()
    {
        if (_archive == null || Selection.Count == 0) return;
        var item = Selection[0];
        if (item.IsFolder) { NavigateTo(item.Path); return; }
        var ext = Path.GetExtension(item.Name);
        if (NeverOpen.Contains(ext))
        {
            _dialogs.ShowInfo("Not opened automatically", $"\"{item.Name}\" is an executable or script file. Atur Archive never runs files from inside an archive.\nExtract it first if you trust its source.");
            return;
        }
        var archive = _archive;
        var temp = await Busy2("Extracting to a temporary folder…", () => _archives.ExtractToTempAsync(archive, new[] { item.Path }, _password, Path.GetDirectoryName(item.Path.Replace('/', Path.DirectorySeparatorChar))?.Replace('\\', '/'), CancellationToken.None));
        var file = Directory.GetFiles(temp, "*", SearchOption.AllDirectories).FirstOrDefault();
        if (file != null) _shell.OpenWithDefaultApp(file);
    }

    private async Task<T> Busy2<T>(string text, Func<Task<T>> work)
    {
        T result = default!;
        await Busy(text, async () => result = await work());
        return result;
    }

    private async Task CopyAsync()
    {
        var archive = _archive!;
        var sel = Selection.ToList();
        var temp = await Busy2("Preparing files…", () => _archives.ExtractToTempAsync(archive, sel.Select(s => s.Path).ToList(), _password, CurrentPath, CancellationToken.None));
        _shell.SetClipboardFiles(sel.Select(s => Path.Combine(temp, s.Name)).Where(p => File.Exists(p) || Directory.Exists(p)));
        StatusMessage = $"{sel.Count:N0} item(s) copied. Paste them into any folder in Explorer.";
    }

    /// <summary>Called when the user drags selected entries out of the list. Extracts to a temp folder (size capped).</summary>
    public string[]? PrepareDragFiles()
    {
        if (_archive == null || Selection.Count == 0) return null;
        var total = Selection.Sum(s => Math.Max(0, s.SizeValue));
        if (total > 500L * 1024 * 1024) { _dialogs.ShowInfo("Too large to drag", "Dragging is limited to 500 MB. Use Extract for larger selections."); return null; }
        try
        {
            var archive = _archive; var sel = Selection.ToList(); var pw = _password; var cur = CurrentPath;
            var temp = Task.Run(() => _archives.ExtractToTempAsync(archive, sel.Select(s => s.Path).ToList(), pw, cur, CancellationToken.None)).GetAwaiter().GetResult();
            return sel.Select(s => Path.Combine(temp, s.Name)).Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
        }
        catch (Exception ex) { HandleError(ex); return null; }
    }

    public async Task HandleDropAsync(string[] paths)
    {
        if (paths.Length == 0) return;
        var archivesOnly = paths.All(p => File.Exists(p) && _detector.IsKnownArchiveExtension(p));
        if (archivesOnly && (paths.Length == 1 || !HasArchive)) { await OpenArchiveAsync(paths[0]); return; }
        if (HasArchive && _dialogs.Confirm("Add to archive", $"Add {paths.Length} dropped item(s) to \"{_archive!.Name}\"?", "Add"))
            await ModifyAsync(new ModifyRequest { ArchivePath = _archive.FilePath, Operation = ModifyOperation.Add, Sources = paths, TargetFolder = CurrentPath, Password = _password, Level = _settings.Current.DefaultLevel }, "Adding files");
        else if (!HasArchive) await CreateArchiveAsync(paths, null);
    }

    // ------------------------------------------------------------------ properties
    private void ShowProperties()
    {
        if (_archive == null) return;
        if (Selection.Count != 1) { ShowArchiveProperties(); return; }
        var s = Selection[0]; var e = s.Node.Entry;
        var rows = new List<KeyValuePair<string, string>>
        {
            new("Name", s.Name), new("Path in archive", s.Path), new("Type", s.TypeText),
        };
        if (!s.IsFolder && e != null)
        {
            rows.Add(new("Size", $"{Formatting.Size(e.Size)} ({e.Size:N0} bytes)"));
            if (e.PackedSize is { } ps) rows.Add(new("Packed size", Formatting.Size(ps)));
            if (e.Crc is { } crc) rows.Add(new("CRC-32", ((uint)crc).ToString("X8")));
            if (e.Method != null) rows.Add(new("Method", e.Method));
            rows.Add(new("Encrypted", e.IsEncrypted ? "Yes" : "No"));
            if (e.IsSymbolicLink) rows.Add(new("Symbolic link", e.LinkTarget ?? "yes (skipped on extraction)"));
        }
        else rows.Add(new("Contains", $"{_tree!.Children(s.Path).Count():N0} direct item(s)"));
        if (e?.Modified is { } m) rows.Add(new("Modified", m.ToString("F")));
        _dialogs.ShowProperties(s.Name + " – Properties", rows);
    }

    private void ShowArchiveProperties()
    {
        if (_archive == null) return;
        var a = _archive;
        var rows = new List<KeyValuePair<string, string>>
        {
            new("File", a.FilePath), new("Format", a.FormatDetail), new("Engine", a.EngineName),
            new("Archive size", Formatting.Size(a.ArchiveFileSize)), new("Uncompressed size", Formatting.Size(a.TotalUncompressedSize)),
            new("Files", a.FileCount.ToString("N0")), new("Folders", (_tree?.FolderCount ?? 0).ToString("N0")),
            new("Compression ratio", a.TotalUncompressedSize > 0 ? $"{(double)a.ArchiveFileSize / a.TotalUncompressedSize:P1} of original" : "—"),
            new("Solid", a.IsSolid ? "Yes" : "No"),
            new("Encryption", a.HeadersEncrypted ? "Contents and file names" : a.HasEncryptedEntries ? "File contents only (names visible)" : "None"),
            new("Multi-volume", a.IsMultiVolume ? $"Yes – {a.VolumePaths.Count} volume(s)" : "No"),
            new("Modified", a.ArchiveModified?.ToString("F") ?? "—"),
        };
        if (!string.IsNullOrWhiteSpace(a.Comment)) rows.Add(new("Comment", a.Comment!));
        _dialogs.ShowProperties("Archive properties", rows);
    }

    // ------------------------------------------------------------------ startup arguments (Explorer integration)
    public async Task HandleStartupArgsAsync(string[] args, Action shutdown)
    {
        if (args.Length == 0) return;
        try
        {
            switch (args[0])
            {
                case "--extract-here" or "--extract-to" when args.Length > 1:
                    if (await OpenArchiveAsync(args[1]))
                    {
                        var ok = await ExtractQuickAsync2(args[0] == "--extract-to");
                        if (ok) shutdown();
                    }
                    break;
                case "--create" when args.Length > 2:
                    await CreateArchiveAsync(args.Skip(2), args[1].Equals("7z", StringComparison.OrdinalIgnoreCase) ? ArchiveFormat.SevenZip : ArchiveFormat.Zip);
                    break;
                default:
                    await OpenArchiveAsync(args[0]);
                    break;
            }
        }
        catch (Exception ex) { HandleError(ex); }
    }

    private async Task<bool> ExtractQuickAsync2(bool newFolder)
    {
        var folder = Path.GetDirectoryName(_archive!.FilePath)!;
        var dest = newFolder ? Path.Combine(folder, ExtractDialogViewModel.StripExtension(_archive.Name)) : folder;
        var s = _settings.Current;
        return await ExtractCoreAsync(null, dest, false, s.PreserveFolderStructure, s.DefaultOverwrite);
    }
}

public sealed class RecentViewModel
{
    public RecentViewModel(RecentArchive r)
    {
        Path = r.Path; Name = System.IO.Path.GetFileName(r.Path); Folder = System.IO.Path.GetDirectoryName(r.Path) ?? "";
        Format = r.Format; LastOpened = r.LastOpened.ToString("g"); Exists = File.Exists(r.Path);
    }
    public string Path { get; } public string Name { get; } public string Folder { get; } public string Format { get; } public string LastOpened { get; } public bool Exists { get; }
    public string Detail => Exists ? $"{Format} · opened {LastOpened}" : "File not found – it was moved or deleted";
}

public sealed class PreviewViewModel : ViewModelBase
{
    public string Title { get; private init; } = "";
    public string? Text { get; private init; }
    public ImageSource? Image { get; private init; }
    public string? Notice { get; private init; }
    public bool IsLoading { get; private init; }
    public IReadOnlyList<KeyValuePair<string, string>> Info { get; private init; } = Array.Empty<KeyValuePair<string, string>>();

    public static PreviewViewModel Message(string title, string text) => new() { Title = title, Notice = text };
    public static PreviewViewModel Loading(EntryViewModel e) => new() { Title = e.Name, IsLoading = true, Info = InfoFor(e, null) };

    public static PreviewViewModel From(EntryViewModel e, PreviewResult r)
    {
        ImageSource? img = null; string? notice = r.Message;
        if (r.Kind == PreviewKind.Image && r.ImageBytes != null)
        {
            try
            {
                var bmp = new BitmapImage();
                using var ms = new MemoryStream(r.ImageBytes);
                bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.StreamSource = ms; bmp.EndInit(); bmp.Freeze();
                img = bmp;
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or FileFormatException) { notice = "The image could not be decoded."; }
        }
        if (r.Truncated) notice = (notice != null ? notice + " " : "") + "Only the first 1 MB is shown.";
        return new PreviewViewModel { Title = e.Name, Text = r.Kind == PreviewKind.Text ? r.Text : null, Image = img, Notice = notice, Info = InfoFor(e, r) };
    }

    private static IReadOnlyList<KeyValuePair<string, string>> InfoFor(EntryViewModel e, PreviewResult? r)
    {
        var x = e.Node.Entry;
        var l = new List<KeyValuePair<string, string>> { new("Name", e.Name), new("Extension", Path.GetExtension(e.Name) is { Length: > 0 } ext ? ext : "—"), new("Size", e.SizeText) };
        if (e.PackedText.Length > 0) l.Add(new("Packed", e.PackedText));
        if (e.ModifiedText.Length > 0) l.Add(new("Modified", e.ModifiedText));
        if (x?.IsEncrypted == true) l.Add(new("Encrypted", "Yes"));
        return l;
    }
}
