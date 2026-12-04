using System.Buffers;
using System.Buffers.Text;
using System.Text;
using CloudMesh.Xml.CodePages;

namespace CloudMesh.Xml;

/// <summary>
/// The text of an XML document that a parser may safely read: a <see cref="TextReader"/> that sits between the
/// source and a <see cref="System.Xml.XmlReader"/> (or anything else that reads a <see cref="TextReader"/>), checks the
/// document against <see cref="BoundedXmlOptions"/> as it goes, and only ever yields what it has checked.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why.</b> An <c>XmlReader</c> holds a comment, a CDATA section, a processing instruction, an attribute name or value and
/// the attributes of a start tag in full, and nothing in <c>XmlReaderSettings</c> bounds one node: 16 MiB of comment costs it
/// about 100 MB, per document. This reader follows the markup with <see cref="Utf8XmlReader"/> (and a start-tag reader that
/// can stream), so the parser behind it never holds more than a limit.
/// </para>
/// <para>
/// <b>What it guarantees</b> to whatever reads it, for the options it was given:
/// </para>
/// <list type="bullet">
/// <item><description>No comment, CDATA section, processing instruction or attribute value larger than <see cref="BoundedXmlOptions.MaxNodeBytes"/> is
/// yielded, not even partly: each is held in this reader until its end is seen, and refused if it passes the limit first.</description></item>
/// <item><description>No start tag larger than <see cref="BoundedXmlOptions.MaxStartTagBytes"/> is yielded: a tag is yielded as it is read (its values one at a time, as above)
/// and counted as it goes, so the parser behind this reader can hold at most that much of an oversized tag before the read that would pass it throws.</description></item>
/// <item><description>Names (<see cref="BoundedXmlOptions.MaxNameBytes"/>), attributes per tag (<see cref="BoundedXmlOptions.MaxAttributesPerElement"/>)
/// and nesting (<see cref="BoundedXmlOptions.MaxDepth"/>) are bounded the same way, and a document type declaration is always refused.</description></item>
/// <item><description>Text is streamed, never held, and is not limited unless <see cref="BoundedXmlOptions.MaxTextBytes"/> is set.</description></item>
/// <item><description>Anything it cannot tell is well formed where it matters (a start tag's structure, an unterminated token, the end of input
/// inside markup) is refused with <see cref="BoundedXmlException"/>, so it frames markup the way the parser behind it will. What it yields is
/// otherwise the document, character for character, decoded to the .NET string type; the parser still checks everything else.</description></item>
/// <item><description>The memory it holds is a few pooled buffers: about <see cref="BoundedXmlOptions.MaxNodeBytes"/> plus 32 KiB at most, whatever the size of the document.</description></item>
/// </list>
/// <para>
/// <b>What it does not do.</b> It does not validate names, character data, entity references, namespaces or element matching: that is the
/// parser's job. A refusal arrives as an exception from the <c>Read</c> that reaches it, after everything before it has been delivered.
/// It does not make the parser's own memory use smaller than the limits allow: a parser that materialises a document (DOM, XPath) still holds the
/// document, so set <see cref="BoundedXmlOptions.MaxTextBytes"/> for those, and bound the size of the input where that matters.
/// </para>
/// <para>
/// A <see cref="Stream"/> is decoded here: the byte order mark or the encoding the XML declaration names is honoured
/// (<see cref="XmlEncodingDetector"/>, <see cref="CodePageTransformer"/>), else UTF-8; the declaration is ignored by the parser, which is
/// given characters. Instances are not thread safe. Dispose to return the pooled buffers.
/// </para>
/// </remarks>
public sealed class BoundedXmlTextReader : TextReader
{
    private const int RawSize = 64 * 1024;
    private const int SniffLimit = 2048;
    private const int MinFree = 8 * 1024;

    private readonly BoundedXmlScanner _scanner;
    private readonly XmlAttributeDivert? _divert;
    private readonly Stream? _stream;
    private readonly TextReader? _text;
    private readonly bool _leaveOpen;
    private readonly CancellationToken _cancellationToken;
    private readonly Decoder _decoder = new UTF8Encoding(false).GetDecoder();
    private readonly FreeWriter _writer = new();

