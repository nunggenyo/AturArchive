using AturArchive.Core.Interfaces;
using Microsoft.Win32;

namespace AturArchive.App.Services;

/// <summary>
/// Optional Explorer integration. Everything lives under HKEY_CURRENT_USER (no admin rights) and is only
/// written when the user presses the button in Settings or selects the option in the installer.
/// </summary>
public sealed class ShellIntegrationService : IShellIntegrationService
{
    private const string Prefix = "AturArchive";
    private const string ProgId = "AturArchive.Archive";
    private static readonly string[] ArchiveExts = { ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".cab", ".iso" };
    private static readonly string[] CreateTargets = { "*", "Directory" };

    private static RegistryKey Classes() => Registry.CurrentUser.CreateSubKey(@"Software\Classes", true)!;

    public bool IsContextMenuRegistered
    {
        get { using var k = Registry.CurrentUser.OpenSubKey($@"Software\Classes\SystemFileAssociations\.zip\shell\{Prefix}.ExtractHere"); return k != null; }
    }

    public bool AreAssociationsRegistered
    {
        get { using var k = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ProgId}\shell\open\command"); return k != null; }
    }

    private static void Verb(RegistryKey root, string path, string title, string command, string exe)
    {
        using var k = root.CreateSubKey(path)!;
        k.SetValue("", title); k.SetValue("Icon", $"\"{exe}\",0");
        using var c = k.CreateSubKey("command")!;
        c.SetValue("", command);
    }

    public void RegisterContextMenu(string exe)
    {
        using var classes = Classes();
        foreach (var ext in new[] { ".zip", ".rar", ".7z" })
        {
            var b = $@"SystemFileAssociations\{ext}\shell";
            Verb(classes, $@"{b}\{Prefix}.Open", "Open with Atur Archive", $"\"{exe}\" \"%1\"", exe);
            Verb(classes, $@"{b}\{Prefix}.ExtractHere", "Atur Archive: Extract Here", $"\"{exe}\" --extract-here \"%1\"", exe);
            Verb(classes, $@"{b}\{Prefix}.ExtractTo", "Atur Archive: Extract to folder", $"\"{exe}\" --extract-to \"%1\"", exe);
        }
        foreach (var t in CreateTargets)
        {
            Verb(classes, $@"{t}\shell\{Prefix}.CreateZip", "Atur Archive: Create ZIP", $"\"{exe}\" --create zip \"%1\"", exe);
            Verb(classes, $@"{t}\shell\{Prefix}.Create7z", "Atur Archive: Create 7Z", $"\"{exe}\" --create 7z \"%1\"", exe);
        }
    }

    public void UnregisterContextMenu()
    {
        using var classes = Classes();
        foreach (var ext in new[] { ".zip", ".rar", ".7z" })
            foreach (var v in new[] { "Open", "ExtractHere", "ExtractTo" })
                classes.DeleteSubKeyTree($@"SystemFileAssociations\{ext}\shell\{Prefix}.{v}", false);
        foreach (var t in CreateTargets)
            foreach (var v in new[] { "CreateZip", "Create7z" })
                classes.DeleteSubKeyTree($@"{t}\shell\{Prefix}.{v}", false);
    }

    /// <summary>Registers Atur Archive as an available "Open with" handler; it never takes over the default association silently.</summary>
    public void RegisterAssociations(string exe)
    {
        using var classes = Classes();
        using (var k = classes.CreateSubKey(ProgId)!) { k.SetValue("", "Archive (Atur Archive)"); using var i = k.CreateSubKey("DefaultIcon")!; i.SetValue("", $"\"{exe}\",0"); }
        using (var c = classes.CreateSubKey($@"{ProgId}\shell\open\command")!) c.SetValue("", $"\"{exe}\" \"%1\"");
        foreach (var ext in ArchiveExts)
            using (var k = classes.CreateSubKey($@"{ext}\OpenWithProgids")!) k.SetValue(ProgId, new byte[0], RegistryValueKind.None);
    }

    public void UnregisterAssociations()
    {
        using var classes = Classes();
        foreach (var ext in ArchiveExts)
            using (var k = classes.OpenSubKey($@"{ext}\OpenWithProgids", true)) k?.DeleteValue(ProgId, false);
        classes.DeleteSubKeyTree(ProgId, false);
    }
}
