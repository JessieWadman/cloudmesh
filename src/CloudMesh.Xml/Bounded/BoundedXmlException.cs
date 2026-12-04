using System.Xml;

namespace CloudMesh.Xml;

/// <summary>What the bounded XML front refused.</summary>
public enum BoundedXmlError
{
    /// <summary>A comment, CDATA section, processing instruction or attribute value is larger than <see cref="BoundedXmlOptions.MaxNodeBytes"/>.</summary>
    NodeTooLarge,

    /// <summary>A run of text is larger than <see cref="BoundedXmlOptions.MaxTextBytes"/>.</summary>
    TextTooLarge,

    /// <summary>An element or attribute name is longer than <see cref="BoundedXmlOptions.MaxNameBytes"/>.</summary>
    NameTooLong,

    /// <summary>A start tag has more attributes than <see cref="BoundedXmlOptions.MaxAttributesPerElement"/>.</summary>
    TooManyAttributes,

    /// <summary>A start tag is larger than <see cref="BoundedXmlOptions.MaxStartTagBytes"/>.</summary>
    StartTagTooLarge,

    /// <summary>Elements nest deeper than <see cref="BoundedXmlOptions.MaxDepth"/>.</summary>
    TooDeep,

    /// <summary>The document has a document type declaration (DTD), which is always refused.</summary>
    DtdNotAllowed,

    /// <summary>The markup is not well formed in a way the front depends on (an unterminated token, a malformed tag, end of input inside markup).</summary>
    Malformed,

    /// <summary>The document is in a character encoding that is unknown here.</summary>
    UnsupportedEncoding,

    /// <summary>The element that carries the diverted attribute carries a second attribute of the same local name (under another prefix, or the same).</summary>
    DuplicateAttribute,

    /// <summary>A single-match <see cref="XmlAttributeDivert"/> matched a second time.</summary>
    MatchedMoreThanOnce,

    /// <summary>A many-match <see cref="XmlAttributeDivert"/> matched more than <see cref="XmlAttributeDivert.MaxItems"/> times.</summary>
    TooManyMatches,

    /// <summary>The diverted attribute value is not base64 (a bad character, a bad group, or bytes after padding).</summary>
    InvalidBase64,

    /// <summary>The diverted attribute value holds a named entity, or a character reference that is malformed.</summary>
    EntityInValue,
}

/// <summary>
/// Thrown when the bounded XML front refuses its input. It derives from <see cref="XmlException"/>, the type a consumer of an
/// <see cref="XmlReader"/> already handles for a document that is not acceptable. Messages name the limit that was hit and
/// never repeat anything from the document.
/// </summary>
public sealed class BoundedXmlException : XmlException
{
    internal BoundedXmlException(BoundedXmlError error, string message, string? limit = null, Exception? inner = null)
        : base(message, inner)
    {
        Error = error;
        Limit = limit;
    }

    /// <summary>What was refused.</summary>
    public BoundedXmlError Error { get; }

    /// <summary>The name of the <see cref="BoundedXmlOptions"/> property whose limit was hit, or <see langword="null"/> when the refusal is not about a limit.</summary>
    public string? Limit { get; }
}

internal static class BoundedXmlErrors
{
    public static BoundedXmlException Node(string what) =>
        new(BoundedXmlError.NodeTooLarge, "The document holds " + what + " larger than the MaxNodeBytes limit.", nameof(BoundedXmlOptions.MaxNodeBytes));

    public static BoundedXmlException Text() =>
        new(BoundedXmlError.TextTooLarge, "A run of text of the document is larger than the MaxTextBytes limit.", nameof(BoundedXmlOptions.MaxTextBytes));

    public static BoundedXmlException Name(string what) =>
        new(BoundedXmlError.NameTooLong, "The document holds " + what + " longer than the MaxNameBytes limit.", nameof(BoundedXmlOptions.MaxNameBytes));

    public static BoundedXmlException Attributes() =>
        new(BoundedXmlError.TooManyAttributes, "An element of the document has more attributes than the MaxAttributesPerElement limit.", nameof(BoundedXmlOptions.MaxAttributesPerElement));

    public static BoundedXmlException StartTag() =>
        new(BoundedXmlError.StartTagTooLarge, "A start tag of the document is larger than the MaxStartTagBytes limit.", nameof(BoundedXmlOptions.MaxStartTagBytes));

    public static BoundedXmlException Depth() =>
        new(BoundedXmlError.TooDeep, "The document is nested more deeply than the MaxDepth limit.", nameof(BoundedXmlOptions.MaxDepth));

    public static BoundedXmlException Dtd() =>
        new(BoundedXmlError.DtdNotAllowed, "The document has a document type declaration (DTD), which is not allowed.");

    public static BoundedXmlException Malformed(string what, Exception? inner = null) =>
        new(BoundedXmlError.Malformed, "The document is not well formed: " + what + ".", inner: inner);

    public static BoundedXmlException Encoding() =>
        new(BoundedXmlError.UnsupportedEncoding, "The document is in a character encoding that is not supported.");

    public static BoundedXmlException DuplicateAttribute() =>
        new(BoundedXmlError.DuplicateAttribute, "An element carries the diverted attribute more than once (under different prefixes, or the same).");

    public static BoundedXmlException MatchedMoreThanOnce() =>
        new(BoundedXmlError.MatchedMoreThanOnce, "The document matches the diverted attribute path more than once, and only one match is allowed.");

    public static BoundedXmlException TooManyMatches(int max) =>
        new(BoundedXmlError.TooManyMatches, "The document matches the diverted attribute path more than " + max + " times.");

    public static BoundedXmlException Base64() =>
        new(BoundedXmlError.InvalidBase64, "The value of the diverted attribute is not base64.");

    public static BoundedXmlException Entity() =>
        new(BoundedXmlError.EntityInValue, "The value of the diverted attribute holds a named entity or a malformed character reference.");
}
