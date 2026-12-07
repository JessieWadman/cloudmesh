using System.Buffers;
using System.Text;
using CloudMesh.IO;

namespace CloudMesh.Core.Tests;

/// <summary>
/// A stream that dribbles its bytes out in caller-controlled chunk sizes on every <c>ReadAsync</c> call, without
/// ever reporting fewer bytes as end-of-stream (only a true 0-byte read means end-of-stream). This is ordinary,
/// contractually-valid <see cref="Stream"/> behaviour — e.g. a TLS-backed S3 response stream — but is NOT what
/// <see cref="MemoryStream"/> does (it always fills the caller's buffer in one call), so the other tests in this
/// file never exercise a short read.
/// </summary>
file sealed class ChunkedStream(byte[] data, params int[] chunkSizes) : Stream
{
    private int _position;
    private int _chunkCall;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        if (_position >= data.Length)
            return 0;

        var chunkSize = chunkSizes.Length == 0
            ? count
            : chunkSizes[Math.Min(_chunkCall, chunkSizes.Length - 1)];
        _chunkCall++;

        var toCopy = Math.Min(Math.Min(chunkSize, count), data.Length - _position);
        Array.Copy(data, _position, buffer, offset, toCopy);
        _position += toCopy;
        await Task.Yield();
        return toCopy;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var array = System.Buffers.ArrayPool<byte>.Shared.Rent(buffer.Length);
        try
        {
            var read = ReadAsync(array, 0, buffer.Length, cancellationToken).GetAwaiter().GetResult();
            array.AsSpan(0, read).CopyTo(buffer.Span);
            return new ValueTask<int>(read);
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(array);
        }
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() { }
}

/// <summary>An <see cref="ArrayPool{T}"/> that records every rent and return so tests can assert on them.</summary>
file sealed class CountingPool : ArrayPool<byte>
{
    public List<int> Rented { get; } = [];
    public int Returned { get; private set; }
    public int RentedBytes => Rented.Sum();

    public override byte[] Rent(int minimumLength)
    {
        Rented.Add(minimumLength);
        return Shared.Rent(minimumLength);
    }

    public override void Return(byte[] array, bool clearArray = false)
    {
        Returned++;
        Shared.Return(array, clearArray);
    }
}

/// <summary>A readable stream that reports itself as non-seekable.</summary>
file sealed class NonSeekableStream(byte[] data) : MemoryStream(data)
{
    public override bool CanSeek => false;
}

public class BufferedStreamLineReaderTests
{
    [Fact]
    public async Task OneLinerShouldWork()
    {
        var contents = "Hello world"u8.ToArray();
        using var ms = new MemoryStream(contents);
        var reader = new BufferedStreamLineReader(ms);
        Assert.True(await reader.ReadAsync(default));
        Assert.True(reader.CurrentLineBytes.Length > 0);
        Assert.True(reader.CurrentLineBytes.Span.SequenceEqual(contents));
        Assert.False(await reader.ReadAsync(default));
    }
    
    [Fact]
    public async Task TwoLinerShouldWork()
    {
        var hello = "Hello"u8.ToArray();
        var world = "world"u8.ToArray();
        byte[] contents = [..hello, .."\n"u8.ToArray(), ..world];
        using var ms = new MemoryStream(contents);
        var reader = new BufferedStreamLineReader(ms);
        Assert.True(await reader.ReadAsync(default));
        Assert.True(reader.CurrentLineBytes.Length > 0);
        Assert.True(reader.CurrentLineBytes.Span.SequenceEqual(hello));
        
        Assert.True(await reader.ReadAsync(default));
        Assert.True(reader.CurrentLineBytes.Length > 0);
        Assert.True(reader.CurrentLineBytes.Span.SequenceEqual(world));
        
        Assert.False(await reader.ReadAsync(default));
    }
    
    [Fact]
    public async Task MultiLinerShouldWork()
    {
        var lines = Enumerable.Range(1, 10_000_000).Select(i => i.ToString());
        var contents = Encoding.UTF8.GetBytes(string.Join("\n", lines));
        
        using var ms = new MemoryStream(contents);
        var reader = new BufferedStreamLineReader(ms);
        foreach (var line in lines)
        {
            Assert.True(await reader.ReadAsync(default));
            Assert.True(reader.CurrentLineBytes.Length > 0);
            Assert.True(reader.CurrentLineBytes.Span.SequenceEqual(Encoding.UTF8.GetBytes(line)));
        }

        Assert.False(await reader.ReadAsync(default));
    }

