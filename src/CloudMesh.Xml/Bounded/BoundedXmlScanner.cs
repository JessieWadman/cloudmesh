using System.Buffers;

namespace CloudMesh.Xml;

internal enum ScanResult
{
    /// <summary>Some bytes were validated and can be taken from <see cref="BoundedXmlScanner.Output"/>.</summary>
    Progress,

    /// <summary>The scanner needs more input before it can validate any more.</summary>
    NeedInput,

    /// <summary>All validated bytes have been taken and the next thing is the value of the diverted attribute.</summary>
    Divert,

    /// <summary>The whole document has been validated.</summary>
    Done,
}

/// <summary>
/// The state machine of the bounded XML front. It owns one pooled input buffer of UTF-8 bytes, validates it a token at a
/// time, and keeps the bytes it has validated, and not yet been asked for, between <c>_emit</c> and <c>_valid</c>.
/// It does no I/O: the caller puts bytes in (<see cref="GetFree"/>, <see cref="Commit"/>, <see cref="SetEof"/>), calls
/// <see cref="Advance"/>, and takes the validated bytes out (<see cref="Output"/>, <see cref="Taken"/>).
/// </summary>
/// <remarks>
/// <para>
/// Everything that is not inside a start tag is tokenized by <see cref="Utf8XmlReader"/> over the buffer: text (in
/// partial pieces, so a long run streams), comments, CDATA sections, processing instructions and end tags. Utf8XmlReader
/// needs a token whole in its block, so for those the unfinished token stays in the buffer and the scan is retried when
/// more arrives, and a token that is still unfinished at its limit is refused (so the buffer never holds more than a limit).
/// </para>
/// <para>
/// A start tag cannot be left to it: its attribute values may be larger than any buffer (the one being diverted is
/// streamed to a caller), so it is read here by a resumable state machine that follows the same grammar as
/// Utf8XmlReader's start-tag reading (a name ends at whitespace, '/', '&gt;' or '=', a value is quoted and ends at its
/// quote, a tag ends at the first '&gt;' outside quotes) and is stricter: anything it does not know to be well formed
/// is refused, never guessed, so that it cannot frame a tag differently from the parser behind it.
/// </para>
/// </remarks>
internal sealed class BoundedXmlScanner : IDisposable
{
    private const int InitialCapacity = 64 * 1024;
    private const int SlackBytes = 32 * 1024;
    private const int BatchBytes = 32 * 1024;
    private const int RescanFloor = 64 * 1024;

    private enum Mode : byte { Start, Content, Tag, DivertPending, Done }

    private enum Tag : byte { Name, AfterName, BeforeAttr, AttrName, AfterAttrName, BeforeQuote, Value, AfterValue, SelfClose }

    private enum Kind : byte { Comment, CData, ProcessingInstruction, EndTag }

    private readonly BoundedXmlOptions _o;
    private readonly XmlAttributeDivert? _divert;
    private readonly byte[][]? _names;
    private readonly byte[]? _attribute;
    private readonly int _maxCapacity;
    private readonly int _maxTagBytes;
    private readonly byte[] _nm;
    private readonly bool[]? _matched;

    private byte[] _buf;
    private int _emit;
    private int _valid;
    private int _end;
    private bool _eof;

    private Mode _mode = Mode.Start;
    private Tag _tag;
    private int _depth;
    private long _textRun;
    private int _rescanAt;
    private BoundedXmlException? _deferred;

    private int _nameLen;
    private int _attrCount;
    private int _tagMatches;
    private long _tagBytes;
    private int _valueScanned;
    private byte _quote;
    private bool _onTarget;
    private bool _attrMatches;

    public BoundedXmlScanner(BoundedXmlOptions options, XmlAttributeDivert? divert)
    {
        options.Validate();
        _o = options;
        _divert = divert;
        _maxTagBytes = options.EffectiveMaxStartTagBytes;
        _maxCapacity = (int)Math.Min(int.MaxValue - 64, (long)options.MaxNodeBytes + SlackBytes);
        _buf = ArrayPool<byte>.Shared.Rent(Math.Min(InitialCapacity, _maxCapacity));
        _nm = ArrayPool<byte>.Shared.Rent(options.MaxNameBytes);
        if (divert is not null)
        {
            _names = divert.Path.NameBytes;
            _attribute = divert.Path.AttributeBytes;
            _matched = ArrayPool<bool>.Shared.Rent(_names.Length + 1);
        }
    }

