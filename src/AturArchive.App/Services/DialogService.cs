using System.Windows;
using AturArchive.App.ViewModels;
using AturArchive.App.Views;
using AturArchive.Core.Abstractions;
using AturArchive.Core.Enums;
using AturArchive.Core.Models;
using Microsoft.Win32;

namespace AturArchive.App.Services;

public sealed class DialogService : IDialogService
{
    private static Window? Owner => Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.MainWindow;

    // WindowStartupLocation is not a dependency property, so it cannot be set from the DialogWindow style.
    private T Show<T>(T window) where T : Window { window.Owner = Owner; window.WindowStartupLocation = WindowStartupLocation.CenterOwner; return window; }

    public string? PickArchiveFile(string? initialDir)
    {
        var d = new OpenFileDialog
        {
            Title = "Open archive", CheckFileExists = true,
            Filter = "Archives|*.zip;*.rar;*.7z;*.tar;*.gz;*.tgz;*.bz2;*.tbz2;*.xz;*.txz;*.cab;*.iso;*.001;*.z01;*.r00;*.cbz;*.jar|All files|*.*"
        };
        if (!string.IsNullOrEmpty(initialDir) && Directory.Exists(initialDir)) d.InitialDirectory = initialDir;
        return d.ShowDialog(Owner) == true ? d.FileName : null;
    }

    public string[]? PickFiles(string title)
    {
        var d = new OpenFileDialog { Title = title, Multiselect = true, CheckFileExists = true };
        return d.ShowDialog(Owner) == true ? d.FileNames : null;
    }

    public string? PickFolder(string title, string? initial)
    {
        var d = new OpenFolderDialog { Title = title };
        if (!string.IsNullOrEmpty(initial) && Directory.Exists(initial)) d.InitialDirectory = initial;
        return d.ShowDialog(Owner) == true ? d.FolderName : null;
    }

    public string? PickSaveArchive(string suggestedName, string? initialDir, string filter, string defaultExt)
    {
        var d = new SaveFileDialog { Title = "Save archive as", FileName = suggestedName, Filter = filter, DefaultExt = defaultExt, OverwritePrompt = true };
        if (!string.IsNullOrEmpty(initialDir)) d.InitialDirectory = initialDir;
        return d.ShowDialog(Owner) == true ? d.FileName : null;
    }

    public ArchivePassword? AskPassword(string archiveName, string? message)
    {
        var w = Show(new PasswordWindow(archiveName, message));
        return w.ShowDialog() == true ? w.Result : null;
    }

    public ExtractDialogResult? ShowExtract(ExtractDialogViewModel vm) => Show(new ExtractWindow(vm)).ShowDialog() == true ? vm.ToResult() : null;

    public CreateRequest? ShowCreateArchive(CreateArchiveViewModel vm)
    {
        var w = Show(new CreateArchiveWindow(vm, path => Confirm("Replace existing archive?", $"\"{Path.GetFileName(path)}\" already exists in this folder.\nDo you want to replace it?", "Replace", true)));
        return w.ShowDialog() == true ? w.Result : null;
    }

    public void ShowTestResults(string archiveName, TestReport report) => Show(new TestResultsWindow(archiveName, report)).ShowDialog();
    public void ShowProperties(string title, IReadOnlyList<KeyValuePair<string, string>> rows) => Show(new PropertiesWindow(title, rows)).ShowDialog();
    public bool ShowSettings(SettingsViewModel vm) => Show(new SettingsWindow(vm)).ShowDialog() == true;

    public bool Confirm(string title, string message, string okText = "OK", bool danger = false)
        => MessageBox.Show(Owner!, message, title, MessageBoxButton.OKCancel, danger ? MessageBoxImage.Warning : MessageBoxImage.Question) == MessageBoxResult.OK;

    public void ShowError(string title, string message, string? details = null)
        => MessageBox.Show(Owner!, message + (details != null ? "\n\nDetails are written to the log." : ""), title, MessageBoxButton.OK, MessageBoxImage.Error);

    public void ShowInfo(string title, string message) => MessageBox.Show(Owner!, message, title, MessageBoxButton.OK, MessageBoxImage.Information);

    public string? AskText(string title, string prompt, string initial)
    {
        var w = Show(new TextPromptWindow(title, prompt, initial));
        return w.ShowDialog() == true ? w.Result : null;
    }

    public Task<ConflictDecision> AskConflictAsync(ConflictInfo info)
    {
        // called from a worker thread during extraction: marshal to the UI thread and wait for the answer
        return Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var w = Show(new ConflictWindow(info));
            return w.ShowDialog() == true ? w.Decision : ConflictDecision.Cancel;
        }).Task;
    }

    public async Task<T> RunWithProgressAsync<T>(string title, Func<IProgress<OperationProgress>, CancellationToken, Task<T>> work, Action<OperationProgress>? mirror = null)
    {
        using var cts = new CancellationTokenSource();
        var vm = new ProgressViewModel(title, () => cts.Cancel());
        var win = Show(new ProgressWindow(vm));
        var progress = new Progress<OperationProgress>(p => { vm.Update(p); mirror?.Invoke(p); });
        var task = Task.Run(() => work(progress, cts.Token));
        _ = task.ContinueWith(_ => Application.Current.Dispatcher.Invoke(() => { win.AllowClose = true; win.Close(); }), TaskScheduler.Default);
        if (!task.IsCompleted) win.ShowDialog();
        return await task;
    }
}
