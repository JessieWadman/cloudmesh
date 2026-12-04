# CloudMesh.Xml

A fast, low-allocation, forward-only **XML tokenizer and transcoding toolkit** for .NET — parse UTF-8 XML directly
from spans with `Utf8XmlReader`, auto-detect character encodings with `XmlEncodingDetector`, and stream legacy
code pages with `EncodedXmlReader` and `CodePageTransformer`.

Similar to `System.Text.Json.Utf8JsonReader`, `Utf8XmlReader` is a high-performance, non-allocating `ref struct`
tokenizer that operates directly on UTF-8 byte spans without building a DOM tree. For documents using non-UTF-8
encodings (such as UTF-16, ISO-8859-1, Windows-1252, or EBCDIC), `XmlEncodingDetector` inspects BOMs and XML
declarations to identify the charset, while `EncodedXmlReader` and `CodePageTransformer` transcode the stream on
the fly into pooled buffers.

- **Targets:** .NET 8, 9, 10, 11 — **License:** MIT
- **Allocation-free UTF-8 tokenizer:** `Utf8XmlReader` parses directly from `ReadOnlySpan<byte>` with zero heap allocations.
- **Automatic encoding detection & transcoding:** Parse arbitrary XML encodings seamlessly via `EncodedXmlReader`.
- **Bounded front for untrusted XML:** `BoundedXml.CreateReader` puts caps on every node, refuses DTDs, and can stream one base64 attribute out of a document, in front of any `XmlReader`.

---

## Install

```bash
dotnet add package CloudMesh.Xml
```

## Quick start

### Tokenizing UTF-8 XML with `Utf8XmlReader`

`Utf8XmlReader` reads XML tokens sequentially from a UTF-8 byte span:

```csharp
using System.Text;
using CloudMesh.Xml;

ReadOnlySpan<byte> xml = """
    <catalog>
        <book id="1" in-stock="true">
            <title>Designing Data-Intensive Applications</title>
        </book>
    </catalog>
    """u8;

var reader = new Utf8XmlReader(xml);

while (reader.Read())
{
    switch (reader.TokenType)
    {
        case Utf8XmlTokenType.StartElement:
            Console.WriteLine($"Element: {Encoding.UTF8.GetString(reader.NameSpan)} (Depth: {reader.Depth})");

            // Look up an attribute by name without allocating:
            if (reader.TryGetAttribute("id"u8, out var idSpan))
            {
                Console.WriteLine($"  Attribute id={Encoding.UTF8.GetString(idSpan)}");
            }
            break;

        case Utf8XmlTokenType.Text:
            Console.WriteLine($"Text: {Encoding.UTF8.GetString(reader.ValueSpan)}");
            break;

        case Utf8XmlTokenType.EndElement:
            Console.WriteLine($"End: {Encoding.UTF8.GetString(reader.NameSpan)}");
            break;
    }
}
```

### Iterating all attributes

Iterate through element attributes sequentially without allocations:

```csharp
if (reader.TokenType == Utf8XmlTokenType.StartElement)
{
    int position = 0;
    while (reader.TryReadNextAttribute(ref position, out var name, out var value))
    {
        Console.WriteLine($"  {Encoding.UTF8.GetString(name)} = {Encoding.UTF8.GetString(value)}");
    }
}
```

---

## Handling Multi-Encoding XML

### `EncodedXmlReader`

When reading XML with an unknown or non-UTF-8 character encoding, use `EncodedXmlReader`. It inspects the input
with `XmlEncodingDetector`, transcodes non-UTF-8 payloads to UTF-8 using pooled buffers, and exposes the exact
same tokenizing API as `Utf8XmlReader`:

```csharp
using System.Text;
using CloudMesh.Xml;

// Accepts ReadOnlySpan<byte>, ReadOnlyMemory<byte>, or ReadOnlySequence<byte>
using var reader = new EncodedXmlReader(rawXmlBytes);

Console.WriteLine($"Detected Encoding: {reader.DetectedEncoding.WebName}");

while (reader.Read())
{
    if (reader.TokenType == Utf8XmlTokenType.StartElement)
    {
        // Spans are always presented as UTF-8
        Console.WriteLine($"Tag: {Encoding.UTF8.GetString(reader.NameSpan)}");
    }
}
```

### `XmlEncodingDetector`

`XmlEncodingDetector` can also be used as a standalone static utility to detect the encoding of XML payloads
from `ReadOnlySpan<byte>`, `ReadOnlyMemory<byte>`, or `ReadOnlySequence<byte>`:

```csharp
using System.Text;
using CloudMesh.Xml;

Encoding encoding = XmlEncodingDetector.Detect(rawXmlBytes);
Console.WriteLine($"Encoding: {encoding.WebName}");
```