    /// <summary>How many attribute values were taken out so far.</summary>
    public int Count { get; private set; }

    public bool Eof => _eof;

    /// <summary>Validated bytes that have not been taken yet.</summary>
    public ReadOnlySpan<byte> Output => _buf.AsSpan(_emit, _valid - _emit);

    public bool HasOutput => _emit < _valid;

    /// <summary>Bytes not yet validated, from the cursor on. While a value is diverted this is the value and what follows it.</summary>
    public ReadOnlySpan<byte> Pending => _buf.AsSpan(_valid, _end - _valid);

    public byte Quote => _quote;

    /// <summary>Marks <paramref name="count"/> validated bytes as taken.</summary>
    public void Taken(int count) => _emit += count;

    /// <summary>Drops <paramref name="count"/> bytes from the cursor: the diverted value is not output.</summary>
    public void Skip(int count)
    {
        _valid += count;
        _emit = _valid;
    }

    public void FinishDivertedValue()
    {
        Count++;
        _tag = Tag.AfterValue;
        _mode = Mode.Tag;
    }

    public void SetEof() => _eof = true;

    /// <summary>The free space after the input, at least <paramref name="minimum"/> bytes of it: the buffer is compacted, then grown to its limit.</summary>
    public (byte[] Array, int Offset, int Length) GetFree(int minimum)
    {
        if (_buf.Length - _end < minimum && _emit > 0)
        {
            Buffer.BlockCopy(_buf, _emit, _buf, 0, _end - _emit);
            _valid -= _emit;
            _end -= _emit;
            _emit = 0;
        }

        if (_buf.Length - _end < minimum)
        {
            var wanted = (int)Math.Min(_maxCapacity, Math.Max(2L * _buf.Length, (long)_end + minimum));
            if (wanted - _end < minimum)
                throw BoundedXmlErrors.Malformed("a token does not fit the input buffer");
            var bigger = ArrayPool<byte>.Shared.Rent(wanted);
            Buffer.BlockCopy(_buf, 0, bigger, 0, _end);
            ArrayPool<byte>.Shared.Return(_buf);
            _buf = bigger;
        }

        return (_buf, _end, _buf.Length - _end);
    }

    public void Commit(int count) => _end += count;

    public void Dispose()
    {
        ArrayPool<byte>.Shared.Return(_buf);
        ArrayPool<byte>.Shared.Return(_nm);
        if (_matched is not null) ArrayPool<bool>.Shared.Return(_matched);
        _buf = [];
    }

    /// <summary>Validates as much as it can, up to a batch. Progress means there is output to take; a refusal that comes after output is held back until the output has been taken.</summary>
    public ScanResult Advance()
    {
        if (_deferred is { } failure)
        {
            _deferred = null;
            throw failure;
        }

        var start = _valid;
        try
        {
            while (true)
            {
                var result = Step();
                if (result != ScanResult.Progress)
                    return _valid > start ? ScanResult.Progress : result;
                if (_valid - start >= BatchBytes)
                    return ScanResult.Progress;
            }
        }
        catch (BoundedXmlException ex) when (_valid > start)
        {
            _deferred = ex;
            return ScanResult.Progress;
        }
    }

    private ScanResult Step() =>
        _mode switch
        {
            Mode.Start => StepStart(),
            Mode.Content => StepContent(),
            Mode.Tag => StepTag(),
            Mode.DivertPending => ScanResult.Divert,
            _ => ScanResult.Done,
        };

    // The byte order mark is stripped once, here. (A transcoded UTF-16 or UTF-32 mark arrives as the UTF-8 one.)
    private ScanResult StepStart()
    {
        var available = _end - _valid;
        if (available == 0)
        {
            if (_eof)
            {
                _mode = Mode.Done;
                return ScanResult.Done;
            }

            return ScanResult.NeedInput;
        }

        if (_buf[_valid] == 0xEF && available < 3 && !_eof)
            return ScanResult.NeedInput;

        if (available >= 3 && _buf[_valid] == 0xEF && _buf[_valid + 1] == 0xBB && _buf[_valid + 2] == 0xBF)
            Skip(3);

        _mode = Mode.Content;
        return ScanResult.Progress;
    }

