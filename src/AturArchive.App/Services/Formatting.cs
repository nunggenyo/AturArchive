using System.Globalization;

namespace AturArchive.App.Services;

public static class Formatting
{
    public static string Size(long bytes)
    {
        string[] u = { "B", "KB", "MB", "GB", "TB" };
        double v = bytes; var i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{bytes:N0} B" : $"{v.ToString(v >= 100 ? "0" : "0.#", CultureInfo.CurrentCulture)} {u[i]}";
    }

    public static string Duration(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";

    public static string Glyph(string name, bool isDir)
    {
        if (isDir) return "\uE8B7";
        return Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" or ".svg" or ".ico" => "\uEB9F",
            ".mp3" or ".wav" or ".flac" or ".ogg" or ".m4a" => "\uE8D6",
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" => "\uE714",
            ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".bz2" or ".xz" or ".cab" or ".iso" => "\uE7B8",
            ".cs" or ".js" or ".ts" or ".py" or ".json" or ".xml" or ".html" or ".css" or ".cpp" or ".h" => "\uE943",
            ".exe" or ".dll" or ".msi" or ".bat" or ".cmd" or ".ps1" => "\uE756",
            _ => "\uE8A5"
        };
    }

    public static string TypeName(string name, bool isDir)
    {
        if (isDir) return "File folder";
        var ext = Path.GetExtension(name);
        return ext.Length > 1 ? ext[1..].ToUpperInvariant() + " file" : "File";
    }
}
