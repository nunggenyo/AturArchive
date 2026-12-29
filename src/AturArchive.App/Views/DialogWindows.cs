using System.Windows;
using System.Windows.Controls;
using AturArchive.App.ViewModels;
using AturArchive.Core.Abstractions;
using AturArchive.Core.Enums;
using AturArchive.Core.Models;

namespace AturArchive.App.Views;

public partial class PasswordWindow : Window
{
    public ArchivePassword? Result { get; private set; }
    public PasswordWindow(string archive, string? message)
    {
        InitializeComponent();
        Info.Text = (message ?? "This archive is password protected.") + "\n\n" + archive;
        Loaded += (_, _) => Pw.Focus();
    }
    private void Show_Changed(object s, RoutedEventArgs e)
    {
        var show = Show.IsChecked == true;
        if (show) { Plain.Text = Pw.Password; Plain.Visibility = Visibility.Visible; Pw.Visibility = Visibility.Collapsed; Plain.Focus(); }
        else { Pw.Password = Plain.Text; Plain.Text = ""; Pw.Visibility = Visibility.Visible; Plain.Visibility = Visibility.Collapsed; Pw.Focus(); }
    }
    private void Ok_Click(object s, RoutedEventArgs e)
    {
        var text = Show.IsChecked == true ? Plain.Text : Pw.Password;
        if (text.Length == 0) return;
        Result = new ArchivePassword(text);
        Pw.Clear(); Plain.Text = "";
        DialogResult = true;
    }
}

public partial class ConflictWindow : Window
{
    public ConflictDecision Decision { get; private set; } = ConflictDecision.Cancel;
    public ConflictWindow(ConflictInfo info)
    {
        InitializeComponent();
        Path.Text = info.ExistingPath;
        Old.Text = $"{Services.Formatting.Size(info.ExistingSize)}\n{info.ExistingModified:g}";
        New.Text = $"{Services.Formatting.Size(info.IncomingSize)}\n{(info.IncomingModified?.ToString("g") ?? "unknown date")}";
    }
    private void Choice_Click(object s, RoutedEventArgs e) { Decision = Enum.Parse<ConflictDecision>((string)((Button)s).Tag); DialogResult = true; }
}

public partial class TextPromptWindow : Window
{
    public string? Result { get; private set; }
    public TextPromptWindow(string title, string prompt, string initial)
    {
        InitializeComponent(); Title = title; Prompt.Text = prompt; Input.Text = initial;
        Loaded += (_, _) => { Input.Focus(); var dot = initial.LastIndexOf('.'); Input.Select(0, dot > 0 ? dot : initial.Length); };
    }
    private void Ok_Click(object s, RoutedEventArgs e) { Result = Input.Text.Trim(); DialogResult = true; }
}

public partial class PropertiesWindow : Window
{
    public PropertiesWindow(string title, IReadOnlyList<KeyValuePair<string, string>> rows) { InitializeComponent(); Title = title; DataContext = rows; }
}

public partial class ProgressWindow : Window
{
    private readonly ProgressViewModel _vm;
    public bool AllowClose { get; set; }
    public ProgressWindow(ProgressViewModel vm) { InitializeComponent(); DataContext = _vm = vm; }
    private void Window_Closing(object? s, System.ComponentModel.CancelEventArgs e)
    {
        if (AllowClose) return;
        e.Cancel = true;               // closing the window means "cancel"; the window closes itself once the operation has stopped
        if (_vm.CancelCommand.CanExecute(null)) _vm.CancelCommand.Execute(null);
    }
}

