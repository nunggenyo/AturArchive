using System.Diagnostics;
using AturArchive.Core.Models;

namespace AturArchive.Infrastructure.Services;

/// <summary>Computes throughput, elapsed and ETA and throttles UI notifications.</summary>
public sealed class ProgressTracker
{
    private readonly IProgress<OperationProgress>? _progress;
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private long _lastReportMs = -1000;
    private string? _current;
    private long _fileBytes, _fileSize, _bytes;
    private int _files;

    public int TotalFiles { get; set; }
    public long TotalBytes { get; set; }
    public long BytesProcessed => _bytes;
    public TimeSpan Elapsed => _sw.Elapsed;

    public ProgressTracker(IProgress<OperationProgress>? progress, int totalFiles, long totalBytes)
    {
        _progress = progress; TotalFiles = totalFiles; TotalBytes = totalBytes;
    }

    public void StartFile(string name, long size)
    {
        _current = name; _fileSize = size; _fileBytes = 0;
        Report(true);
    }

    public void AddBytes(long n)
    {
        _bytes += n; _fileBytes += n;
        Report(false);
    }

    public void SetBytes(long fileBytes)
    {
        var delta = fileBytes - _fileBytes;
        if (delta > 0) { _bytes += delta; _fileBytes = fileBytes; Report(false); }
    }

    public void FinishFile()
    {
        _files++;
        _fileBytes = _fileSize;
        Report(true);
    }

    public void SetOverallFraction(double fraction, string? current = null)
    {
        fraction = Math.Clamp(fraction, 0, 1);
        if (current != null) _current = current;
        _bytes = (long)(fraction * TotalBytes);
        if (TotalFiles > 0) _files = (int)(fraction * TotalFiles);
        Report(false);
    }

    public void SetFilesProcessed(int n) { _files = n; Report(false); }

    public void Message(string message, bool indeterminate = true)
        => _progress?.Report(new OperationProgress { Message = message, IsIndeterminate = indeterminate, Elapsed = _sw.Elapsed, TotalFiles = TotalFiles, TotalBytes = TotalBytes, BytesProcessed = _bytes });

    public void Complete() => Report(true);

    private void Report(bool force)
    {
        if (_progress is null) return;
        var ms = _sw.ElapsedMilliseconds;
        if (!force && ms - _lastReportMs < 80) return;
        _lastReportMs = ms;
        TimeSpan? remaining = null;
        if (TotalBytes > 0 && _bytes > 0 && ms > 500)
        {
            var rate = _bytes / _sw.Elapsed.TotalSeconds;
            if (rate > 0) remaining = TimeSpan.FromSeconds(Math.Max(0, (TotalBytes - _bytes) / rate));
        }
        _progress.Report(new OperationProgress
        {
            CurrentEntry = _current, FilesProcessed = _files, TotalFiles = TotalFiles, BytesProcessed = _bytes, TotalBytes = TotalBytes,
            CurrentFileBytes = _fileBytes, CurrentFileSize = _fileSize, Elapsed = _sw.Elapsed, Remaining = remaining
        });
    }
}
