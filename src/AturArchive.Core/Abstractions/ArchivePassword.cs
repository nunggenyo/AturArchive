namespace AturArchive.Core.Abstractions;

/// <summary>
/// Holds a password in a mutable buffer so it can be wiped as soon as it is no longer needed.
/// ToString() is masked so an accidental log statement never leaks the secret.
/// </summary>
public sealed class ArchivePassword : IDisposable
{
    private char[]? _buffer;

    public ArchivePassword(string value) => _buffer = value.ToCharArray();
    public ArchivePassword(ReadOnlySpan<char> value) => _buffer = value.ToArray();

    public bool IsCleared => _buffer is null;
    public int Length => _buffer?.Length ?? 0;
    public bool IsEmpty => Length == 0;

    /// <summary>Returns the password text. The returned string cannot be wiped; use only when an API demands a string.</summary>
    public string Reveal() => _buffer is null ? throw new ObjectDisposedException(nameof(ArchivePassword)) : new string(_buffer);

    public ArchivePassword Clone() => _buffer is null ? throw new ObjectDisposedException(nameof(ArchivePassword)) : new ArchivePassword(_buffer);

    public void Clear()
    {
        if (_buffer is null) return;
        Array.Clear(_buffer);
        _buffer = null;
    }

    public void Dispose() => Clear();
    public override string ToString() => "***";

    public static ArchivePassword? FromNullable(string? value) => string.IsNullOrEmpty(value) ? null : new ArchivePassword(value);
}