    private ScanResult StepContent()
    {
        var available = _end - _valid;
        if (available == 0)
        {
            if (_eof)
            {
                _mode = Mode.Done;
                return ScanResult.Done;
            }

            return ScanResult.NeedInput;
        }

        var data = _buf.AsSpan(_valid, available);
        if (data[0] != (byte)'<')
            return StepText(data);

        if (available < 2)
        {
            if (_eof) throw BoundedXmlErrors.Malformed("the document ends inside markup");
            return ScanResult.NeedInput;
        }

        switch (data[1])
        {
            case (byte)'/':
                return StepToken(data, Kind.EndTag);
            case (byte)'?':
                return StepToken(data, Kind.ProcessingInstruction);
            case (byte)'!':
                return StepBang(data);
            default:
                _mode = Mode.Tag;
                _tag = Tag.Name;
                _nameLen = 0;
                _attrCount = 0;
                _tagMatches = 0;
                _onTarget = false;
                _attrMatches = false;
                _tagBytes = 0;
                _textRun = 0;
                _rescanAt = 0;
                Consume();
                return ScanResult.Progress;
        }
    }

    private ScanResult StepText(ReadOnlySpan<byte> data)
    {
        var reader = new Utf8XmlReader(data, _eof, new Utf8XmlReaderState(_depth), skipByteOrderMark: false, emitPartialText: true);
        if (!reader.Read() || reader.TokenType != Utf8XmlTokenType.Text)
            throw BoundedXmlErrors.Malformed("text could not be read");

        var length = reader.RawTokenSpan.Length;
        _textRun += length;
        if (_o.MaxTextBytes is { } cap && _textRun > cap)
            throw BoundedXmlErrors.Text();

        _valid += length;
        return ScanResult.Progress;
    }

    private ScanResult StepBang(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith("<!--"u8))
            return StepToken(data, Kind.Comment);
        if (data.StartsWith("<![CDATA["u8))
            return StepToken(data, Kind.CData);
        if (data.StartsWith("<!DOCTYPE"u8))
            throw BoundedXmlErrors.Dtd();

        // Too short to tell yet: wait while what there is can still become one of them.
        if (!_eof && ("<!--"u8.StartsWith(data) || "<![CDATA["u8.StartsWith(data) || "<!DOCTYPE"u8.StartsWith(data)))
            return ScanResult.NeedInput;

