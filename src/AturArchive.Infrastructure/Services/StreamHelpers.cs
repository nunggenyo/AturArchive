using System.IO.Hashing;
using AturArchive.Core.Exceptions;

namespace AturArchive.Infrastructure.Services;

/// <summary>Read-only pass-through stream that computes CRC-32 and verifies it when the end of the stream is reached.</summary>
public sealed class CrcVerifyingStream : Stream
{
    private readonly Stream _inner;
    private readonly long _expected;
    private readonly string _name;
    private readonly Crc32 _crc = new();
    private bool _checked;

    public CrcVerifyingStream(Stream inner, long expectedCrc, string name) { _inner = inner; _expected = expectedCrc; _name = name; }

    public override int Read(byte[] buffer, int offset, int count) => Track(_inner.Read(buffer, offset, count), buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer) => Track(_inner.Read(buffer), buffer);
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        var n = await _inner.ReadAsync(buffer, ct).ConfigureAwait(false);
        return Track(n, buffer.Span);
    }

    private int Track(int n, Span<byte> data)
    {
        if (n > 0) _crc.Append(data[..n]);
        else if (!_checked)
        {
            _checked = true;
            var actual = _crc.GetCurrentHashAsUInt32();
            if (actual != (uint)_expected)
                throw new InvalidDataException($"CRC mismatch for \"{_name}\" (expected {(uint)_expected:X8}, got {actual:X8}). The data is corrupted or the password is wrong.");
        }
        return n;
    }

    public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
}

/// <summary>Read-only stream that reports consumed bytes (used while compressing) and honours cancellation.</summary>
public sealed class ProgressReadStream : Stream
{
    private readonly Stream _inner;
    private readonly ProgressTracker _tracker;
    private readonly CancellationToken _ct;

    public ProgressReadStream(Stream inner, ProgressTracker tracker, CancellationToken ct) { _inner = inner; _tracker = tracker; _ct = ct; }

    public override int Read(byte[] buffer, int offset, int count)
    {
        _ct.ThrowIfCancellationRequested();
        var n = _inner.Read(buffer, offset, count);
        if (n > 0) _tracker.AddBytes(n);
        return n;
    }
    public override int Read(Span<byte> buffer)
    {
        _ct.ThrowIfCancellationRequested();
        var n = _inner.Read(buffer);
        if (n > 0) _tracker.AddBytes(n);
        return n;
    }
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        _ct.ThrowIfCancellationRequested();
        var n = await _inner.ReadAsync(buffer, ct).ConfigureAwait(false);
        if (n > 0) _tracker.AddBytes(n);
        return n;
    }
    public override bool CanRead => true; public override bool CanSeek => _inner.CanSeek; public override bool CanWrite => false;
    public override long Length => _inner.Length;
    public override long Position { get => _inner.Position; set => _inner.Position = value; }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
}

/// <summary>Write-only sink that stops copying after a limit (preview must never exhaust memory).</summary>
public sealed class LimitedWriteStream : Stream
{
    private readonly Stream _inner;
    private readonly long _max;
    private long _written;
    public bool Truncated { get; private set; }
    public LimitedWriteStream(Stream inner, long max) { _inner = inner; _max = max; }
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        var allowed = (int)Math.Min(buffer.Length, Math.Max(0, _max - _written));
        if (allowed > 0) { _inner.Write(buffer[..allowed]); _written += allowed; }
        if (allowed < buffer.Length) { Truncated = true; throw new LimitExceededException("Preview size limit reached."); }
    }
    public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
    public override long Length => _written;
    public override long Position { get => _written; set => throw new NotSupportedException(); }
    public override void Flush() => _inner.Flush();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
