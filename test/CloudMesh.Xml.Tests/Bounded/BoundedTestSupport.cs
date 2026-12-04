using System.Text;
using System.Xml;

namespace CloudMesh.Xml.Tests.Bounded;

/// <summary>Shared helpers of the bounded XML front tests.</summary>
internal static class Xb
{
    public static readonly UTF8Encoding Utf8 = new(false);

    public static readonly byte[] Pdf = [.. "%PDF-1.7\n"u8, .. Enumerable.Range(0, 300).Select(i => (byte)(i * 7))];

    public static byte[] Bytes(string xml, Encoding? encoding = null, bool preamble = false)
    {
        encoding ??= Utf8;
        var body = encoding.GetBytes(xml);
        return preamble ? [.. encoding.GetPreamble(), .. body] : body;
    }

    public static string B64(byte[] bytes) => Convert.ToBase64String(bytes);

    /// <summary>The whole text the front yields for <paramref name="bytes"/>, read through the asynchronous path in odd-sized reads.</summary>
    public static async Task<string> FrontAsync(byte[] bytes, int chunk = 4096, BoundedXmlOptions? options = null, XmlAttributeDivert? divert = null, int readSize = 777)
    {
        using var text = new BoundedXmlTextReader(new TrickleStream(bytes, chunk), options, divert);
        return await ReadAllAsync(text, readSize);
    }

    /// <summary>The whole text the front yields, read through the synchronous path.</summary>
    public static string FrontSync(byte[] bytes, int chunk = 4096, BoundedXmlOptions? options = null, int readSize = 777)
    {
        using var text = new BoundedXmlTextReader(new TrickleStream(bytes, chunk), options);
        var sb = new StringBuilder();
        var buffer = new char[readSize];
        int n;
        while ((n = text.Read(buffer, 0, buffer.Length)) > 0) sb.Append(buffer, 0, n);
        return sb.ToString();
    }

    public static async Task<string> ReadAllAsync(TextReader text, int readSize = 777)
    {
        var sb = new StringBuilder();
        var buffer = new char[readSize];
        int n;
        while ((n = await text.ReadAsync(buffer, 0, buffer.Length)) > 0) sb.Append(buffer, 0, n);
        return sb.ToString();
    }

    public static XmlAttributeDivert Divert(string path, Func<Stream, CancellationToken, ValueTask<string>> onValue, bool many = false, int max = 8) =>
        new(XmlAttributePath.Parse(path), onValue, many, max);

    public static async Task<(string Output, CapturingSink Sink, int Count)> DivertAsync(string xml, string path, string handle = "h", bool many = false, int max = 8, int chunk = 11, Encoding? encoding = null, bool preamble = false, BoundedXmlOptions? options = null)
    {
        var sink = new CapturingSink(handle);
        using var text = new BoundedXmlTextReader(new TrickleStream(Bytes(xml, encoding, preamble), chunk), options, Divert(path, sink.TakeAsync, many, max));
        var output = await ReadAllAsync(text);
        return (output, sink, text.Count);
    }

    /// <summary>Every node of the document as text, or the type of the XmlException that stopped the read.</summary>
    public static async Task<string> NodesAsync(XmlReader reader)
    {
        var sb = new StringBuilder();
        try
        {
            while (await reader.ReadAsync())
            {
                sb.Append(reader.NodeType).Append(':').Append(reader.Name).Append('=').Append(reader.Value).Append('@').Append(reader.Depth);
                if (reader.NodeType == XmlNodeType.Element)
                {
                    sb.Append(reader.IsEmptyElement ? "/" : "");
                    while (reader.MoveToNextAttribute()) sb.Append(' ').Append(reader.Name).Append("=\"").Append(reader.Value).Append('"');
                    reader.MoveToElement();
                }

                sb.Append('\n');
            }
        }
        catch (BoundedXmlException)
        {
            sb.Append("Refused");
        }
        catch (XmlException)
        {
            sb.Append("XmlException");
        }

        return sb.ToString();
    }

