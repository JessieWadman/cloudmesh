using System.Buffers;
using System.Text;

namespace CloudMesh.IO;

/// <summary>
/// A high-throughput, low-allocation line reader for large text streams. It reads the stream in large chunks and exposes each line as a <see cref="ReadOnlyMemory{T}"/> slice over its reusable buffer, avoiding a
/// string allocation per line. Decode a line to characters on demand via <see cref="GetCurrentLine"/>.
/// </summary>
/// <remarks>
/// The buffers are rented from <see cref="ArrayPool{T}.Shared"/> and reused, so a single reader can be re-pointed
/// at a new stream with <see cref="Reset"/> without re-allocating. The read buffer size passed to the constructor is
/// a maximum: the buffer starts small (4 KiB, or just enough for a small seekable stream) and doubles only while
/// reads keep filling it. Dispose the reader to return the rented buffers to the pool; a reader that is never
/// disposed is still correct, it merely leaves its buffers to the garbage collector. Lines are split on a single byte <c>delimiter</c> (default
/// <c>'\n'</c>). Because <see cref="CurrentLineBytes"/> points into the internal buffer, copy it out (or decode it)
/// before the next <see cref="ReadAsync"/> call if you need to retain it.
/// </remarks>
/// <example>
/// <code>
/// await using var stream = File.OpenRead("large.csv");
/// var reader = new BufferedStreamLineReader(stream);
/// while (await reader.ReadAsync(cancellationToken))
/// {
///     reader.GetCurrentLine(out var chars);
///     Process(chars.Span);
/// }
/// </code>
/// </example>
public class BufferedStreamLineReader : IDisposable, IAsyncDisposable
{
    private const int DefaultReadBufferSize = 16 * 1024 * 1024; // maximum chunk size, 16 MB
    private const int InitialReadBufferSize = 4 * 1024;
    private const int InitialRemainderBufferSize = 128;
    private const int RetainedRemainderBufferSize = 4 * 1024;
    private const int InitialCharBufferSize = 256;

    private readonly byte delimiter;
    private readonly Encoding encoding;
    private readonly ArrayPool<byte> pool;
    private readonly int maxReadBufferSize;

    private Stream? stream;
    private bool disposed;

    // Rented buffer that holds what was last read from the underlying stream; only the first readBufferSize bytes
    // are used. Contents are not secret at this layer, so buffers are returned to the pool without clearing.
    private byte[]? readArray;
    private int readBufferSize;
    // True when the last read filled the whole buffer without hitting end of stream: the next read may use more.
    private bool lastReadFilledBuffer;
    // Window over readArray that contains the bytes we've not yet examined.
    private ReadOnlyMemory<byte> readBufferToExamine = ReadOnlyMemory<byte>.Empty;

    // Rented buffer to hold the start of a line whose end has not been read yet (from the end of a previous read).
    private byte[]? remainderArray;
    private int remainderLength;

    // Rented buffer to hold decoded characters from byte buffers
    private char[]? charArray;
    private Memory<char> charBuffer = Memory<char>.Empty;

    // Points to the current line within the buffers
    private ReadOnlyMemory<byte> currentLineBytes = ReadOnlyMemory<byte>.Empty;

    private bool endOfStream;

    /// <summary>
    /// Creates a reader with no stream attached. Call <see cref="Reset"/> to point it at a stream before reading.
    /// </summary>
    /// <param name="encoding">The text encoding used by <see cref="GetCurrentLine"/>. Defaults to UTF-8.</param>
    /// <param name="delimiter">The byte that separates lines. Defaults to <c>'\n'</c>.</param>
    /// <param name="readBufferSize">The maximum size, in bytes, of the chunk read from the stream at a time.
    /// The buffer starts small and only grows towards this size while reads keep filling it.</param>
    public BufferedStreamLineReader(Encoding? encoding = null, byte delimiter = (byte)'\n',
        int readBufferSize = DefaultReadBufferSize)
        : this(encoding, delimiter, readBufferSize, ArrayPool<byte>.Shared)
    {
    }