public partial class TestResultsWindow : Window
{
    public TestResultsWindow(string archive, TestReport r)
    {
        InitializeComponent();
        Title = "Test results – " + archive;
        (Glyph.Text, Status.Text, Glyph.Foreground) = r.Status switch
        {
            TestStatus.Verified => ("\uE73E", "Archive verified – all entries are intact", (System.Windows.Media.Brush)FindResource("SuccessBrush")),
            TestStatus.PartiallyVerified => ("\uE7BA", "Only partially verified", (System.Windows.Media.Brush)FindResource("WarningBrush")),
            TestStatus.Failed => ("\uE711", "Errors found – the archive is damaged", (System.Windows.Media.Brush)FindResource("DangerBrush")),
            _ => ("\uE711", "Test cancelled", (System.Windows.Media.Brush)FindResource("WarningBrush"))
        };
        Sub.Text = $"Engine: {r.EngineName} · {r.Duration.TotalSeconds:0.0} s";
        Total.Text = r.TotalEntries.ToString("N0"); Ok.Text = r.Passed.ToString("N0"); Bad.Text = r.Failed.ToString("N0"); Unv.Text = r.NotVerifiable.ToString("N0");
        var lines = new List<string>();
        if (r.Status == TestStatus.PartiallyVerified) lines.Add("⚠ This archive is NOT reported as fully verified because some entries could not be checked.");
        lines.AddRange(r.Errors.Select(x => $"✖ {x.EntryPath}: {x.Message}"));
        lines.AddRange(r.Unverified.Take(200).Select(x => $"🔒 {x.EntryPath}: {x.Message}"));
        if (r.Unverified.Count > 200) lines.Add($"… and {r.Unverified.Count - 200} more encrypted entries.");
        lines.AddRange(r.Notes.Select(n => "ℹ " + n));
        if (lines.Count == 0) lines.Add("No problems were found.");
        Details.ItemsSource = lines;
    }
}

public partial class ExtractWindow : Window
{
    private readonly ExtractDialogViewModel _vm;
    public ExtractWindow(ExtractDialogViewModel vm) { InitializeComponent(); DataContext = _vm = vm; }
    private void Ok_Click(object s, RoutedEventArgs e) { if (_vm.Validate()) DialogResult = true; }
}

public partial class CreateArchiveWindow : Window
{
    private readonly CreateArchiveViewModel _vm;
    private readonly Func<string, bool> _confirmOverwrite;
    public CreateRequest? Result { get; private set; }
    public CreateArchiveWindow(CreateArchiveViewModel vm, Func<string, bool> confirmOverwrite) { InitializeComponent(); DataContext = _vm = vm; _confirmOverwrite = confirmOverwrite; }

    private void Pw_Changed(object s, RoutedEventArgs e) { _vm.Password = Pw.Password; _vm.ConfirmPassword = Pw2.Password; _vm.Error = null; }
    private void PwPlain_Changed(object s, TextChangedEventArgs e) { _vm.Password = PwPlain.Text; _vm.ConfirmPassword = Pw2Plain.Text; _vm.Error = null; }
    private void ShowPw_Changed(object s, RoutedEventArgs e)
    {
        var show = ShowPw.IsChecked == true;
        if (show) { PwPlain.Text = Pw.Password; Pw2Plain.Text = Pw2.Password; } else { Pw.Password = PwPlain.Text; Pw2.Password = Pw2Plain.Text; PwPlain.Text = Pw2Plain.Text = ""; }
        Pw.Visibility = Pw2.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        PwPlain.Visibility = Pw2Plain.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Ok_Click(object s, RoutedEventArgs e)
    {
        var probe = Path.Combine(_vm.Destination.Trim(), _vm.OutputFileName);
        if (Path.IsPathRooted(probe) && File.Exists(probe) && !_confirmOverwrite(probe)) return;
        if (!_vm.TryBuild(out var req)) return;
        Result = req;
        Pw.Clear(); Pw2.Clear(); PwPlain.Text = Pw2Plain.Text = "";
        DialogResult = true;
    }
}

public partial class SettingsWindow : Window
{
    public SettingsWindow(SettingsViewModel vm) { InitializeComponent(); DataContext = vm; vm.RequestClose += (_, _) => DialogResult = true; }
}