    private byte[]? _raw;
    private char[]? _chars;
    private int _rawPos;
    private int _rawLen;
    private Encoder? _encoder;
    private CodePageTransformer? _transcoder;
    private Encoding? _encoding;
    private bool _resolved;
    private bool _sourceEnded;
    private bool _finished;
    private bool _flushed;
    private string? _pending;
    private int _pendingPos;
    private Task<bool>? _inflight;
    private char[]? _pair;
    private char _carry;
    private bool _hasCarry;
    private Task<int>? _lastTask;
    private readonly ValueStream? _value;
    private BoundedXmlException? _failure;
    private bool _disposed;

    /// <summary>Creates a reader over a stream of XML bytes. The first bytes are read when the first characters are asked for.</summary>
    /// <param name="input">The XML, in any encoding <see cref="XmlEncodingDetector"/> knows.</param>
    /// <param name="options">The limits; <see langword="null"/> for <see cref="BoundedXmlOptions.Default"/>.</param>
    /// <param name="divert">An attribute to take out on the way, or <see langword="null"/> to only check.</param>
    /// <param name="leaveOpen">Whether <paramref name="input"/> stays open when this reader is disposed.</param>
    /// <param name="cancellationToken">Observed by every read.</param>
    public BoundedXmlTextReader(Stream input, BoundedXmlOptions? options = null, XmlAttributeDivert? divert = null, bool leaveOpen = true, CancellationToken cancellationToken = default)
        : this(input ?? throw new ArgumentNullException(nameof(input)), null, options, divert, leaveOpen, cancellationToken)
    {
    }

    /// <summary>Creates a reader over text that is already decoded (a string, a <see cref="StringReader"/>).</summary>
    /// <param name="input">The XML text.</param>
    /// <param name="options">The limits; <see langword="null"/> for <see cref="BoundedXmlOptions.Default"/>.</param>
    /// <param name="divert">An attribute to take out on the way, or <see langword="null"/> to only check.</param>
    /// <param name="leaveOpen">Whether <paramref name="input"/> stays open when this reader is disposed.</param>
    /// <param name="cancellationToken">Observed by every read.</param>
    public BoundedXmlTextReader(TextReader input, BoundedXmlOptions? options = null, XmlAttributeDivert? divert = null, bool leaveOpen = true, CancellationToken cancellationToken = default)
        : this(null, input ?? throw new ArgumentNullException(nameof(input)), options, divert, leaveOpen, cancellationToken)
    {
    }

    private BoundedXmlTextReader(Stream? stream, TextReader? text, BoundedXmlOptions? options, XmlAttributeDivert? divert, bool leaveOpen, CancellationToken cancellationToken)
    {
        _stream = stream;
        _text = text;
        _leaveOpen = leaveOpen;
        _divert = divert;
        _cancellationToken = cancellationToken;
        _scanner = new BoundedXmlScanner(options ?? BoundedXmlOptions.Default, divert);
        if (divert is not null) _value = new ValueStream(this);
    }

    /// <summary>How many attribute values were taken out and replaced so far.</summary>
    public int Count => _scanner.Count;

    /// <summary>The encoding the bytes were read as, once the first characters have been read; <see langword="null"/> before that and for a <see cref="TextReader"/> input.</summary>
    public Encoding? DetectedEncoding => _encoding;

    /// <summary>Not supported: the text is read in blocks.</summary>
    public override int Peek() => throw new NotSupportedException("The text is read in blocks.");

    /// <inheritdoc/>
    public override int Read()
    {
        Span<char> one = stackalloc char[1];
        return Read(one) == 0 ? -1 : one[0];
    }

    /// <inheritdoc/>
    public override int Read(char[] buffer, int index, int count) => Read(buffer.AsSpan(index, count));

