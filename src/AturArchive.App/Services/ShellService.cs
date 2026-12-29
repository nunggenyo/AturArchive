using System.Diagnostics;
using System.Windows;
using System.Windows.Shell;
using AturArchive.Core.Enums;
using ThemeMode = AturArchive.Core.Enums.ThemeMode;
using Microsoft.Win32;

namespace AturArchive.App.Services;

public sealed class ShellService : IShellService
{
    public string ExecutablePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "AturArchive.exe");

    /// <summary>Opens a file the user explicitly asked for with its associated application. Never used automatically.</summary>
    public void OpenWithDefaultApp(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    public void OpenFolder(string path) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });

    public void SetClipboardFiles(IEnumerable<string> paths)
    {
        var list = new System.Collections.Specialized.StringCollection();
        foreach (var p in paths) list.Add(p);
        Clipboard.SetFileDropList(list);
    }

    public void AddToRecentJumpList(string path)
    {
        try { JumpList.AddToRecentCategory(path); } catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { /* taskbar integration is optional */ }
    }
}

public sealed class ThemeService : IThemeService
{
    public bool IsDark { get; private set; }

    public void Apply(ThemeMode mode)
    {
        IsDark = mode == ThemeMode.Dark || mode == ThemeMode.System && SystemUsesDarkTheme();
        var dict = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Themes/{(IsDark ? "Dark" : "Light")}.xaml", UriKind.Absolute) };
        var merged = Application.Current.Resources.MergedDictionaries;
        if (merged.Count > 0) merged[0] = dict; else merged.Add(dict);
    }

    private static bool SystemUsesDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { return false; }
    }
}
