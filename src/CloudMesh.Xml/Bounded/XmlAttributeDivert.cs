using System.Text;

namespace CloudMesh.Xml;

/// <summary>
/// Where an attribute is: a path of element local names from the document element, and the local name of the attribute,
/// for example <c>/DocumentReference/content/attachment/data/@value</c>. Prefixes are ignored on both the path and the
/// document (<c>fhir:data</c> and <c>data</c> are the same step), and a step of <c>*</c> matches any element.
/// </summary>
public sealed class XmlAttributePath
{
    /// <summary>The longest name, in UTF-8 bytes, a path may hold.</summary>
    public const int MaxNameBytes = 256;

    private XmlAttributePath(string[] names, string attribute)
    {
        Names = names;
        Attribute = attribute;
        NameBytes = [.. names.Select(Encoding.UTF8.GetBytes)];
        AttributeBytes = Encoding.UTF8.GetBytes(attribute);
    }

    /// <summary>The element local names, outermost first. <c>*</c> matches any element.</summary>
    public IReadOnlyList<string> Names { get; }

    /// <summary>The attribute local name.</summary>
    public string Attribute { get; }

    internal byte[][] NameBytes { get; }

    internal byte[] AttributeBytes { get; }

    /// <summary>Parses <c>/a/b/@attribute</c>.</summary>
    /// <param name="path">The path: element names (a <c>*</c> step allowed) and a last <c>@attribute</c> step.</param>
    /// <param name="result">The path, or <see langword="null"/>.</param>
    /// <param name="error">Why the path was refused, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the path is valid.</returns>
    public static bool TryParse(string? path, out XmlAttributePath? result, out string? error)
    {
        result = null;
        if (string.IsNullOrEmpty(path) || path[0] != '/')
        {
            error = "The path must start with '/'.";
            return false;
        }

        var steps = path.Split('/')[1..];
        if (steps.Length < 2 || steps[^1].Length < 2 || steps[^1][0] != '@')
        {
            error = "The path must end with an attribute step such as '@value', after at least one element.";
            return false;
        }

        var names = new List<string>(steps.Length - 1);
        for (var i = 0; i < steps.Length - 1; i++)
        {
            var local = Local(steps[i]);
            if (local == "*")
            {
                names.Add(local);
                continue;
            }

            if (!IsPlainName(local, out error)) return false;
            if (Encoding.UTF8.GetByteCount(local) > MaxNameBytes)
            {
                error = "A name of the path is longer than " + MaxNameBytes + " bytes.";
                return false;
            }

            names.Add(local);
        }

        var attribute = Local(steps[^1][1..]);
        if (!IsPlainName(attribute, out error)) return false;
        if (Encoding.UTF8.GetByteCount(attribute) > MaxNameBytes)
        {
            error = "The attribute name of the path is longer than " + MaxNameBytes + " bytes.";
            return false;
        }

        result = new XmlAttributePath([.. names], attribute);
        error = null;
        return true;
    }

    /// <summary>Parses <c>/a/b/@attribute</c>.</summary>
    /// <exception cref="ArgumentException">The path is not valid.</exception>
    public static XmlAttributePath Parse(string path) =>
        TryParse(path, out var result, out var error) ? result! : throw new ArgumentException(error, nameof(path));

    /// <inheritdoc/>
    public override string ToString() => "/" + string.Join('/', Names) + "/@" + Attribute;

    private static string Local(string step)
    {
        var colon = step.LastIndexOf(':');
        return colon >= 0 ? step[(colon + 1)..] : step;
    }

    private static bool IsPlainName(string name, out string? error)
    {
        if (name.Length == 0 || name.AsSpan().IndexOfAny(" \t\r\n[]@*()'\"<>=&{}|,") >= 0)
        {
            error = "A step of the path must be a plain name.";
            return false;
        }

        error = null;
        return true;
    }
}

/// <summary>
/// One attribute whose base64 value is taken out of the document on its way through the bounded front, and what takes
/// its place.
/// </summary>
/// <remarks>
/// <para>
/// The value is decoded in pooled chunks and handed to <see cref="OnValue"/> as a <see cref="Stream"/> (asynchronous reads only); the
/// parser behind the front sees the string <see cref="OnValue"/> returns, escaped, in its place. Memory is a few pooled
/// buffers whatever the size of the value. In the value, whitespace is skipped and numeric character references
/// (<c>&amp;#xA;</c>, <c>&amp;#43;</c>) are understood; a named entity (<c>&amp;amp;</c>) is not base64 and is refused with
/// <see cref="BoundedXmlError.EntityInValue"/>. The decoded stream ends at the closing quote; what is not read is skipped.
/// </para>
/// <para>
/// An element that carries the attribute twice (under different prefixes, or the same) is refused with
/// <see cref="BoundedXmlError.DuplicateAttribute"/>. With <see cref="Many"/> false a second match anywhere in the document is
/// refused with <see cref="BoundedXmlError.MatchedMoreThanOnce"/>; with <see cref="Many"/> true every match is taken, at most
/// <see cref="MaxItems"/>. A refusal can arrive after <see cref="OnValue"/> has already been given an earlier value, so
/// a caller must discard what it took when the read throws.
/// </para>
/// </remarks>
public sealed class XmlAttributeDivert
{
    /// <summary>Creates a divert.</summary>
    /// <param name="path">Where the attribute is.</param>
    /// <param name="onValue">Takes the decoded bytes and returns the text that replaces the value.</param>
    /// <param name="many"><see langword="false"/>: one match, and a second is refused. <see langword="true"/>: every match, at most <paramref name="maxItems"/>.</param>
    /// <param name="maxItems">With <paramref name="many"/>, how many matches are taken before one more is refused.</param>
    public XmlAttributeDivert(XmlAttributePath path, Func<Stream, CancellationToken, ValueTask<string>> onValue, bool many = false, int maxItems = 1)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(onValue);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxItems, 1);
        Path = path;
        OnValue = onValue;
        Many = many;
        MaxItems = many ? maxItems : 1;
    }

    /// <summary>Where the attribute is.</summary>
    public XmlAttributePath Path { get; }

    /// <summary>Takes the decoded bytes of the value and returns the text that replaces it. It may read the stream to its end, or not at all.</summary>
    public Func<Stream, CancellationToken, ValueTask<string>> OnValue { get; }

    /// <summary>Whether every match is taken (<see langword="true"/>) or one is and a second is refused (<see langword="false"/>).</summary>
    public bool Many { get; }

    /// <summary>The most matches taken when <see cref="Many"/> is set.</summary>
    public int MaxItems { get; }
}