    /// <summary>
    /// Wadman-IT/Primodel#616: a short first read (e.g. 43 bytes off a longer line) must not be mistaken for
    /// end-of-stream. Previously, <c>ReadMoreAsync</c> declared end-of-stream whenever a single <c>ReadAsync</c>
    /// call returned fewer bytes than the internal buffer size — but a <see cref="Stream"/> read is allowed to
    /// return a short read for reasons that have nothing to do with EOF (network chunking, TLS record boundaries,
    /// etc.); only a 0-byte read means EOF. The bug made the reader hand back the first 43 bytes of a 198-byte
    /// line as if it were a whole line.
    /// </summary>
    [Fact]
    public async Task ShortFirstReadDoesNotTruncateTheLine()
    {
        var line1 = Encoding.UTF8.GetBytes(new string('x', 198));
        var line2 = "second"u8.ToArray();
        byte[] contents = [..line1, .."\n"u8.ToArray(), ..line2];

        // First ReadAsync call returns only 43 bytes (shorter than line 1 and shorter than the reader's buffer);
        // every subsequent call returns the rest.
        var stream = new ChunkedStream(contents, 43, contents.Length);
        var reader = new BufferedStreamLineReader(stream, readBufferSize: 4096);

        Assert.True(await reader.ReadAsync(default));
        Assert.True(reader.CurrentLineBytes.Span.SequenceEqual(line1));

        Assert.True(await reader.ReadAsync(default));
        Assert.True(reader.CurrentLineBytes.Span.SequenceEqual(line2));

        Assert.False(await reader.ReadAsync(default));
    }

    /// <summary>Same defect, pushed to the extreme: every single <c>ReadAsync</c> call returns exactly one byte.</summary>
    [Fact]
    public async Task OneBytePerReadDoesNotTruncateTheLine()
    {
        var line1 = Encoding.UTF8.GetBytes(new string('x', 198));
        var line2 = "second"u8.ToArray();
        byte[] contents = [..line1, .."\n"u8.ToArray(), ..line2];

        var stream = new ChunkedStream(contents, 1);
        var reader = new BufferedStreamLineReader(stream, readBufferSize: 4096);

        Assert.True(await reader.ReadAsync(default));
        Assert.True(reader.CurrentLineBytes.Span.SequenceEqual(line1));

        Assert.True(await reader.ReadAsync(default));
        Assert.True(reader.CurrentLineBytes.Span.SequenceEqual(line2));

        Assert.False(await reader.ReadAsync(default));
    }

    private static async Task<List<byte[]>> ReadAllAsync(BufferedStreamLineReader reader)
    {
        var lines = new List<byte[]>();
        while (await reader.ReadAsync(default))
            lines.Add(reader.CurrentLineBytes.ToArray());
        return lines;
    }

    [Fact]
    public async Task SmallNonSeekableStreamRentsOnlyASmallBuffer()
    {
        var pool = new CountingPool();
        var data = Encoding.UTF8.GetBytes(string.Join("\n", Enumerable.Range(0, 100).Select(i => $"line{i}")));
        var maxSize = 16 * 1024 * 1024;
        await using (var reader = new BufferedStreamLineReader(new NonSeekableStream(data), null, (byte)'\n', maxSize, pool))
        {
            var lines = await ReadAllAsync(reader);
            Assert.Equal(100, lines.Count);
        }

        Assert.True(pool.RentedBytes <= 8 * 1024, $"rented {pool.RentedBytes} bytes");
        Assert.Equal(pool.Rented.Count, pool.Returned);
    }

    [Fact]
    public async Task SmallSeekableStreamRentsNoMoreThanItsLength()
    {
        var pool = new CountingPool();
        var data = "a\nb\nc"u8.ToArray();
        await using (var reader = new BufferedStreamLineReader(new MemoryStream(data), null, (byte)'\n', 1 << 20, pool))
            Assert.Equal(3, (await ReadAllAsync(reader)).Count);

        Assert.True(pool.RentedBytes <= data.Length + 1, $"rented {pool.RentedBytes} bytes");
        Assert.Equal(pool.Rented.Count, pool.Returned);
    }

    [Fact]
    public async Task ConstructingAReaderRentsNothingUntilItReads()
    {
        var pool = new CountingPool();
        await using var reader = new BufferedStreamLineReader(new NonSeekableStream("x"u8.ToArray()), null, (byte)'\n', 1 << 20, pool);
        Assert.Empty(pool.Rented);
    }

