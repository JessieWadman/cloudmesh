using System.Text;

namespace CloudMesh.Xml;

/// <summary>
/// The text of an XML document that a parser may safely read. API declaration only: the implementation follows.
/// </summary>
public sealed class BoundedXmlTextReader : TextReader
{
    /// <summary>Creates a reader over a stream of XML bytes.</summary>
    public BoundedXmlTextReader(Stream input, BoundedXmlOptions? options = null, XmlAttributeDivert? divert = null, bool leaveOpen = true, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    /// <summary>Creates a reader over text that is already decoded.</summary>
    public BoundedXmlTextReader(TextReader input, BoundedXmlOptions? options = null, XmlAttributeDivert? divert = null, bool leaveOpen = true, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    /// <summary>How many attribute values were taken out and replaced so far.</summary>
    public int Count => 0;

    /// <summary>The encoding the bytes were read as.</summary>
    public Encoding? DetectedEncoding => null;
}
