using System.Xml;

namespace CloudMesh.Xml;

/// <summary>
/// The way to read XML that came from outside with <see cref="XmlReader"/> (and so with <c>XDocument</c>, <c>XmlDocument</c>,
/// <c>XPathDocument</c> and <c>XslCompiledTransform</c>, which read through one).
/// </summary>
/// <remarks>
/// <para>
/// <c>CreateReader</c> returns an ordinary <see cref="XmlReader"/> that reads through a <see cref="BoundedXmlTextReader"/>.
/// A comment, CDATA section, processing instruction or attribute value over <see cref="BoundedXmlOptions.MaxNodeBytes"/>, a name
/// over <see cref="BoundedXmlOptions.MaxNameBytes"/>, more than <see cref="BoundedXmlOptions.MaxAttributesPerElement"/> attributes on a tag,
/// or nesting over <see cref="BoundedXmlOptions.MaxDepth"/> is refused (a <see cref="BoundedXmlException"/> from the read that reaches it)
/// before the parser has held it, and a DTD is always refused. Text is streamed, so <c>ReadElementContentAsBase64</c> and
/// <c>ReadValueChunk</c> stay incremental. What exactly is guaranteed is on <see cref="BoundedXmlTextReader"/>.
/// </para>
/// <para>
/// The settings are copied, never changed; <see cref="XmlReaderSettings.DtdProcessing"/> is forced to
/// <see cref="DtdProcessing.Prohibit"/> and <see cref="XmlReaderSettings.XmlResolver"/> to <see langword="null"/>. The input is
/// closed with the returned reader only if <see cref="XmlReaderSettings.CloseInput"/> is set.
/// </para>
/// </remarks>
public static class BoundedXml
{
    /// <summary>A reader over <paramref name="input"/> that refuses what is over <paramref name="options"/>. Dispose it to return its pooled buffers.</summary>
    /// <param name="input">The XML bytes. The byte order mark or the encoding the XML declaration names is honoured, else UTF-8; an encoding .NET does not know is refused with <see cref="BoundedXmlError.UnsupportedEncoding"/>.</param>
    /// <param name="settings">Reader settings (for example <c>Async = true</c>, <c>IgnoreWhitespace</c>); <see langword="null"/> for the defaults.</param>
    /// <param name="options">The limits; <see langword="null"/> for <see cref="BoundedXmlOptions.Default"/>.</param>
    /// <param name="cancellationToken">Observed by every read of the input.</param>
    public static XmlReader CreateReader(Stream input, XmlReaderSettings? settings = null, BoundedXmlOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var text = new BoundedXmlTextReader(input, Checked(options), null, leaveOpen: !(settings?.CloseInput ?? false), cancellationToken);
        return Create(text, settings);
    }

    /// <summary>A reader over text that is already decoded (a string, a <see cref="StringReader"/>). The text reader is closed with the returned reader only if <see cref="XmlReaderSettings.CloseInput"/> is set.</summary>
    /// <param name="input">The XML text.</param>
    /// <param name="settings">Reader settings; <see langword="null"/> for the defaults.</param>
    /// <param name="options">The limits; <see langword="null"/> for <see cref="BoundedXmlOptions.Default"/>.</param>
    /// <param name="cancellationToken">Observed by every read of the input.</param>
    public static XmlReader CreateReader(TextReader input, XmlReaderSettings? settings = null, BoundedXmlOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var text = new BoundedXmlTextReader(input, Checked(options), null, leaveOpen: !(settings?.CloseInput ?? false), cancellationToken);
        return Create(text, settings);
    }

    /// <summary>
    /// Like <see cref="CreateReader(Stream, XmlReaderSettings?, BoundedXmlOptions?, CancellationToken)"/>, and the base64 value of one attribute is taken out on the way
    /// (see <see cref="XmlAttributeDivert"/>): the parser sees the replacement text in its place. Needs an asynchronous reader (<c>Async = true</c>, <c>ReadAsync</c>).
    /// </summary>
    /// <param name="input">The XML bytes.</param>
    /// <param name="divert">The attribute to take out, and what takes it.</param>
    /// <param name="text">The reader the parser reads through; <see cref="BoundedXmlTextReader.Count"/> reports how many values were taken.</param>
    /// <param name="settings">Reader settings; <see langword="null"/> for the defaults. <c>Async</c> should be set.</param>
    /// <param name="options">The limits; <see langword="null"/> for <see cref="BoundedXmlOptions.Default"/>.</param>
    /// <param name="cancellationToken">Observed by every read of the input.</param>
    public static XmlReader CreateDivertingReader(Stream input, XmlAttributeDivert divert, out BoundedXmlTextReader text, XmlReaderSettings? settings = null, BoundedXmlOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(divert);
        text = new BoundedXmlTextReader(input, Checked(options), divert, leaveOpen: !(settings?.CloseInput ?? false), cancellationToken);
        return Create(text, settings);
    }

    private static XmlReader Create(BoundedXmlTextReader text, XmlReaderSettings? settings)
    {
        try
        {
            return XmlReader.Create(text, Harden(settings));
        }
        catch
        {
            text.Dispose();
            throw;
        }
    }

    private static BoundedXmlOptions Checked(BoundedXmlOptions? options)
    {
        var effective = options ?? BoundedXmlOptions.Default;
        effective.Validate();
        return effective;
    }

    /// <summary>The reader settings the bounded reader parses with: the caller's, with the DTD refused, no resolver, and the bounded text reader closed with the XML reader (it holds pooled buffers).</summary>
    internal static XmlReaderSettings Harden(XmlReaderSettings? settings)
    {
        var effective = settings?.Clone() ?? new XmlReaderSettings();
        effective.DtdProcessing = DtdProcessing.Prohibit;
        effective.XmlResolver = null;
        effective.CloseInput = true; // the bounded text reader is ours: closing it returns its buffers, and it leaves the caller's input as the caller's own CloseInput says
        return effective;
    }
}