    [Fact]
    public async Task ReadBufferGrowsGeometricallyUpToTheMaximumOnly()
    {
        var pool = new CountingPool();
        // 40 KiB of short lines: more than the 4 KiB start, but the 16 KiB maximum caps growth.
        var data = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 5000).Select(i => $"row{i:D4}\n")));
        await using (var reader = new BufferedStreamLineReader(new NonSeekableStream(data), null, (byte)'\n', 16 * 1024, pool))
        {
            var lines = await ReadAllAsync(reader);
            Assert.Equal(5000, lines.Count);
            Assert.Equal("row4999", Encoding.UTF8.GetString(lines[^1]));
        }

        Assert.Equal([4096, 8192, 16384], pool.Rented.Take(3));
        Assert.DoesNotContain(pool.Rented, r => r > 16 * 1024);
        Assert.Equal(pool.Rented.Count, pool.Returned);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(4096)]
    public async Task LineSpanningManyReadsIsReassembledIntact(int chunk)
    {
        var pool = new CountingPool();
        var longLine = new string('q', 100_000);
        var data = Encoding.UTF8.GetBytes("first\n" + longLine + "\nlast");
        await using var reader = new BufferedStreamLineReader(new ChunkedStream(data, chunk), null, (byte)'\n', 1024, pool);

        var lines = (await ReadAllAsync(reader)).Select(Encoding.UTF8.GetString).ToList();
        Assert.Equal(["first", longLine, "last"], lines);
    }

    [Fact]
    public async Task LineSpanningManyBuffersWithoutFinalNewlineIsReturnedAtEndOfStream()
    {
        var pool = new CountingPool();
        var tail = new string('z', 50_000);
        var data = Encoding.UTF8.GetBytes("a\n" + tail);
        await using var reader = new BufferedStreamLineReader(new NonSeekableStream(data), null, (byte)'\n', 2048, pool);

        var lines = (await ReadAllAsync(reader)).Select(Encoding.UTF8.GetString).ToList();
        Assert.Equal(["a", tail], lines);
    }

    [Fact]
    public async Task EmptyLinesAndTrailingDelimiterBehaveAsBefore()
    {
        await using var reader = new BufferedStreamLineReader(new NonSeekableStream("a\n\nb\n"u8.ToArray()));
        var lines = (await ReadAllAsync(reader)).Select(Encoding.UTF8.GetString).ToList();
        Assert.Equal(["a", "", "b"], lines);
    }

    [Fact]
    public async Task CrIsPartOfTheLineAndOnlyTheDelimiterSplits()
    {
        await using var reader = new BufferedStreamLineReader(new NonSeekableStream("a\r\nb\rc\n"u8.ToArray()));
        var lines = (await ReadAllAsync(reader)).Select(Encoding.UTF8.GetString).ToList();
        Assert.Equal(["a\r", "b\rc"], lines);
    }

    [Fact]
    public async Task GetCurrentLineDecodesAndReturnsItsBufferOnDispose()
    {
        var reader = new BufferedStreamLineReader(new NonSeekableStream("h\u00e9llo\nw\u00f6rld"u8.ToArray()));
        var seen = new List<string>();
        while (await reader.ReadAsync(default))
        {
            reader.GetCurrentLine(out var chars);
            seen.Add(chars.ToString());
        }

        Assert.Equal(["h\u00e9llo", "w\u00f6rld"], seen);
        reader.Dispose();
        Assert.Throws<ObjectDisposedException>(() => reader.GetCurrentLine(out _));
    }

    [Fact]
    public async Task DisposeReturnsEveryRentedBufferAndIsIdempotent()
    {
        var pool = new CountingPool();
        var data = Encoding.UTF8.GetBytes("a\n" + new string('x', 20_000));
        var reader = new BufferedStreamLineReader(new ChunkedStream(data, 100), null, (byte)'\n', 4096, pool);
        await ReadAllAsync(reader);
        Assert.NotEmpty(pool.Rented);

        reader.Dispose();
        reader.Dispose();
        await reader.DisposeAsync();

        Assert.Equal(pool.Rented.Count, pool.Returned);
    }

    [Fact]
    public async Task UseAfterDisposeThrowsObjectDisposedException()
    {
        var reader = new BufferedStreamLineReader(new NonSeekableStream("a\nb"u8.ToArray()));
        reader.Dispose();
        Assert.Throws<ObjectDisposedException>(() => reader.ReadAsync(default));
        Assert.Throws<ObjectDisposedException>(() => reader.Reset(new MemoryStream()));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task ResetReusesTheReaderForAnotherStream()
    {
        var pool = new CountingPool();
        await using var reader = new BufferedStreamLineReader(new NonSeekableStream("a\nb"u8.ToArray()), null, (byte)'\n', 1 << 20, pool);
        Assert.Equal(2, (await ReadAllAsync(reader)).Count);
        reader.Reset(new NonSeekableStream("c\nd\ne"u8.ToArray()));
        var lines = (await ReadAllAsync(reader)).Select(Encoding.UTF8.GetString).ToList();
        Assert.Equal(["c", "d", "e"], lines);
        Assert.Equal(1, pool.Rented.Count(r => r >= 4096));
    }

    [Fact]
    public async Task AllocationPerReaderOverASmallNonSeekableStreamIsSmall()
    {
        var data = new byte[1024];
        Array.Fill(data, (byte)'a');

        // Warm up (JIT, pool buckets), then measure. Before this change each reader allocated its full 16 MiB buffer.
        for (var i = 0; i < 3; i++)
            await using (var warm = new BufferedStreamLineReader(new NonSeekableStream(data)))
                await ReadAllAsync(warm);

        var stream = new NonSeekableStream(data);
        var before = GC.GetAllocatedBytesForCurrentThread();
        await using (var reader = new BufferedStreamLineReader(stream))
            await ReadAllAsync(reader);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 16 * 1024, $"allocated {allocated} bytes");
    }
}
