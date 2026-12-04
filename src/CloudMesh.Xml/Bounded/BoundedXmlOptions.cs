namespace CloudMesh.Xml;

/// <summary>
/// Limits applied by the bounded XML front (<see cref="BoundedXml"/>, <see cref="BoundedXmlTextReader"/>) to XML that
/// comes from outside. Every limit is checked incrementally: input past a limit is refused without being buffered.
/// A real document is far inside every default.
/// </summary>
/// <remarks>
/// Sizes are counted in UTF-8 bytes of the (transcoded) document, not in characters of the source encoding.
/// </remarks>
public sealed record BoundedXmlOptions
{
    /// <summary>The default for <see cref="MaxNodeBytes"/>: 1 MiB.</summary>
    public const int DefaultMaxNodeBytes = 1 << 20;

    /// <summary>The default for <see cref="MaxNameBytes"/>: 256.</summary>
    public const int DefaultMaxNameBytes = 256;

    /// <summary>The default for <see cref="MaxAttributesPerElement"/>: 1024.</summary>
    public const int DefaultMaxAttributesPerElement = 1024;

    /// <summary>The default for <see cref="MaxDepth"/>: 1024.</summary>
    public const int DefaultMaxDepth = 1024;

    /// <summary>The largest value accepted for a size or count option (1 GiB).</summary>
    public const int MaxConfigurableValue = 1 << 30;

    /// <summary>
    /// The options that apply when none are given.
    /// </summary>
    public static BoundedXmlOptions Default { get; } = new();

    /// <summary>
    /// Bytes of one comment, CDATA section, processing instruction or attribute value (the content between the
    /// delimiters). Default 1 MiB. A comment, CDATA section or processing instruction is buffered whole (up to this
    /// limit) before it is handed on; an attribute value is handed on as it is read and counted as it goes, so a value
    /// past the limit is refused at the limit. The one attribute taken by an <see cref="XmlAttributeDivert"/> is not
    /// subject to this limit: it is streamed to the caller instead of being held.
    /// </summary>
    public int MaxNodeBytes { get; init; } = DefaultMaxNodeBytes;

    /// <summary>
    /// Bytes of one run of text between markup, or <see langword="null"/> (the default) for no limit.
    /// </summary>
    /// <remarks>
    /// Text is never buffered by the front: it is streamed through, so a consumer that streams it
    /// (<c>XmlReader.ReadElementContentAsBase64</c>, <c>ReadValueChunk</c>) needs no limit and a 64 MiB text node
    /// costs what a 1 MiB one does. A consumer that materialises text (<c>XDocument</c>, <c>XmlDocument</c>,
    /// <c>XPathDocument</c>, <c>XslCompiledTransform</c> input, <c>ReadString</c>) should set this, for example to
    /// <see cref="DefaultMaxNodeBytes"/>.
    /// </remarks>
    public int? MaxTextBytes { get; init; }

    /// <summary>Bytes of an element or attribute name, prefix included. An end tag, whitespace included, is held to the same limit. Default 256.</summary>
    public int MaxNameBytes { get; init; } = DefaultMaxNameBytes;

    /// <summary>Attributes of one start tag, namespace declarations included. Default 1024.</summary>
    public int MaxAttributesPerElement { get; init; } = DefaultMaxAttributesPerElement;

    /// <summary>Nesting of elements. Default 1024.</summary>
    public int MaxDepth { get; init; } = DefaultMaxDepth;

    /// <summary>
    /// Bytes of one start tag as the parser behind the front will hold it (names, attribute values and the
    /// whitespace between them; a value taken by an <see cref="XmlAttributeDivert"/> is not counted). A parser holds the
    /// attributes of a tag whole, so this bounds the sum where <see cref="MaxNodeBytes"/> bounds each value. The default,
    /// <see langword="null"/>, is four times <see cref="MaxNodeBytes"/>.
    /// </summary>
    public int? MaxStartTagBytes { get; init; }

    /// <summary>The start tag limit in effect: <see cref="MaxStartTagBytes"/>, or four times <see cref="MaxNodeBytes"/> when that is not set.</summary>
    public int EffectiveMaxStartTagBytes =>
        MaxStartTagBytes ?? (int)Math.Min(MaxConfigurableValue, 4L * MaxNodeBytes);

    /// <summary>Throws <see cref="ArgumentOutOfRangeException"/> when a limit is not between 1 and <see cref="MaxConfigurableValue"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A limit is out of range.</exception>
    public void Validate()
    {
        Check(MaxNodeBytes, nameof(MaxNodeBytes));
        Check(MaxNameBytes, nameof(MaxNameBytes));
        Check(MaxAttributesPerElement, nameof(MaxAttributesPerElement));
        Check(MaxDepth, nameof(MaxDepth));
        if (MaxTextBytes is { } text) Check(text, nameof(MaxTextBytes));
        if (MaxStartTagBytes is { } tag) Check(tag, nameof(MaxStartTagBytes));
    }

    private static void Check(int value, string name)
    {
        if (value < 1 || value > MaxConfigurableValue)
            throw new ArgumentOutOfRangeException(name, "Every limit must be between 1 and " + MaxConfigurableValue + ".");
    }
}
