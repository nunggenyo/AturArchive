using AturArchive.Core.Exceptions;
using AturArchive.Core.Enums;
using AturArchive.Core.Models;

namespace AturArchive.Infrastructure.Services;

/// <summary>Expands the user's files/folders into a flat list of files with their archive entry names.</summary>
public static class SourceEnumerator
{
    public static List<SourceFile> Enumerate(CreateRequest request)
    {
        var result = new List<SourceFile>();
        var output = Path.GetFullPath(request.OutputPath);
        var excluded = new HashSet<string>(request.ExcludedExtensions
            .Select(e => e.Trim().TrimStart('.').ToLowerInvariant()).Where(e => e.Length > 0));
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool Skip(FileSystemInfo fi)
        {
            if (fi.Attributes.HasFlag(FileAttributes.ReparsePoint)) return true; // never follow links
            if (request.ExcludeHidden && fi.Attributes.HasFlag(FileAttributes.Hidden)) return true;
            if (fi is FileInfo f)
            {
                if (excluded.Contains(f.Extension.TrimStart('.').ToLowerInvariant())) return true;
                if (f.FullName.StartsWith(output, StringComparison.OrdinalIgnoreCase)) return true; // the archive itself (and its volumes)
            }
            return false;
        }

        foreach (var src in request.Sources)
        {
            if (File.Exists(src))
            {
                var fi = new FileInfo(src);
                if (Skip(fi)) continue;
                Add(result, names, new SourceFile(fi.FullName, fi.Name, fi.Length, fi.LastWriteTimeUtc), request.PreserveFolderStructure);
            }
            else if (Directory.Exists(src))
            {
                var root = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(src)));
                if (root.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                var prefix = request.PreserveFolderStructure ? root.Name + "/" : "";
                WalkDirectory(root, root.FullName, prefix, request, Skip, result, names);
                if (request.PreserveFolderStructure && !root.EnumerateFileSystemInfos().Any())
                    result.Add(new SourceFile(root.FullName, root.Name, 0, root.LastWriteTimeUtc, true));
            }
            else throw new ArchiveException(ArchiveErrorKind.InvalidDestination, $"The source \"{src}\" no longer exists.");
        }
        return result;
    }

    private static void WalkDirectory(DirectoryInfo dir, string root, string prefix, CreateRequest req, Func<FileSystemInfo, bool> skip, List<SourceFile> result, HashSet<string> names)
    {
        IEnumerable<FileSystemInfo> children;
        try { children = dir.EnumerateFileSystemInfos().ToList(); }
        catch (UnauthorizedAccessException) { return; }
        foreach (var child in children)
        {
            if (skip(child)) continue;
            var rel = child.FullName[root.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Replace('\\', '/');
            if (child is DirectoryInfo d)
            {
                if (req.PreserveFolderStructure && !d.EnumerateFileSystemInfos().Any())
                    result.Add(new SourceFile(d.FullName, prefix + rel, 0, d.LastWriteTimeUtc, true));
                WalkDirectory(d, root, prefix, req, skip, result, names);
            }
            else if (child is FileInfo f)
            {
                Add(result, names, new SourceFile(f.FullName, req.PreserveFolderStructure ? prefix + rel : f.Name, f.Length, f.LastWriteTimeUtc), req.PreserveFolderStructure);
            }
        }
    }

    private static void Add(List<SourceFile> list, HashSet<string> names, SourceFile file, bool preserve)
    {
        var name = file.EntryName;
        if (!preserve)
        {
            // flattening may create duplicates; make them unique instead of silently overwriting one another
            var stem = Path.GetFileNameWithoutExtension(name); var ext = Path.GetExtension(name); var i = 1;
            while (!names.Add(name)) name = $"{stem} ({i++}){ext}";
        }
        else names.Add(name);
        list.Add(file with { EntryName = name });
    }
}