    /// <summary>Reads characters synchronously. The value of an attribute to take out needs the asynchronous read: a diverting reader throws <see cref="InvalidOperationException"/> here when it reaches one.</summary>
    public override int Read(Span<char> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_inflight is not null)
        {
            _inflight.GetAwaiter().GetResult();
            _inflight = null;
        }

        if (buffer.Length == 0) return 0;
        while (true)
        {
            var n = Drain(buffer);
            if (n > 0) return n;
            switch (Step())
            {
                case ScanResult.Progress:
                    break;
                case ScanResult.NeedInput:
                    Fill();
                    break;
                case ScanResult.Divert:
                    throw new InvalidOperationException("A value to take out of an XML attribute is read asynchronously.");
                default:
                    return Flush(buffer);
            }
        }
    }

    /// <inheritdoc/>
    public override Task<int> ReadAsync(char[] buffer, int index, int count) =>
        Complete(ReadAsync(buffer.AsMemory(index, count), _cancellationToken));

    /// <inheritdoc/>
    public override Task<int> ReadBlockAsync(char[] buffer, int index, int count) =>
        ReadAsync(buffer, index, count);

    // A parser asks for the same size over and over: the completed task of the last answer is reused, so a document of any length costs no garbage per read.
    private Task<int> Complete(ValueTask<int> read)
    {
        if (!read.IsCompletedSuccessfully) return read.AsTask();
        var n = read.Result;
        if (_lastTask is { } last && last.Result == n) return last;
        return _lastTask = Task.FromResult(n);
    }

    /// <summary>Reads characters. A read that is answered from what is already checked, or that the source answers synchronously, completes synchronously and allocates nothing.</summary>
    public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.Length == 0) return new ValueTask<int>(0);
        var token = cancellationToken.CanBeCanceled ? cancellationToken : _cancellationToken;
        if (_inflight is not null) return ReadAfterInflightAsync(buffer, token);
        var total = 0;
        while (true)
        {
            // Fill the buffer whenever the source can answer at once, so that a parser that asks for the same size gets the same size (and the completed task is reused);
            // a part is handed over only when the source really is asynchronous, and the read that is under way is awaited by the next call.
            total += Drain(buffer.Span[total..]);
            if (total == buffer.Length) return new ValueTask<int>(total);
            ScanResult step;
            try
            {
                step = Step();
            }
            catch (BoundedXmlException) when (total > 0)
            {
                return new ValueTask<int>(total); // the refusal is kept, and comes from the next read
            }

            switch (step)
            {
                case ScanResult.Progress:
                    break;
                case ScanResult.NeedInput:
                    var fill = FillAsync(token);
                    if (fill.IsCompletedSuccessfully) break;
                    if (total > 0)
                    {
                        _inflight = fill.AsTask();
                        return new ValueTask<int>(total);
                    }

                    return ReadAfterFillAsync(fill, buffer, token);
                case ScanResult.Divert:
                    if (total > 0) return new ValueTask<int>(total);
                    return ReadAfterDivertAsync(buffer, token);
                default:
                    return new ValueTask<int>(total > 0 ? total : Flush(buffer.Span));
            }
        }
    }

    private async ValueTask<int> ReadAfterInflightAsync(Memory<char> buffer, CancellationToken cancellationToken)
    {
        var inflight = _inflight!;
        _inflight = null;
        await inflight.ConfigureAwait(false);
        return await ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<int> ReadAfterFillAsync(ValueTask<bool> fill, Memory<char> buffer, CancellationToken cancellationToken)
    {
        await fill.ConfigureAwait(false);
        return await ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<int> ReadAfterDivertAsync(Memory<char> buffer, CancellationToken cancellationToken)
    {
        await DivertAsync(cancellationToken).ConfigureAwait(false);
        return await ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------
    // Output: the replacement text, then the checked bytes decoded
    // ------------------------------------------------------------------------

    private int Drain(Span<char> destination)
    {
        var n = 0;
        while (n < destination.Length)
        {
            if (_hasCarry)
            {
                destination[n++] = _carry;
                _hasCarry = false;
                continue;
            }

            if (_pending is not null)
            {
                var take = Math.Min(destination.Length - n, _pending.Length - _pendingPos);
                _pending.AsSpan(_pendingPos, take).CopyTo(destination[n..]);
                n += take;
                _pendingPos += take;
                if (_pendingPos == _pending.Length) _pending = null;
                continue;
            }

            if (!_scanner.HasOutput) break;
            if (destination.Length - n < 2)
            {
                // One free character: a character outside the BMP is two, so decode into a pair and keep the second back.
                var pair = _pair ??= new char[2];
                _decoder.Convert(_scanner.Output, pair, flush: false, out var usedPair, out var writtenPair, out _);
                _scanner.Taken(usedPair);
                if (writtenPair == 0) break;
                destination[n++] = pair[0];
                if (writtenPair > 1)
                {
                    _carry = pair[1];
                    _hasCarry = true;
                }

                continue;
            }

            _decoder.Convert(_scanner.Output, destination[n..], flush: false, out var used, out var written, out _);
            _scanner.Taken(used);
            n += written;
            if (used == 0 && written == 0) break;
        }

        return n;
    }

    // The end of the document: bytes that end inside a character decode to a replacement character, once.
    private int Flush(Span<char> destination)
    {
        if (_flushed || _pending is not null) return 0;
        _flushed = true;
        if (destination.Length < 2) return 0;
        _decoder.Convert([], destination, flush: true, out _, out var written, out _);
        return written;
    }

    private ScanResult Step()
    {
        if (_failure is not null) throw _failure;
        try
        {
            return _scanner.Advance();
        }
        catch (BoundedXmlException ex)
        {
            _failure = ex;
            throw;
        }
    }

    // ------------------------------------------------------------------------
    // Input: bytes (or characters) into the scanner
    // ------------------------------------------------------------------------

    private void Fill()
    {
        _cancellationToken.ThrowIfCancellationRequested();
        while (true)
        {
            if (Feed()) return;
            if (_sourceEnded)
            {
                Finish();
                return;
            }

            _rawPos = 0;
            if (_stream is not null)
            {
                _raw ??= ArrayPool<byte>.Shared.Rent(RawSize);
                if (!_resolved)
                {
                    _rawLen = 0;
                    while (_rawLen < SniffLimit)
                    {
                        var read = _stream.Read(_raw, _rawLen, SniffLimit - _rawLen);
                        if (read == 0)
                        {
                            _sourceEnded = true;
                            break;
                        }

                        _rawLen += read;
                        if (XmlStreamEncoding.SniffComplete(_raw.AsSpan(0, _rawLen), SniffLimit)) break;
                    }

                    Resolve();
                }
                else
                {
                    _rawLen = _stream.Read(_raw, 0, RawSize);
                    if (_rawLen == 0) _sourceEnded = true;
                }
            }
            else
            {
                _chars ??= ArrayPool<char>.Shared.Rent(4096);
                _rawLen = _text!.Read(_chars, 0, _chars.Length);
                if (_rawLen == 0) _sourceEnded = true;
            }
        }
    }

    // True when input was added; false at the end of the source (the scanner has been told).
    private ValueTask<bool> FillAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        while (true)
        {
            if (Feed()) return new ValueTask<bool>(true);
            if (_sourceEnded)
            {
                Finish();
                return new ValueTask<bool>(false);
            }

            _rawPos = 0;
            ValueTask<int> read;
            if (_stream is not null)
            {
                _raw ??= ArrayPool<byte>.Shared.Rent(RawSize);
                if (!_resolved) return SniffAsync(cancellationToken);
                read = _stream.ReadAsync(_raw.AsMemory(0, RawSize), cancellationToken);
            }
            else
            {
                _chars ??= ArrayPool<char>.Shared.Rent(4096);
                read = _text!.ReadAsync(_chars.AsMemory(), cancellationToken);
            }

            if (!read.IsCompletedSuccessfully) return FillAfterReadAsync(read, cancellationToken);
            _rawLen = read.Result;
            if (_rawLen == 0) _sourceEnded = true;
        }
    }

    private async ValueTask<bool> FillAfterReadAsync(ValueTask<int> read, CancellationToken cancellationToken)
    {
        _rawLen = await read.ConfigureAwait(false);
        if (_rawLen == 0) _sourceEnded = true;
        return await FillAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<bool> SniffAsync(CancellationToken cancellationToken)
    {
        _rawLen = 0;
        while (_rawLen < SniffLimit)
        {
            var read = await _stream!.ReadAsync(_raw.AsMemory(_rawLen, SniffLimit - _rawLen), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                _sourceEnded = true;
                break;
            }

            _rawLen += read;
            if (XmlStreamEncoding.SniffComplete(_raw.AsSpan(0, _rawLen), SniffLimit)) break;
        }

        Resolve();
        return await FillAsync(cancellationToken).ConfigureAwait(false);
    }

    private void Resolve()
    {
        _encoding = XmlStreamEncoding.Resolve(_raw.AsSpan(0, _rawLen));
        _resolved = true;
        if (_encoding.CodePage != Encoding.UTF8.CodePage)
            _transcoder = new CodePageTransformer(_encoding, Encoding.UTF8);
    }

    // Moves what has been read into the scanner as UTF-8, as much as fits. True when it put at least one byte in.
    private bool Feed()
    {
        if (_rawPos >= _rawLen) return false;

        var (array, offset, length) = _scanner.GetFree(MinFree);
        int written;
        if (_stream is not null)
        {
            if (_transcoder is null)
            {
                var n = Math.Min(_rawLen - _rawPos, length);
                Buffer.BlockCopy(_raw!, _rawPos, array, offset, n);
                _rawPos += n;
                written = n;
            }
            else
            {
                // A byte of a code page is at most three bytes of UTF-8, and the decoder may hold a character back from the last call.
                var n = Math.Min(_rawLen - _rawPos, (length - 16) / 3);
                _writer.Reset(array, offset, length);
                _transcoder.Transform(_raw.AsSpan(_rawPos, n), _writer, flush: false);
                _rawPos += n;
                written = _writer.Written;
            }
        }
        else
        {
            _encoder ??= new UTF8Encoding(false).GetEncoder();
            var n = Math.Min(_rawLen - _rawPos, (length - 16) / 3);
            _encoder.Convert(_chars.AsSpan(_rawPos, n), array.AsSpan(offset, length), flush: false, out var used, out written, out _);
            _rawPos += used;
        }

        _scanner.Commit(written);
        return written > 0;
    }

    // The source has ended and everything it gave has been fed: what a decoder or encoder holds back is flushed, then the scanner is told.
    private void Finish()
    {
        if (_finished) return;
        _finished = true;
        if (!_resolved && _stream is not null) Resolve();
        var (array, offset, length) = _scanner.GetFree(MinFree);
        var written = 0;
        if (_transcoder is not null)
        {
            _writer.Reset(array, offset, length);
            _transcoder.Transform(ReadOnlySpan<byte>.Empty, _writer, flush: true);
            written = _writer.Written;
        }
        else if (_encoder is not null)
        {
            _encoder.Convert(ReadOnlySpan<char>.Empty, array.AsSpan(offset, length), flush: true, out _, out written, out _);
        }

        _scanner.Commit(written);
        _scanner.SetEof();
    }

    // ------------------------------------------------------------------------
    // The value of the attribute to take out
    // ------------------------------------------------------------------------

    private async ValueTask DivertAsync(CancellationToken cancellationToken)
    {
        var value = _value!;
        value.Reset();
        string replacement;
        try
        {
            replacement = await _divert!.OnValue(value, cancellationToken).ConfigureAwait(false) ?? string.Empty;
            if (!value.Finished) await value.CopyToAsync(Stream.Null, cancellationToken).ConfigureAwait(false);
        }
        catch (BoundedXmlException ex)
        {
            _failure = ex;
            throw;
        }

        _scanner.FinishDivertedValue();
        _pending = string.Concat(Escape(replacement), _scanner.Quote == (byte)'"' ? "\"" : "'");
        _pendingPos = 0;
    }

    private static string Escape(string text)
    {
        if (text.AsSpan().IndexOfAny("&<>\"'\t\r\n") < 0) return text;
        var escaped = new StringBuilder(text.Length + 16);
        foreach (var c in text)
        {
            switch (c)
            {
                case '&': escaped.Append("&amp;"); break;
                case '<': escaped.Append("&lt;"); break;
                case '>': escaped.Append("&gt;"); break;
                case '"': escaped.Append("&quot;"); break;
                case '\'': escaped.Append("&apos;"); break;
                case '\t': escaped.Append("&#9;"); break;
                case '\r': escaped.Append("&#13;"); break;
                case '\n': escaped.Append("&#10;"); break;
                default: escaped.Append(c); break;
            }
        }

        return escaped.ToString();
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _scanner.Dispose();
            _value?.Dispose();
            _transcoder?.Dispose();
            if (_raw is not null) ArrayPool<byte>.Shared.Return(_raw);
            if (_chars is not null) ArrayPool<char>.Shared.Return(_chars);
            if (!_leaveOpen)
            {
                _stream?.Dispose();
                _text?.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    // An IBufferWriter over the free end of the scanner's buffer: what the code page transformer writes goes straight in.
    private sealed class FreeWriter : IBufferWriter<byte>
    {
        private byte[] _array = [];
        private int _offset;
        private int _length;

        public int Written { get; private set; }

        public void Reset(byte[] array, int offset, int length)
        {
            _array = array;
            _offset = offset;
            _length = length;
            Written = 0;
        }

        public void Advance(int count) => Written += count;

        public Memory<byte> GetMemory(int sizeHint = 0) => Window().AsMemory(_offset + Written, _length - Written);

        public Span<byte> GetSpan(int sizeHint = 0) => Window().AsSpan(_offset + Written, _length - Written);

        // The hint is only a hint: what is left is what there is, and the caller sizes its input so that the output fits.
        private byte[] Window() =>
            _length - Written < 1
                ? throw new InvalidOperationException("The input buffer is too small for the transcoded text.")
                : _array;
    }

    /// <summary>The decoded bytes of the attribute value being read from the input, from after the opening quote to the closing quote, through two pooled buffers.</summary>
    private sealed class ValueStream(BoundedXmlTextReader owner) : Stream
    {
        private const int QuartetBytes = 64 * 1024;

        private static readonly SearchValues<byte> Special = SearchValues.Create("&\"' \t\r\n"u8);

        private readonly byte[] _q = ArrayPool<byte>.Shared.Rent(QuartetBytes);
        private readonly byte[] _dec = ArrayPool<byte>.Shared.Rent(QuartetBytes / 4 * 3 + 3);
        private int _qLen;
        private int _decPos;
        private int _decLen;
        private bool _closed;
        private int _pads;
        private int _reference;
        private bool _hex;
        private int _number;
        private int _digits;

        public bool Finished => _closed && _qLen == 0 && _decPos == _decLen;

        public void Reset()
        {
            _qLen = 0;
            _decPos = 0;
            _decLen = 0;
            _closed = false;
            _pads = 0;
            _reference = 0;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
        {
            while (true)
            {
                if (_decPos < _decLen)
                {
                    var take = Math.Min(destination.Length, _decLen - _decPos);
                    _dec.AsMemory(_decPos, take).CopyTo(destination);
                    _decPos += take;
                    return take;
                }

                if (_closed && _qLen == 0) return 0;
                if (!_closed) await FillAsync(cancellationToken).ConfigureAwait(false);

                // Whole groups of four are decoded; what is left waits for the next characters, and at the closing quote there must be none.
                var status = Base64.DecodeFromUtf8(_q.AsSpan(0, _qLen), _dec, out var consumed, out var written, isFinalBlock: _closed);
                if (status == OperationStatus.InvalidData || (_closed && status != OperationStatus.Done))
                    throw BoundedXmlErrors.Base64();
                var left = _qLen - consumed;
                if (left > 0) Buffer.BlockCopy(_q, consumed, _q, 0, left);
                _qLen = left;
                _decPos = 0;
                _decLen = written;
            }
        }

        // Moves the value's bytes into the group buffer, skipping whitespace and resolving numeric references, until the buffer is full or the closing quote is read.
        private async ValueTask FillAsync(CancellationToken cancellationToken)
        {
            var scanner = owner._scanner;
            while (!_closed && _qLen < QuartetBytes - 8)
            {
                if (scanner.Pending.IsEmpty)
                {
                    if (!await owner.FillAsync(cancellationToken).ConfigureAwait(false))
                        throw BoundedXmlErrors.Malformed("an attribute value is not closed");
                    continue;
                }

                var consumed = Scan(scanner.Pending);
                scanner.Skip(consumed);
            }
        }

        private int Scan(ReadOnlySpan<byte> pending)
        {
            var quote = owner._scanner.Quote;
            var i = 0;
            while (i < pending.Length && _qLen < QuartetBytes - 8)
            {
                if (_reference != 0)
                {
                    Reference(pending[i++]);
                    continue;
                }

                var at = pending[i..].IndexOfAny(Special);
                var room = QuartetBytes - 8 - _qLen;
                var run = at < 0 ? pending.Length - i : at;
                if (run > room) run = room;
                if (run > 0)
                {
                    var bytes = pending.Slice(i, run);
                    if (_pads == 0 && bytes.IndexOf((byte)'=') < 0)
                    {
                        bytes.CopyTo(_q.AsSpan(_qLen));
                        _qLen += run;
                    }
                    else
                    {
                        foreach (var b in bytes) Append(b);
                    }

                    i += run;
                    continue;
                }

                var c = pending[i++];
                if (c == quote)
                {
                    _closed = true;
                    break;
                }

                if (c == (byte)'&') _reference = 1;
                else if (c is (byte)'"' or (byte)'\'') Append(c);
                // else whitespace: skipped
            }

            return i;
        }

        private void Append(byte c)
        {
            // Padding is the very end of the value: nothing may follow it.
            if (_pads > 0 && c != (byte)'=') throw BoundedXmlErrors.Base64();
            if (c == (byte)'=' && ++_pads > 2) throw BoundedXmlErrors.Base64();
            _q[_qLen++] = c;
        }

        // &#xA; &#10; &#43; and so on: a number is a character, whitespace is skipped and the rest must be base64. Any named entity is refused.
        private void Reference(byte c)
        {
            if (_reference == 1)
            {
                if (c != (byte)'#') throw BoundedXmlErrors.Entity();
                _reference = 2;
                _hex = false;
                _number = 0;
                _digits = 0;
                return;
            }

            if (c == (byte)';')
            {
                if (_digits == 0) throw BoundedXmlErrors.Entity();
                _reference = 0;
                if (_number is 9 or 10 or 13 or 32) return;
                if (_number > 127) throw BoundedXmlErrors.Base64();
                Append((byte)_number);
                return;
            }

            if (c == (byte)'x' && _digits == 0 && !_hex)
            {
                _hex = true;
                return;
            }

            var digit = c is >= (byte)'0' and <= (byte)'9' ? c - '0'
                : _hex && c is >= (byte)'a' and <= (byte)'f' ? c - 'a' + 10
                : _hex && c is >= (byte)'A' and <= (byte)'F' ? c - 'A' + 10
                : -1;
            if (digit < 0 || ++_digits > 6) throw BoundedXmlErrors.Entity();
            _number = _number * (_hex ? 16 : 10) + digit;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("The value of an attribute is read asynchronously.");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ArrayPool<byte>.Shared.Return(_q);
                ArrayPool<byte>.Shared.Return(_dec);
            }

            base.Dispose(disposing);
        }
    }
}
