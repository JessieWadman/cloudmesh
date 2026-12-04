using System.Xml;

namespace CloudMesh.Xml;

/// <summary>
/// The way to read XML that came from outside with <see cref="XmlReader"/>. API declaration only: the implementation follows.
/// </summary>
public static class BoundedXml
{
    /// <summary>A reader over a stream that refuses what is over the options.</summary>
    public static XmlReader CreateReader(Stream input, XmlReaderSettings? settings = null, BoundedXmlOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    /// <summary>A reader over text that is already decoded.</summary>
    public static XmlReader CreateReader(TextReader input, XmlReaderSettings? settings = null, BoundedXmlOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    /// <summary>A reader that takes the base64 value of one attribute out on the way.</summary>
    public static XmlReader CreateDivertingReader(Stream input, XmlAttributeDivert divert, out BoundedXmlTextReader text, XmlReaderSettings? settings = null, BoundedXmlOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
