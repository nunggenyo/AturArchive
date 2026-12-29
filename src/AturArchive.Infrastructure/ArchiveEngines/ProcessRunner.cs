using System.Diagnostics;
using System.Text;

namespace AturArchive.Infrastructure.ArchiveEngines;

public sealed record ProcessResult(int ExitCode, string Output, string Error);

/// <summary>Runs an external console tool without a shell. Arguments are passed as an argument list (no injection).</summary>
public static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(string exe, IEnumerable<string> args, string? workingDir, string? stdin,
        Action<string>? onSegment, CancellationToken ct, int maxCapture = 4 * 1024 * 1024)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false)
        };
        if (workingDir != null) psi.WorkingDirectory = workingDir;
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = new Process { StartInfo = psi };
        proc.Start();
        using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(true); } catch (InvalidOperationException) { /* already exited */ } });

        var output = new StringBuilder();
        var error = new StringBuilder();
        var outTask = Task.Run(async () =>
        {
            var seg = new StringBuilder();
            var buf = new char[1024];
            int n;
            while ((n = await proc.StandardOutput.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false)) > 0)
            {
                for (var i = 0; i < n; i++)
                {
                    var c = buf[i];
                    if (c is '\r' or '\n')
                    {
                        if (seg.Length > 0) { var s = seg.ToString(); seg.Clear(); Emit(s); }
                        if (c == '\n' && output.Length < maxCapture) output.Append('\n');
                    }
                    else if (c != '\b') seg.Append(c);
                }
            }
            if (seg.Length > 0) Emit(seg.ToString());
            void Emit(string s) { if (output.Length < maxCapture) output.Append(s); onSegment?.Invoke(s); }
        });
        var errTask = Task.Run(async () =>
        {
            var line = await proc.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
            lock (error) error.Append(line);
        });

        try
        {
            if (stdin != null) await proc.StandardInput.WriteAsync(stdin).ConfigureAwait(false);
            proc.StandardInput.Close();
        }
        catch (IOException) { /* process ended before reading stdin */ }

        await proc.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        await Task.WhenAll(outTask, errTask.ContinueWith(_ => { }, TaskScheduler.Default)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return new ProcessResult(proc.ExitCode, output.ToString(), error.ToString());
    }

    /// <summary>Runs a tool and streams its raw stdout into <paramref name="sink"/> (used for -so previews).</summary>
    public static async Task<ProcessResult> RunToStreamAsync(string exe, IEnumerable<string> args, string? stdin, Stream sink, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true, StandardErrorEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false)
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = new Process { StartInfo = psi };
        proc.Start();
        using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(true); } catch (InvalidOperationException) { /* exited */ } });
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        try
        {
            if (stdin != null) await proc.StandardInput.WriteAsync(stdin).ConfigureAwait(false);
            proc.StandardInput.Close();
        }
        catch (IOException) { /* ignore */ }
        Exception? copyError = null;
        try { await proc.StandardOutput.BaseStream.CopyToAsync(sink, 81920, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            copyError = ex; // limit reached or sink failure: stop the tool, keep what we have
            try { if (!proc.HasExited) proc.Kill(true); } catch (InvalidOperationException) { /* exited */ }
        }
        await proc.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        var err = await errTask.ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (copyError != null) throw copyError;
        return new ProcessResult(proc.ExitCode, "", err);
    }
}
