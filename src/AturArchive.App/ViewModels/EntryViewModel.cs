using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using AturArchive.App.Services;
using AturArchive.Core.Models;

namespace AturArchive.App.ViewModels;

public sealed class EntryViewModel
{
    public ArchiveTree.Node Node { get; }
    public EntryViewModel(ArchiveTree.Node node, bool showFullPath)
    {
        Node = node;
        var e = node.Entry;
        Name = node.Name; IsFolder = node.IsDirectory;
        Glyph = Formatting.Glyph(node.Name, node.IsDirectory);
        TypeText = Formatting.TypeName(node.Name, node.IsDirectory);
        SizeValue = node.IsDirectory ? -1 : e?.Size ?? 0;
        SizeText = node.IsDirectory ? "" : Formatting.Size(SizeValue);
        PackedValue = node.IsDirectory ? -1 : e?.PackedSize ?? -1;
        PackedText = PackedValue >= 0 ? Formatting.Size(PackedValue) : "";
        Modified = e?.Modified;
        ModifiedText = Modified?.ToString("g") ?? "";
        var parent = node.Path.Contains('/') ? node.Path[..node.Path.LastIndexOf('/')] : "";
        PathText = showFullPath || parent.Length > 0 ? node.Path : "";
        IsEncrypted = e?.IsEncrypted ?? false;
        IsLink = e?.IsSymbolicLink ?? false;
    }
    public string Name { get; }
    public bool IsFolder { get; }
    public string Glyph { get; }
    public string TypeText { get; }
    public long SizeValue { get; }
    public string SizeText { get; }
    public long PackedValue { get; }
    public string PackedText { get; }
    public DateTime? Modified { get; }
    public string ModifiedText { get; }
    public string PathText { get; }
    public bool IsEncrypted { get; }
    public bool IsLink { get; }
    public string Path => Node.Path;
}

/// <summary>Observable list that can swap its whole content with a single change notification (large archives).</summary>
public sealed class BulkCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        Items.Clear();
        foreach (var i in items) Items.Add(i);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

public sealed class BreadcrumbItem
{
    public required string Label { get; init; }
    public required string Path { get; init; }
    public bool IsRoot { get; init; }
}
