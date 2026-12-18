namespace StrataGraph.Engine.Types;

/// <summary>
/// A value that represents a stream of bytes — the engine's "fire hose" input/output carrier. It wraps a
/// <see cref="Stream"/> so a node can consume or produce a sequence of bytes without committing to a file:
/// the host decides whether the stream is backed by stdin/stdout (CLI pipes) or a file. A <see cref="StreamValue"/>
/// is <b>never null in CLI mode</b> when a source is wired (the Standard In node supplies it), but is null in UI
/// mode (there is no console to read), which is exactly why consumers null-check the source last.
/// </summary>
public sealed class StreamValue
{
    private readonly Stream _stream;

    public StreamValue(Stream stream)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
    }

    /// <summary>The underlying byte stream. Reading consumes it; whether it is seekable depends on the source.</summary>
    public Stream Stream => _stream;

    /// <summary>
    /// Whether this stream actually carries bytes — true when it is readable and has at least one byte available.
    /// This is the "does the fire hose have water?" check a flow-control node uses to decide whether to proceed.
    /// </summary>
    public bool HasContent
    {
        get
        {
            if (!_stream.CanRead) return false;
            try
            {
                // A seekable stream with position == length is empty; otherwise peek for a byte without consuming it.
                if (_stream.CanSeek)
                {
                    if (_stream.Position >= _stream.Length) return false;
                    _stream.Position = 0;
                }
                return _stream.ReadByte() >= 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Wraps a self-contained <see cref="Core.ISavable"/> payload as a stream, so any savable value can flow
    /// through a stream port when a workflow wants the stream route (an <see cref="ISavable"/> is, effectively,
    /// a self-contained stream writer). The returned stream is a fresh, readable, seekable copy of the payload's
    /// bytes, positioned at the start.
    /// </summary>
    public static StreamValue FromSavable(Core.ISavable savable)
    {
        if (savable is null) throw new ArgumentNullException(nameof(savable));
        var bytes = savable.ToBytes();
        return new StreamValue(new MemoryStream(bytes, writable: false));
    }
}