    public static async Task<string> PlainNodesAsync(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { Async = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return await NodesAsync(reader);
    }

    public static async Task<string> BoundedNodesAsync(string xml, int chunk, BoundedXmlOptions? options = null)
    {
        try
        {
            using var reader = BoundedXml.CreateReader(new TrickleStream(Bytes(xml), chunk), new XmlReaderSettings { Async = true }, options);
            return await NodesAsync(reader);
        }
        catch (BoundedXmlException)
        {
            return "Refused";
        }
    }

    public static async Task<BoundedXmlException> RefusedAsync(string xml, BoundedXmlOptions? options = null, int chunk = 4096, XmlAttributeDivert? divert = null) =>
        await RefusedAsync(Bytes(xml), options, chunk, divert);

    public static async Task<BoundedXmlException> RefusedAsync(byte[] bytes, BoundedXmlOptions? options = null, int chunk = 4096, XmlAttributeDivert? divert = null)
    {
        try
        {
            await FrontAsync(bytes, chunk, options, divert);
        }
        catch (BoundedXmlException ex)
        {
            return ex;
        }

        throw new Xunit.Sdk.XunitException("The front did not refuse the document.");
    }

    /// <summary>Allocated bytes of the current thread while <paramref name="run"/> runs (after one warm-up run).</summary>
    public static long Allocated(Func<Task> run, int warmup = 1)
    {
        for (var i = 0; i < warmup; i++) run().GetAwaiter().GetResult();
        GC.Collect();
        var before = GC.GetAllocatedBytesForCurrentThread();
        run().GetAwaiter().GetResult();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }
}

/// <summary>A stream that gives at most <c>chunk</c> bytes per read, synchronously.</summary>
internal class TrickleStream(byte[] data, int chunk) : Stream
{
    private int _pos;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => data.Length;
    public override long Position { get => _pos; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => Take(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer) => Take(buffer);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Take(buffer.Span));
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private int Take(Span<byte> buffer)
    {
        var n = Math.Min(Math.Min(buffer.Length, chunk), data.Length - _pos);
        data.AsSpan(_pos, n).CopyTo(buffer);
        _pos += n;
        return n;
    }
}

/// <summary>Like <see cref="TrickleStream"/>, and every read really is asynchronous.</summary>
internal sealed class YieldingStream(byte[] data, int chunk) : TrickleStream(data, chunk)
{
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        return await base.ReadAsync(buffer, cancellationToken);
    }
}

/// <summary>A prefix, <c>length</c> characters of base64 ("ABC", repeated) and a suffix, produced in place: it holds nothing, and every read completes synchronously.</summary>
internal sealed class GeneratedStream(string prefix, long length, string suffix, byte[]? filler = null) : Stream
{
    private static readonly byte[] Pattern = Enumerable.Range(0, 64 * 1024 + 8).Select(i => "QUJD"u8[i & 3]).ToArray();
    private readonly byte[] _prefix = Xb.Utf8.GetBytes(prefix);
    private readonly byte[] _suffix = Xb.Utf8.GetBytes(suffix);
    private readonly byte[]? _filler = filler;
    private long _pos;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => _prefix.Length + length + _suffix.Length;
    public override long Position { get => _pos; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => Take(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer) => Take(buffer);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Take(buffer.Span));
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private int Take(Span<byte> buffer)
    {
        var n = 0;
        while (n < buffer.Length && _pos < Length)
        {
            if (_pos < _prefix.Length)
            {
                var take = (int)Math.Min(buffer.Length - n, _prefix.Length - _pos);
                _prefix.AsSpan((int)_pos, take).CopyTo(buffer[n..]);
                n += take;
                _pos += take;
            }
            else if (_pos < _prefix.Length + length)
            {
                var offset = _pos - _prefix.Length;
                var take = (int)Math.Min(Math.Min(buffer.Length - n, length - offset), 64 * 1024);
                if (_filler is null)
                {
                    Pattern.AsSpan((int)(offset & 3), take).CopyTo(buffer[n..]);
                }
                else
                {
                    buffer.Slice(n, take).Fill(_filler[0]);
                }

                n += take;
                _pos += take;
            }
            else
            {
                var offset = (int)(_pos - _prefix.Length - length);
                var take = Math.Min(buffer.Length - n, _suffix.Length - offset);
                _suffix.AsSpan(offset, take).CopyTo(buffer[n..]);
                n += take;
                _pos += take;
            }
        }

        return n;
    }
}

/// <summary>Takes the decoded bytes of a diverted value, and returns a handle.</summary>
internal sealed class CapturingSink(string handle = "h")
{
    public readonly List<byte[]> Documents = [];
    public int Calls;
    public byte[] Bytes => Documents.Count > 0 ? Documents[0] : [];

    public async ValueTask<string> TakeAsync(Stream decoded, CancellationToken cancellationToken)
    {
        Calls++;
        using var copy = new MemoryStream();
        await decoded.CopyToAsync(copy, cancellationToken);
        Documents.Add(copy.ToArray());
        return handle;
    }
}

/// <summary>Reads the decoded value and keeps nothing.</summary>
internal sealed class DiscardingSink
{
    public long Total;

    public async ValueTask<string> TakeAsync(Stream decoded, CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        int n;
        while ((n = await decoded.ReadAsync(buffer, cancellationToken)) > 0) Total += n;
        return "h";
    }
}

/// <summary>A <see cref="TextReader"/> that counts the characters its source gave out.</summary>
internal sealed class CountingTextReader(TextReader inner) : TextReader
{
    public long Chars;
    public override int Read(char[] buffer, int index, int count) => Count(inner.Read(buffer, index, count));
    public override int Read(Span<char> buffer) => Count(inner.Read(buffer));
    public override Task<int> ReadAsync(char[] buffer, int index, int count) => inner.ReadAsync(buffer, index, count).ContinueWith(t => Count(t.Result), TaskScheduler.Default);
    public override async ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default) => Count(await inner.ReadAsync(buffer, cancellationToken));
    protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }

    private int Count(int n)
    {
        Chars += n;
        return n;
    }
}