Detection evaluates:
1. **Byte Order Marks (BOM):** UTF-8, UTF-16 (BE/LE), UTF-32 (BE/LE).
2. **Multi-byte XML signatures:** UTF-16, UTF-32, and EBCDIC byte signatures without BOM.
3. **XML declarations:** `<?xml ... encoding="..."?>` headers in ASCII, UTF-8, ISO-8859, Windows-125*, UTF-16, and EBCDIC encodings.
4. **W3C Fallback:** Defaults to UTF-8 when no declaration or signature is present.

### `CodePageTransformer`

`CodePageTransformer` (in `CloudMesh.Xml.CodePages`) provides high-performance, streaming character transcoding
between any two `Encoding` instances, renting intermediate character buffers from `ArrayPool<char>` and writing
directly into any `IBufferWriter<byte>`:

```csharp
using System.Buffers;
using System.Text;
using CloudMesh.Xml.CodePages;

var sourceEncoding = Encoding.GetEncoding("windows-1252");
var destinationEncoding = Encoding.UTF8;

using var transformer = new CodePageTransformer(sourceEncoding, destinationEncoding);
var writer = new ArrayBufferWriter<byte>();

// Transcode legacy bytes to UTF-8
transformer.Transform(legacyBytes, writer, flush: true);

ReadOnlySpan<byte> utf8Bytes = writer.WrittenSpan;
```

---

## Reading untrusted XML: the bounded front

`System.Xml.XmlReader` holds a comment, a CDATA section, a processing instruction, an attribute name or value, and all
the attributes of a start tag **in full**, and nothing in `XmlReaderSettings` bounds one node: a 16 MiB comment costs it
about 100 MB, per document. The bounded front sits in front of any `XmlReader` (and so `XDocument`, `XmlDocument`,
`XPathDocument`, `XslCompiledTransform`) and refuses an oversized node *before* the parser has held it.

```csharp
using CloudMesh.Xml;

// An ordinary XmlReader. Limits are per node; the defaults are a megabyte, 256-byte names, 1024 attributes, 1024 levels.
using var reader = BoundedXml.CreateReader(stream, new XmlReaderSettings { Async = true });

var options = new BoundedXmlOptions { MaxNodeBytes = 64 * 1024, MaxTextBytes = 1 << 20 };
using var strict = BoundedXml.CreateReader(stream, settings, options);

try { while (await reader.ReadAsync()) { /* ... */ } }
catch (BoundedXmlException ex)   // an XmlException; ex.Error says what, ex.Limit names the option. No values from the document.
{
    Console.WriteLine($"{ex.Error}: {ex.Message}");
}
```

How it is built: the front reads the bytes (a byte order mark or the encoding the XML declaration names is honoured, via
`XmlEncodingDetector`; non-UTF-8 input is transcoded in chunks by `CodePageTransformer`, the pieces `EncodedXmlReader`
is made of), and follows the markup with `Utf8XmlReader` over a pooled buffer, in non-final blocks. A comment, CDATA
section, processing instruction or end tag that has not ended is kept and read again when more arrives, and one that is
still unfinished at its limit is refused, so the buffer never holds more than `MaxNodeBytes` plus 32 KiB. A start tag is read by a
resumable reader of its own (a value can be larger than any buffer), with the same grammar and stricter. The parser is then
given characters through `BoundedXmlTextReader`, a `TextReader`, so the declared encoding is not applied a second time.

### What is limited

| Option | Default | Limits |
|---|---|---|
| `MaxNodeBytes` | 1 MiB | a comment, CDATA section, processing instruction, or one attribute value |
| `MaxNameBytes` | 256 | an element or attribute name (prefix included), and an end tag |
| `MaxAttributesPerElement` | 1024 | attributes of one start tag |
| `MaxDepth` | 1024 | nesting of elements |
| `MaxStartTagBytes` | 4 x `MaxNodeBytes` | the whole start tag (the parser holds its attributes together) |
| `MaxTextBytes` | none | a run of text between markup |

Sizes are UTF-8 bytes of the transcoded document. A DTD is always refused (`BoundedXmlError.DtdNotAllowed`), whatever the
reader settings say. **Text is streamed, never held**, so `ReadElementContentAsBase64` and `ReadValueChunk` stay incremental and a
64 MiB text node costs what a 1 MiB one does; set `MaxTextBytes` for a consumer that materialises text (DOM, XPath, `ReadString`).

### What it guarantees, and what it does not

For the options given, the `XmlReader` behind the front is never given:

- a comment, CDATA section, processing instruction or attribute value larger than `MaxNodeBytes`, **not even part of one** (each is held in the
  front until its end is seen, which is why the front holds at most `MaxNodeBytes` plus 32 KiB);
- more than `MaxStartTagBytes` of a start tag (a tag is handed on as it is read, one value at a time, and counted as it goes, so the parser can hold at most
  that much of an oversized tag before the read that would pass it throws);
