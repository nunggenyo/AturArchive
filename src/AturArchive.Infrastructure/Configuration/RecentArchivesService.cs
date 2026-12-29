using System.Text.Json;
using AturArchive.Core.Enums;
using AturArchive.Core.Interfaces;
using AturArchive.Core.Models;
using AturArchive.Infrastructure.Storage;
using Serilog;

namespace AturArchive.Infrastructure.Configuration;

public sealed class RecentArchivesService : IRecentArchivesService
{
    private const int MaxItems = 30;
    private readonly AppPaths _paths;
    private readonly ILogger _log;
    private readonly List<RecentArchive> _items = new();
    private readonly object _lock = new();

    public event EventHandler? Changed;

    public RecentArchivesService(AppPaths paths, ILogger log)
    {
        _paths = paths; _log = log;
        try
        {
            if (File.Exists(paths.RecentFile))
                _items.AddRange(JsonSerializer.Deserialize<List<RecentArchive>>(File.ReadAllText(paths.RecentFile)) ?? new());
        }
        catch (Exception ex) when (ex is JsonException or IOException) { _log.Warning(ex, "Recent archive list could not be read"); }
    }

    public IReadOnlyList<RecentArchive> Items { get { lock (_lock) return _items.OrderByDescending(i => i.LastOpened).ToList(); } }

    public void Add(string path, ArchiveFormat format)
    {
        lock (_lock)
        {
            _items.RemoveAll(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
            _items.Add(new RecentArchive { Path = path, Format = format.ToString(), LastOpened = DateTime.Now });
            if (_items.Count > MaxItems) _items.RemoveRange(0, _items.Count - MaxItems);
            Persist();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Remove(string path)
    {
        lock (_lock) { _items.RemoveAll(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase)); Persist(); }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        lock (_lock) { _items.Clear(); Persist(); }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Persist()
    {
        try { File.WriteAllText(_paths.RecentFile, JsonSerializer.Serialize(_items)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Warning(ex, "Recent archive list could not be saved"); }
    }
}
