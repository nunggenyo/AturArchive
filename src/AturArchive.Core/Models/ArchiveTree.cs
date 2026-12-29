namespace AturArchive.Core.Models;

/// <summary>Folder hierarchy built once from the flat entry list. Implicit folders (without entries) are synthesized.</summary>
public sealed class ArchiveTree
{
    public sealed record Node(string Name, string Path, bool IsDirectory, ArchiveEntry? Entry);

    private readonly Dictionary<string, Dictionary<string, Node>> _children = new(StringComparer.Ordinal);
    private readonly List<Node> _all = new();

    public IReadOnlyList<Node> All => _all;
    public int FileCount => _all.Count(n => !n.IsDirectory);
    public int FolderCount => _all.Count(n => n.IsDirectory);

    public static string Normalize(string raw) =>
        string.Join('/', raw.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(s => s != "."));

    public ArchiveTree(IEnumerable<ArchiveEntry> entries)
    {
        foreach (var e in entries)
        {
            var parts = Normalize(e.Path).Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            var parent = "";
            for (var i = 0; i < parts.Length; i++)
            {
                var last = i == parts.Length - 1;
                var path = parent.Length == 0 ? parts[i] : parent + "/" + parts[i];
                var isDir = !last || e.IsDirectory;
                if (!_children.TryGetValue(parent, out var map)) _children[parent] = map = new Dictionary<string, Node>(StringComparer.Ordinal);
                if (!map.TryGetValue(parts[i], out var existing) || (last && existing.Entry is null))
                {
                    var node = new Node(parts[i], path, isDir, last ? e : null);
                    if (existing != null) _all.Remove(existing);
                    map[parts[i]] = node; _all.Add(node);
                }
                parent = path;
            }
        }
    }

    public IEnumerable<Node> Children(string folder) =>
        _children.TryGetValue(folder, out var map) ? map.Values : Enumerable.Empty<Node>();

    public bool FolderExists(string folder) => folder.Length == 0 || _children.ContainsKey(folder);

    public IEnumerable<Node> Search(string text) =>
        _all.Where(n => n.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || n.Path.Contains(text, StringComparison.OrdinalIgnoreCase));
}
