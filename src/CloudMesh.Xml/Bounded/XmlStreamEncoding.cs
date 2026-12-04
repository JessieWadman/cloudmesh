using System.Text;

namespace CloudMesh.Xml;

/// <summary>
/// Chooses the encoding of an XML byte stream from its first bytes, with <see cref="XmlEncodingDetector"/>, the same
/// detection <see cref="EncodedXmlReader"/> uses. A stream cannot be handed to <see cref="EncodedXmlReader"/> whole (it
/// transcodes a complete buffer in one go), so the bounded front reads a prefix, asks the detector, and transcodes the rest
/// in chunks with <see cref="CodePages.CodePageTransformer"/>, which is what <see cref="EncodedXmlReader"/> does with a buffer.
/// </summary>
internal static class XmlStreamEncoding
{
    private static ReadOnlySpan<byte> Utf8Bom => [0xEF, 0xBB, 0xBF];

    /// <summary>True when the first bytes of the stream, <paramref name="prefix"/>, are enough for the detector: nothing that comes later can change the answer.</summary>
    public static bool SniffComplete(ReadOnlySpan<byte> prefix, int sniffLimit)
    {
        if (prefix.Length >= sniffLimit) return true;
        if (prefix.Length < 5 && "<?xml"u8.StartsWith(prefix)) return false; // it may yet be a declaration
        if (prefix.Length < 4) return false;

        // A byte order mark decides it (the detector looks at nothing else once it has seen one).
        if (prefix.StartsWith(Utf8Bom)) return true;
        if (prefix[0] == 0xFF && prefix[1] == 0xFE) return true;
        if (prefix[0] == 0xFE && prefix[1] == 0xFF) return true;
        if (prefix[0] == 0x00 && prefix[1] == 0x00 && prefix[2] == 0xFE && prefix[3] == 0xFF) return true;

        // An ASCII-compatible document: the declaration, if there is one, ends with "?>".
        if (prefix.StartsWith("<?xml"u8)) return prefix.IndexOf("?>"u8) >= 0;

        // UTF-16, UTF-32 or EBCDIC with a declaration: it is in the wide characters, a few bytes further on.
        if (IsWideOrEbcdicDeclaration(prefix)) return false;

        return true;
    }

    /// <summary>The encoding of a document that starts with <paramref name="prefix"/>.</summary>
    /// <exception cref="BoundedXmlException">The document names an encoding that is not known.</exception>
    public static Encoding Resolve(ReadOnlySpan<byte> prefix)
    {
        Encoding detected;
        try
        {
            detected = XmlEncodingDetector.Detect(prefix);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            throw BoundedXmlErrors.Encoding();
        }

        // A declaration of a wide encoding in bytes that are plainly single-byte text is the author's mistake: they are read as the bytes are, as UTF-8.
        if (detected.CodePage is 1200 or 1201 or 12000 or 12001)
        {
            var start = prefix.StartsWith(Utf8Bom) ? 3 : 0;
            if (prefix[start..].StartsWith("<?xml"u8))
                return new UTF8Encoding(false);
        }

        return detected;
    }

    private static bool IsWideOrEbcdicDeclaration(ReadOnlySpan<byte> p) =>
        (p[0] == 0x00 && p[1] == 0x3C && p[2] == 0x00 && p[3] == 0x3F)
        || (p[0] == 0x3C && p[1] == 0x00 && p[2] == 0x3F && p[3] == 0x00)
        || (p[0] == 0x4C && p[1] == 0x6F && p[2] == 0xA7 && p[3] == 0x94);
}