    internal BufferedStreamLineReader(Encoding? encoding, byte delimiter, int readBufferSize, ArrayPool<byte> pool)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(readBufferSize, 1);
        this.delimiter = delimiter;
        this.encoding = encoding ?? Encoding.UTF8;
        this.pool = pool;
        maxReadBufferSize = readBufferSize;
    }

    /// <summary>Creates a reader and immediately attaches it to <paramref name="stream"/>.</summary>
    /// <param name="stream">The stream to read lines from.</param>
    /// <param name="encoding">The text encoding used by <see cref="GetCurrentLine"/>. Defaults to UTF-8.</param>
    /// <param name="delimiter">The byte that separates lines. Defaults to <c>'\n'</c>.</param>
    /// <param name="readBufferSize">The maximum size, in bytes, of the chunk read from the stream at a time.
    /// The buffer starts small and only grows towards this size while reads keep filling it.</param>
    public BufferedStreamLineReader(Stream stream, Encoding? encoding = null, byte delimiter = (byte)'\n',
        int readBufferSize = DefaultReadBufferSize)
        : this(encoding, delimiter, readBufferSize)
    {
        Reset(stream);
    }

    internal BufferedStreamLineReader(Stream stream, Encoding? encoding, byte delimiter, int readBufferSize,
        ArrayPool<byte> pool)
        : this(encoding, delimiter, readBufferSize, pool)
    {
        Reset(stream);
    }

    /// <summary>The 1-based number of the line currently exposed by <see cref="CurrentLineBytes"/>.</summary>
    public int CurrentLineNumber { get; private set; }

    /// <summary>
    /// The raw bytes of the current line (without the delimiter), as a slice over the internal buffer. Valid only
    /// until the next <see cref="ReadAsync"/> call; copy or decode it before advancing.
    /// </summary>
    public ReadOnlyMemory<byte> CurrentLineBytes => currentLineBytes;

    /// <summary>
    /// Re-points the reader at a new stream and resets line tracking, reusing the existing buffers.
    /// </summary>
    /// <param name="newStream">The new stream to read from.</param>
    /// <exception cref="ArgumentNullException"><paramref name="newStream"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The reader has been disposed.</exception>
    public void Reset(Stream newStream)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        stream = newStream ?? throw new ArgumentNullException(nameof(newStream));
        ReleaseLargeRemainderBuffer();
        remainderLength = 0;
        readBufferToExamine = ReadOnlyMemory<byte>.Empty;
        currentLineBytes = ReadOnlyMemory<byte>.Empty;
        CurrentLineNumber = 0;
        endOfStream = false;
        lastReadFilledBuffer = false;
    }

    /// <summary>
    /// Advances to the next line. On success, <see cref="CurrentLineBytes"/> and <see cref="CurrentLineNumber"/>
    /// reflect the new line.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the underlying stream read.</param>
    /// <returns><see langword="true"/> if a line was read; <see langword="false"/> at end of stream.</returns>
    /// <exception cref="ObjectDisposedException">No stream is attached, or the reader has been disposed.</exception>
    public ValueTask<bool> ReadAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (stream == null)
            throw new ObjectDisposedException(nameof(stream));

        if (endOfStream && readBufferToExamine.Length == 0)
            return new(false);

        if (TryGetNextLineFromBuffer())
        {
            return new(true);
        }

        return new(ReadMoreAsync(cancellationToken));
    }

    /// <summary>
    /// Returns the rented buffers to the pool. Safe to call more than once. The reader (and any memory previously
    /// returned from <see cref="CurrentLineBytes"/> or <see cref="GetCurrentLine"/>) must not be used afterwards.
    /// </summary>
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;

        // The data is not secret at this layer (it is a line of a caller's text stream), so skip the clearing cost.
        if (readArray != null)
            pool.Return(readArray, clearArray: false);
        if (remainderArray != null)
            pool.Return(remainderArray, clearArray: false);
        if (charArray != null)
            ArrayPool<char>.Shared.Return(charArray, clearArray: false);

        readArray = null;
        remainderArray = null;
        charArray = null;
        charBuffer = Memory<char>.Empty;
        readBufferToExamine = ReadOnlyMemory<byte>.Empty;
        currentLineBytes = ReadOnlyMemory<byte>.Empty;
        remainderLength = 0;
        stream = null;
    }

    /// <inheritdoc cref="Dispose"/>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private void PrepareReadBuffer()
    {
        if (readArray == null)
        {
            var size = Math.Min(maxReadBufferSize, InitialReadBufferSize);
            // A small seekable stream needs no more than its length, plus one byte so end of stream is seen
            // in the same fill.
            if (stream!.CanSeek)
            {
                var remaining = stream.Length - stream.Position;
                if (remaining < size)
                    size = (int)Math.Max(remaining + 1, 1);
            }

            readArray = pool.Rent(size);
            readBufferSize = size;
        }
        else if (lastReadFilledBuffer && readBufferSize < maxReadBufferSize)
        {
            var size = (int)Math.Min((long)readBufferSize * 2, maxReadBufferSize);
            // Nothing in the old read buffer is still needed: it has been fully examined by the time we read more.
            pool.Return(readArray, clearArray: false);
            readArray = pool.Rent(size);
            readBufferSize = size;
        }
    }

    private async Task<bool> ReadMoreAsync(CancellationToken cancellationToken)
    {
        // A line can span several reads (it may be longer than the buffer), so keep reading until a whole line is
        // available or the stream ends.
        while (true)
        {
            PrepareReadBuffer();
            var buffer = readArray!.AsMemory(0, readBufferSize);

            // Stream.ReadAsync is allowed to return fewer bytes than requested for reasons that have nothing to do
            // with end-of-stream (network/TLS chunking, a slow underlying transport, etc.) — only a 0-byte read
            // means EOF. Loop until the buffer is full or the stream truly has no more bytes to give; otherwise a
            // short read (e.g. 43 bytes of a 198-byte line) gets mistaken for EOF and handed back as a truncated
            // "line".
            var totalBytesRead = 0;
            endOfStream = false;
            while (totalBytesRead < buffer.Length)
            {
                var numberOfBytesRead = await stream!.ReadAsync(buffer[totalBytesRead..], cancellationToken);
                if (numberOfBytesRead == 0)
                {
                    endOfStream = true;
                    break;
                }

                totalBytesRead += numberOfBytesRead;
            }

            lastReadFilledBuffer = !endOfStream;
            readBufferToExamine = buffer[..totalBytesRead];

            // Reached end of stream, and still have remainder?
            if (totalBytesRead == 0 && remainderLength > 0)
            {
                currentLineBytes = remainderArray!.AsMemory(0, remainderLength);
                remainderLength = 0;
                return true;
            }

            // Use the opportunity when we try to read more from stream and fail to release a large remainder buffer
            if (totalBytesRead < 1)
                ReleaseLargeRemainderBuffer();

            if (TryGetNextLineFromBuffer())
                return true;

            if (endOfStream)
                return false;
        }
    }

    private void EnsureRemainderCapacity(int minCapacity)
    {
        if (remainderArray != null && remainderArray.Length >= minCapacity)
            return;

        var newSize = Math.Max(minCapacity, Math.Max(InitialRemainderBufferSize, (remainderArray?.Length ?? 0) * 2));
        var bigger = pool.Rent(newSize);
        if (remainderArray != null)
        {
            remainderArray.AsSpan(0, remainderLength).CopyTo(bigger);
            pool.Return(remainderArray, clearArray: false);
        }

        remainderArray = bigger;
    }

    private void ConcatenateRemainder(ReadOnlyMemory<byte> readBufferToUse)
    {
        var concatenatedLineLength = remainderLength + readBufferToUse.Length;
        EnsureRemainderCapacity(concatenatedLineLength);

        readBufferToUse.CopyTo(remainderArray!.AsMemory(remainderLength));
        currentLineBytes = remainderArray!.AsMemory(0, concatenatedLineLength);

        // We've used up the remainder, so clear it
        remainderLength = 0;
    }

    private bool TryGetNextLineFromBuffer()
    {
        if (stream == null)
            throw new ObjectDisposedException(nameof(stream));

        // Do we have any bytes left in our read buffer?
        if (readBufferToExamine.Length == 0)
        {
            // No, we reached the end of it and need to read more bytes
            currentLineBytes = ReadOnlyMemory<byte>.Empty;
            return false;
        }

        var indexOfNewLine = readBufferToExamine.Span.IndexOf(delimiter);

        // No new-line character in remainder of bytes read
        if (indexOfNewLine < 0)
        {
            if (endOfStream)
            {
                if (remainderLength > 0)
                    ConcatenateRemainder(readBufferToExamine);
                else
                    currentLineBytes = readBufferToExamine;
                readBufferToExamine = ReadOnlyMemory<byte>.Empty;
                return currentLineBytes.Length > 0;
            }

            // Set aside what's left in the read buffer for after next read
            CopyToRemainder();
            readBufferToExamine = ReadOnlyMemory<byte>.Empty;
            currentLineBytes = ReadOnlyMemory<byte>.Empty;
            return false;
        }

        // -- We have a new line --

        var bytesBeforeNewLine = readBufferToExamine[..indexOfNewLine];

        // Do we still have characters from previous file read we need to prepend?
        if (remainderLength > 0)
        {
            ConcatenateRemainder(bytesBeforeNewLine);
            // Advance read window in our buffer
            readBufferToExamine = readBufferToExamine[(indexOfNewLine + 1)..];
            CurrentLineNumber++;
            return true;
        }

        // Is it an empty line?
        if (indexOfNewLine == 0)
        {
            readBufferToExamine = readBufferToExamine[1..];
            currentLineBytes = ReadOnlyMemory<byte>.Empty;
            CurrentLineNumber++;
            return true;
        }

        // No, all bytes are in the read buffer, return as is
        currentLineBytes = bytesBeforeNewLine;
        readBufferToExamine = readBufferToExamine[(indexOfNewLine + 1)..];
        CurrentLineNumber++;
        return true;
    }

    /// <summary>
    /// Decodes the current line's bytes into characters using the reader's encoding, into a reusable char buffer.
    /// </summary>
    /// <param name="chars">Receives the decoded characters as a slice over the internal char buffer, valid until the next call.</param>
    /// <exception cref="ObjectDisposedException">The reader has been disposed.</exception>
    public void GetCurrentLine(out ReadOnlyMemory<char> chars)
    {
        ObjectDisposedException.ThrowIf(disposed, this);

        var needed = encoding.GetMaxCharCount(currentLineBytes.Length);
        if (charArray == null || charArray.Length < needed)
        {
            if (charArray != null)
                ArrayPool<char>.Shared.Return(charArray, clearArray: false);
            charArray = ArrayPool<char>.Shared.Rent(Math.Max(needed, InitialCharBufferSize));
            charBuffer = charArray;
        }

        var count = encoding.GetChars(currentLineBytes.Span, charBuffer.Span);
        chars = charBuffer[..count];
    }

    private void ReleaseLargeRemainderBuffer()
    {
        if (remainderArray != null && remainderLength == 0 && remainderArray.Length > RetainedRemainderBufferSize)
        {
            pool.Return(remainderArray, clearArray: false);
            remainderArray = null;
        }
    }

    private void CopyToRemainder()
    {
        if (readBufferToExamine.Length == 0)
            return;

        // Append to whatever is already carried over: a line may span many reads.
        EnsureRemainderCapacity(remainderLength + readBufferToExamine.Length);
        readBufferToExamine.CopyTo(remainderArray!.AsMemory(remainderLength));
        remainderLength += readBufferToExamine.Length;
    }
}