- a name, attribute list or nesting past its limit, or a DTD;
- a start tag, comment, CDATA section, processing instruction or end tag that the front could not frame (it is refused, never guessed):
  the front and the parser agree on where every token ends, which the tests check against `System.Xml` on a corpus of hostile documents
  and on tens of thousands of mutated ones.

It does not validate names, character data, entity references, namespaces or matching end tags (the parser still does), and it does not
shrink the parser's own memory beyond the limits: a DOM still holds the document, so bound the size of the input where that matters.
A refusal comes from the `Read` that reaches it, after everything before it has been delivered. Instances are not thread safe.

### Taking a document out of an attribute

An `XmlReader` cannot stream an attribute value (FHIR XML puts a whole attachment in `<data value="...base64..."/>`). A divert takes the
base64 value of **one** attribute out on the way, decodes it in pooled chunks into a sink you provide, and shows the parser a replacement:

```csharp
var path = XmlAttributePath.Parse("/DocumentReference/content/attachment/data/@value");
var divert = new XmlAttributeDivert(path, async (decoded, ct) =>
{
    var handle = await store.SaveAsync(decoded, ct);   // `decoded` is a Stream of the decoded bytes
    return handle;                                       // what the parser sees as the attribute value
});

using var reader = BoundedXml.CreateDivertingReader(stream, divert, out var text, new XmlReaderSettings { Async = true });
while (await reader.ReadAsync()) { /* the data attribute reads as the handle */ }
Console.WriteLine(text.Count);   // how many values were taken
```

The attribute is found by element path plus attribute **local name**, prefix-insensitive (`fhir:data` is `data`, `x:value` is `value`); a `*` step matches any
element, and `xmlns` declarations are never the attribute. Whitespace in the value is skipped and numeric references (`&#xA;`, `&#43;`) are understood; a
named entity is refused, as is anything that is not base64 (`BoundedXmlError.InvalidBase64`, `EntityInValue`). An element that carries the attribute twice under
different prefixes is refused (`DuplicateAttribute`), a single-match divert (`many: false`, the default) refuses a second match in the document (`MatchedMoreThanOnce`), and
`many: true` takes at most `maxItems`. The diverted value is not held to `MaxNodeBytes` (it is streamed, memory is a few pooled buffers whatever its size); the sink must
discard what it took if the read later throws. A diverted value needs the asynchronous read (`XmlReaderSettings.Async`).

### `BoundedXmlTextReader`

`BoundedXmlTextReader` is the front itself: a `TextReader` over a `Stream` (or a `TextReader`) that yields only what it has checked, for anything that reads a `TextReader`.
Dispose it to return the pooled buffers. Reads that the source answers synchronously complete synchronously and allocate nothing.

---

## Token Types

`Utf8XmlReader` and `EncodedXmlReader` classify XML nodes into `Utf8XmlTokenType`:

| Token Type | Description |
|---|---|
| `StartElement` | Opening tag (e.g. `<book>`, `<item />`). `IsEmptyElement` is `true` for self-closing tags. |
| `EndElement` | Closing tag (e.g. `</book>`). |
| `Text` | Inner character data between elements. |
| `CData` | CDATA section content (`<![CDATA[...]]>`). |
| `Comment` | XML comment content (`<!-- ... -->`). |
| `ProcessingInstruction` | Processing instruction content (`<?...?>`). |
| `DocType` | Document type declaration (`<!DOCTYPE ...>`). |
| `None` | Uninitialized reader or end of document. |

---

## Use cases

- **High-throughput XML parsing** where `XmlDocument`, `XDocument`, or `System.Xml.XmlReader` allocations cause GC pressure.
- **Streaming XML ingest pipelines** over network streams, `PipeReader`, or `ReadOnlySequence<byte>` chunks.
- **Ingesting legacy feeds** with diverse or unknown encodings (e.g., Windows-1252, ISO-8859-1, UTF-16, EBCDIC) without manual transcoding boilerplate.
- **Zero-allocation attribute extraction** and filtering on hot ingestion paths.

## Gotchas

- **Tokenizer, not a DOM:** `Utf8XmlReader` is a forward-only tokenizer. It does not construct an object tree, validate DTDs/schemas, or expand XML entities.
- **Attribute values are raw:** Values returned from `TryGetAttribute` and `TryReadNextAttribute` contain raw character slices as they appear in the source (e.g., entity references like `&amp;` remain unescaped).
- **Span lifetime:** Spans returned by `NameSpan`, `ValueSpan`, and `RawTokenSpan` point directly into the underlying buffer; they are only valid while the source buffer remains unchanged.
- **Dispose `EncodedXmlReader` and `CodePageTransformer`:** When processing non-UTF-8 data, `EncodedXmlReader` and `CodePageTransformer` rent memory from `ArrayPool`; always dispose them (e.g., via `using`) to return rented buffers.

---

MIT © Jessie Wadman. Part of [CloudMesh](https://github.com/JessieWadman/cloudmesh).
