using AturArchive.Core.Abstractions;
using AturArchive.Core.Enums;
using AturArchive.Core.Models;
using AturArchive.App.ViewModels;

namespace AturArchive.App.Services;

public sealed record ExtractDialogResult(string Destination, bool OpenAfter, bool PreserveStructure, OverwriteMode Overwrite, bool SelectedOnly);

/// <summary>All user interaction goes through this abstraction so view models stay free of UI types.</summary>
public interface IDialogService
{
    string? PickArchiveFile(string? initialDir);
    string[]? PickFiles(string title);
    string? PickFolder(string title, string? initial);
    string? PickSaveArchive(string suggestedName, string? initialDir, string filter, string defaultExt);
    ArchivePassword? AskPassword(string archiveName, string? message);
    ExtractDialogResult? ShowExtract(ExtractDialogViewModel vm);
    CreateRequest? ShowCreateArchive(CreateArchiveViewModel vm);
    void ShowTestResults(string archiveName, TestReport report);
    void ShowProperties(string title, IReadOnlyList<KeyValuePair<string, string>> rows);
    bool ShowSettings(SettingsViewModel vm);
    bool Confirm(string title, string message, string okText = "OK", bool danger = false);
    void ShowError(string title, string message, string? details = null);
    void ShowInfo(string title, string message);
    string? AskText(string title, string prompt, string initial);
    Task<ConflictDecision> AskConflictAsync(ConflictInfo info);
    Task<T> RunWithProgressAsync<T>(string title, Func<IProgress<OperationProgress>, CancellationToken, Task<T>> work, Action<OperationProgress>? mirror = null);
}

public interface IShellService
{
    void OpenWithDefaultApp(string path);
    void OpenFolder(string path);
    void SetClipboardFiles(IEnumerable<string> paths);
    void AddToRecentJumpList(string path);
    string ExecutablePath { get; }
}

public interface IThemeService
{
    void Apply(ThemeMode mode);
    bool IsDark { get; }
}