        throw BoundedXmlErrors.Malformed("unsupported markup declaration");
    }

    // A comment, CDATA section, processing instruction or end tag: Utf8XmlReader finds where it ends. One that has not
    // ended is kept and read again when more arrives, unless it is already larger than its limit.
    private ScanResult StepToken(ReadOnlySpan<byte> data, Kind kind)
    {
        var prefix = kind switch { Kind.Comment => 4, Kind.CData => 9, _ => 2 };
        var limit = kind == Kind.EndTag ? _o.MaxNameBytes : _o.MaxNodeBytes;

        if (!_eof && data.Length < _rescanAt)
            return ScanResult.NeedInput;

        var reader = new Utf8XmlReader(data, _eof, new Utf8XmlReaderState(_depth), skipByteOrderMark: false, emitPartialText: true);
        bool read;
        try
        {
            read = reader.Read();
        }
        catch (InvalidDataException ex)
        {
            throw BoundedXmlErrors.Malformed("a token is unterminated or malformed", ex);
        }

        if (!read)
        {
            if (_eof) throw BoundedXmlErrors.Malformed("the document ends inside markup");
            if (data.Length - prefix > limit + 3)
                throw Refusal(kind);

            // Do not read a big token again for every few bytes that arrive: wait until it has grown by half, never past the limit.
            _rescanAt = data.Length >= RescanFloor ? (int)Math.Min((long)data.Length * 2, (long)limit + prefix + 4) : 0;
            return ScanResult.NeedInput;
        }

        var length = reader.RawTokenSpan.Length;
        if (kind == Kind.EndTag)
        {
            if (length - 3 > limit) throw Refusal(kind);
            _depth = reader.CurrentState.Depth;
        }
        else if (reader.ValueSpan.Length > limit)
        {
            throw Refusal(kind);
        }

        _rescanAt = 0;
        _textRun = 0;
        _valid += length;
        return ScanResult.Progress;
    }

    private static BoundedXmlException Refusal(Kind kind) =>
        kind switch
        {
            Kind.Comment => BoundedXmlErrors.Node("a comment"),
            Kind.CData => BoundedXmlErrors.Node("a CDATA section"),
            Kind.ProcessingInstruction => BoundedXmlErrors.Node("a processing instruction"),
            _ => BoundedXmlErrors.Name("an end tag name"),
        };

    // ------------------------------------------------------------------------
    // Start tags
    // ------------------------------------------------------------------------

    private ScanResult StepTag()
    {
        var buf = _buf;
        while (_valid < _end)
        {
            var c = buf[_valid];
            switch (_tag)
            {
                case Tag.Name:
                    if (IsWhitespace(c) || c is (byte)'/' or (byte)'>' or (byte)'=')
                    {
                        if (_nameLen == 0 || c == (byte)'=')
                            throw BoundedXmlErrors.Malformed("a start tag has no name");
                        EndElementName();
                        _tag = Tag.AfterName;
                        break;
                    }

                    Accept(c, "an element name");
                    Consume();
                    break;

                case Tag.AfterName:
                case Tag.AfterValue:
                    if (IsWhitespace(c))
                    {
                        _tag = Tag.BeforeAttr;
                        Consume();
                    }
                    else if (c == (byte)'/')
                    {
                        _tag = Tag.SelfClose;
                        Consume();
                    }
                    else if (c == (byte)'>')
                    {
                        return EndStartTag(empty: false);
                    }
                    else
                    {
                        throw BoundedXmlErrors.Malformed("a start tag is malformed");
                    }

                    break;

                case Tag.BeforeAttr:
                    if (IsWhitespace(c))
                    {
                        Consume();
                    }
                    else if (c == (byte)'/')
                    {
                        _tag = Tag.SelfClose;
                        Consume();
                    }
                    else if (c == (byte)'>')
                    {
                        return EndStartTag(empty: false);
                    }
                    else if (c is (byte)'=' or (byte)'"' or (byte)'\'' or (byte)'<')
                    {
                        throw BoundedXmlErrors.Malformed("a start tag is malformed");
                    }
                    else
                    {
                        if (++_attrCount > _o.MaxAttributesPerElement) throw BoundedXmlErrors.Attributes();
                        _nameLen = 0;
                        _tag = Tag.AttrName;
                        Accept(c, "an attribute name");
                        Consume();
                    }

                    break;

                case Tag.AttrName:
                    if (c == (byte)'=')
                    {
                        EndAttributeName();
                        _tag = Tag.BeforeQuote;
                        Consume();
                    }
                    else if (IsWhitespace(c))
                    {
                        EndAttributeName();
                        _tag = Tag.AfterAttrName;
                        Consume();
                    }
                    else if (c is (byte)'/' or (byte)'>')
                    {
                        throw BoundedXmlErrors.Malformed("an attribute has no value");
                    }
                    else
                    {
                        Accept(c, "an attribute name");
                        Consume();
                    }

                    break;

                case Tag.AfterAttrName:
                    if (IsWhitespace(c))
                    {
                        Consume();
                    }
                    else if (c == (byte)'=')
                    {
                        _tag = Tag.BeforeQuote;
                        Consume();
                    }
                    else
                    {
                        throw BoundedXmlErrors.Malformed("an attribute has no value");
                    }

                    break;

                case Tag.BeforeQuote:
                    if (IsWhitespace(c))
                    {
                        Consume();
                    }
                    else if (c is (byte)'"' or (byte)'\'')
                    {
                        _quote = c;
                        _valueScanned = 0;
                        _tag = Tag.Value;
                        Consume(); // the opening quote is output; the value is either output or, for the diverted attribute, not
                        if (_attrMatches)
                        {
                            _mode = Mode.DivertPending;
                            return ScanResult.Divert;
                        }
                    }
                    else
                    {
                        throw BoundedXmlErrors.Malformed("an attribute value is not quoted");
                    }

                    break;

                case Tag.Value:
                {
                    // The value is held here until its closing quote has been seen, and only then passed on, so that no part of a value over the limit is ever
                    // passed on. It is at most the limit (and a few bytes) that is held, and the part already looked through is not looked through again.
                    var span = buf.AsSpan(_valid, _end - _valid);
                    var at = span[_valueScanned..].IndexOfAny(_quote, (byte)'<');
                    if (at < 0)
                    {
                        _valueScanned = span.Length;
                        if (span.Length > _o.MaxNodeBytes) throw BoundedXmlErrors.Node("an attribute value");
                        if (_eof) throw BoundedXmlErrors.Malformed("the document ends inside a start tag");
                        return ScanResult.NeedInput;
                    }

                    at += _valueScanned;
                    if (span[at] == (byte)'<') throw BoundedXmlErrors.Malformed("an attribute value holds '<'");
                    if (at > _o.MaxNodeBytes) throw BoundedXmlErrors.Node("an attribute value");
                    if (_tagBytes + at > _maxTagBytes) throw BoundedXmlErrors.StartTag();
                    _tagBytes += at;
                    _valid += at;
                    _valueScanned = 0;
                    Consume();
                    _tag = Tag.AfterValue;
                    break;
                }

                default: // SelfClose
                    if (c != (byte)'>') throw BoundedXmlErrors.Malformed("a start tag is malformed");
                    return EndStartTag(empty: true);
            }
        }

        if (_eof) throw BoundedXmlErrors.Malformed("the document ends inside a start tag");
        return ScanResult.NeedInput;
    }

    private ScanResult EndStartTag(bool empty)
    {
        if (!empty && ++_depth > _o.MaxDepth) throw BoundedXmlErrors.Depth();
        Consume();
        _mode = Mode.Content;
        return ScanResult.Progress;
    }

    // One byte of the tag is accepted and passed on.
    private void Consume()
    {
        if (++_tagBytes > _maxTagBytes) throw BoundedXmlErrors.StartTag();
        _valid++;
    }

    private void Accept(byte c, string what)
    {
        if (c is (byte)'"' or (byte)'\'' or (byte)'<')
            throw BoundedXmlErrors.Malformed("a name holds a quote or '<'");
        if (_nameLen >= _o.MaxNameBytes)
            throw BoundedXmlErrors.Name(what);
        _nm[_nameLen++] = c;
    }

    private ReadOnlySpan<byte> LocalName()
    {
        var name = _nm.AsSpan(0, _nameLen);
        var colon = name.LastIndexOf((byte)':');
        return colon >= 0 ? name[(colon + 1)..] : name;
    }

    // The element name is complete: is this element on the path, and is it the one that holds the attribute?
    private void EndElementName()
    {
        _tagMatches = 0;
        _onTarget = false;
        if (_names is null) return;

        var d = _depth;
        var onPath = d < _names.Length
            && (d == 0 || _matched![d - 1])
            && (_names[d].AsSpan().SequenceEqual("*"u8) || LocalName().SequenceEqual(_names[d]));
        if (d < _names.Length) _matched![d] = onPath;
        _onTarget = onPath && d == _names.Length - 1;
    }

    // The attribute name is complete. A match is decided by local name, so a prefix does not matter; a namespace
    // declaration (xmlns, xmlns:x) is not an attribute of the element, whatever it is called.
    private void EndAttributeName()
    {
        _attrMatches = false;
        if (!_onTarget) return;

        var name = _nm.AsSpan(0, _nameLen);
        if (name.SequenceEqual("xmlns"u8) || name.StartsWith("xmlns:"u8)) return;
        if (!LocalName().SequenceEqual(_attribute)) return;

        _attrMatches = true;
        if (++_tagMatches > 1) throw BoundedXmlErrors.DuplicateAttribute();
        if (!_divert!.Many)
        {
            if (Count > 0) throw BoundedXmlErrors.MatchedMoreThanOnce();
        }
        else if (Count >= _divert.MaxItems)
        {
            throw BoundedXmlErrors.TooManyMatches(_divert.MaxItems);
        }
    }

    private static bool IsWhitespace(byte c) => c is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';
}
