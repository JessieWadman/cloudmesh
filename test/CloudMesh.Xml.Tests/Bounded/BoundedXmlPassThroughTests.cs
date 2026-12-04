using System.Text;
using System.Xml;
using Xunit;

namespace CloudMesh.Xml.Tests.Bounded;

public class BoundedXmlOptionsTests
{
    [Fact]
    public void The_defaults_are_the_documented_ones()
    {
        var o = new BoundedXmlOptions();

        Assert.Equal(1 << 20, o.MaxNodeBytes);
        Assert.Null(o.MaxTextBytes);
        Assert.Equal(256, o.MaxNameBytes);
        Assert.Equal(1024, o.MaxAttributesPerElement);
        Assert.Equal(1024, o.MaxDepth);
        Assert.Null(o.MaxStartTagBytes);
        Assert.Equal(4 << 20, o.EffectiveMaxStartTagBytes);
        Assert.Same(BoundedXmlOptions.Default, BoundedXmlOptions.Default);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public void A_limit_out_of_range_is_refused(int value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => (new BoundedXmlOptions { MaxNodeBytes = value }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (new BoundedXmlOptions { MaxNameBytes = value }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (new BoundedXmlOptions { MaxAttributesPerElement = value }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (new BoundedXmlOptions { MaxDepth = value }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (new BoundedXmlOptions { MaxTextBytes = value }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (new BoundedXmlOptions { MaxStartTagBytes = value }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => BoundedXml.CreateReader(new MemoryStream(), null, new BoundedXmlOptions { MaxDepth = value }));
    }

    [Fact]
    public void The_options_are_a_record_so_one_limit_can_be_changed_with_a_copy()
    {
        var o = BoundedXmlOptions.Default with { MaxDepth = 5 };

        Assert.Equal(5, o.MaxDepth);
        Assert.Equal(1024, BoundedXmlOptions.Default.MaxDepth);
    }
}

/// <summary>What the front yields for a document that is within every limit: the document, and nothing else.</summary>
public class BoundedXmlPassThroughTests
{
    private const string Document =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!-- a comment -->\n<a x=\"1\" y='two &amp; &#x41;' xmlns:p=\"urn:p\">\n  <p:b>café \U0001F600 text &lt;&amp;&gt; </p:b>\n  <![CDATA[ <not> & markup ]]>\n  <?pi some data?>\n  <empty/><empty2 />\n  <deep><d1><d2>t</d2></d1></deep>\n</a>\n";

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(4093)]
    [InlineData(1 << 20)]
    public async Task A_document_inside_the_limits_passes_through_unchanged_whatever_the_size_of_the_reads(int chunk)
    {
        var bytes = Xb.Bytes(Document);

        Assert.Equal(Document, await Xb.FrontAsync(bytes, chunk));
        Assert.Equal(Document, Xb.FrontSync(bytes, chunk));
        Assert.Equal(Document, await Xb.FrontAsync(bytes, chunk, readSize: 1));
        Assert.Equal(Document, await Xb.FrontAsync(bytes, chunk, readSize: 2));
        Assert.Equal(Document, Xb.FrontSync(bytes, chunk, readSize: 1));
        Assert.Equal(Document, Xb.FrontSync(bytes, chunk, readSize: 2));
    }

    [Fact]
    public async Task Reads_that_really_are_asynchronous_give_the_same_text()
    {
        using var text = new BoundedXmlTextReader(new YieldingStream(Xb.Bytes(Document), 5));

        Assert.Equal(Document, await Xb.ReadAllAsync(text, 13));
    }

    [Fact]
    public async Task A_character_outside_the_basic_plane_survives_a_read_of_one_character_at_a_time()
    {
        var xml = "<a>\U0001F600\U0001F4A9</a>";

        Assert.Equal(xml, await Xb.FrontAsync(Xb.Bytes(xml), 1, readSize: 1));
        Assert.Equal(xml, Xb.FrontSync(Xb.Bytes(xml), 1, readSize: 1));
    }

    [Fact]
    public async Task An_xml_reader_behind_the_front_sees_what_it_would_see_without_it_and_the_settings_are_not_changed()
    {
        var settings = new XmlReaderSettings { Async = true, DtdProcessing = DtdProcessing.Parse, IgnoreComments = false };

        string bounded;
        using (var reader = BoundedXml.CreateReader(new TrickleStream(Xb.Bytes(Document), 9), settings))
            bounded = await Xb.NodesAsync(reader);

        Assert.Equal(await Xb.PlainNodesAsync(Document), bounded);
        Assert.Equal(DtdProcessing.Parse, settings.DtdProcessing);
    }

    [Fact]
    public async Task A_text_reader_input_is_read_too_and_closed_only_when_the_settings_say_so()
    {
        using (var reader = BoundedXml.CreateReader(new StringReader(Document), new XmlReaderSettings { Async = true }))
            Assert.Equal(await Xb.PlainNodesAsync(Document), await Xb.NodesAsync(reader));

        var kept = new MemoryStream(Xb.Bytes("<a/>"));
        using (var reader = BoundedXml.CreateReader(kept)) { while (reader.Read()) { } }
        Assert.True(kept.CanRead);

        var closed = new MemoryStream(Xb.Bytes("<a/>"));
        using (var reader = BoundedXml.CreateReader(closed, new XmlReaderSettings { CloseInput = true })) { while (reader.Read()) { } }
        Assert.False(closed.CanRead);
    }

    [Fact]
    public async Task Text_is_streamed_so_a_document_can_be_read_in_chunks_and_is_not_limited_by_default()
    {
        var base64 = Convert.ToBase64String(Enumerable.Range(0, 3_000_000).Select(i => (byte)i).ToArray());
        using var reader = BoundedXml.CreateReader(new TrickleStream(Xb.Bytes("<a><d>" + base64 + "</d></a>"), 4096), new XmlReaderSettings { Async = true });
        await reader.ReadAsync();
        await reader.ReadAsync();
        var buffer = new byte[4096];
        long total = 0;
        int read;
        while ((read = await reader.ReadElementContentAsBase64Async(buffer, 0, buffer.Length)) > 0) total += read;

        Assert.Equal(3_000_000, total);
    }

    [Fact]
    public async Task A_document_can_be_loaded_into_a_dom_through_the_front()
    {
        using var reader = BoundedXml.CreateReader(new TrickleStream(Xb.Bytes(Document), 17), new XmlReaderSettings { Async = true });
        var document = await System.Xml.Linq.XDocument.LoadAsync(reader, System.Xml.Linq.LoadOptions.None, CancellationToken.None);

        Assert.Equal("a", document.Root!.Name.LocalName);
        Assert.Equal("two & A", document.Root.Attribute("y")!.Value);
    }

    [Fact]
    public void A_dom_loaded_through_the_front_is_loaded_synchronously_too()
    {
        using var reader = BoundedXml.CreateReader(new TrickleStream(Xb.Bytes(Document), 17));
        var document = new XmlDocument { XmlResolver = null };
        document.Load(reader);

        Assert.Equal("a", document.DocumentElement!.LocalName);
    }

    [Fact]
    public void An_xslt_transform_reads_through_the_front()
    {
        const string Xsl = "<xsl:stylesheet version=\"1.0\" xmlns:xsl=\"http://www.w3.org/1999/XSL/Transform\"><xsl:output method=\"text\"/><xsl:template match=\"/a\"><xsl:value-of select=\"@x\"/></xsl:template></xsl:stylesheet>";
        var transform = new System.Xml.Xsl.XslCompiledTransform();
        using (var xsl = BoundedXml.CreateReader(new StringReader(Xsl)))
            transform.Load(xsl);

        using var input = BoundedXml.CreateReader(new TrickleStream(Xb.Bytes(Document), 33));
        var output = new StringWriter();
        transform.Transform(input, null, output);

        Assert.Equal("1", output.ToString());
    }

    [Fact]
    public void An_xpath_document_reads_through_the_front()
    {
        using var input = BoundedXml.CreateReader(new TrickleStream(Xb.Bytes(Document), 33));
        var xpath = new System.Xml.XPath.XPathDocument(input);

        Assert.Equal("t", xpath.CreateNavigator().SelectSingleNode("/a/deep/d1/d2")!.Value);
    }

    // ---- encodings ----

    [Fact]
    public async Task A_utf8_byte_order_mark_is_taken_off_and_does_not_change_what_is_found()
    {
        var bytes = Xb.Bytes("<a b=\"1\"/>", Xb.Utf8, preamble: false);
        var withMark = Xb.Bytes("<a b=\"1\"/>", new UTF8Encoding(true), preamble: true);

        Assert.Equal("<a b=\"1\"/>", await Xb.FrontAsync(withMark, 1));
        Assert.Equal("<a b=\"1\"/>", await Xb.FrontAsync(bytes, 1));
        Assert.Equal("<a b=\"1\"/>", await Xb.FrontAsync(withMark, 4096));
    }

    [Theory]
    [InlineData("utf-16le-bom", 1)]
    [InlineData("utf-16le-bom", 5)]
    [InlineData("utf-16le-bom", 4096)]
    [InlineData("utf-16be-bom", 1)]
    [InlineData("utf-16be-bom", 3)]
    [InlineData("utf-16le", 2)]
    [InlineData("utf-16be", 2)]
    [InlineData("utf-32le-bom", 3)]
    [InlineData("utf-32be-bom", 3)]
    [InlineData("utf-8-bom", 1)]
    public async Task The_encodings_with_and_without_a_byte_order_mark_are_read(string which, int chunk)
    {
        var xml = "<?xml version=\"1.0\"?><a note=\"café \U0001F600\"><b/>t</a>";
        var (encoding, mark) = which switch
        {
            "utf-16le-bom" => ((Encoding)new UnicodeEncoding(false, true), true),
            "utf-16be-bom" => (new UnicodeEncoding(true, true), true),
            "utf-16le" => (new UnicodeEncoding(false, false), false),
            "utf-16be" => (new UnicodeEncoding(true, false), false),
            "utf-32le-bom" => (new UTF32Encoding(false, true), true),
            "utf-32be-bom" => (new UTF32Encoding(true, true), true),
            _ => (new UTF8Encoding(true), true),
        };

        Assert.Equal(xml, await Xb.FrontAsync(Xb.Bytes(xml, encoding, mark), chunk));
        Assert.Equal(xml, Xb.FrontSync(Xb.Bytes(xml, encoding, mark), chunk));
    }

    [Fact]
    public async Task A_declared_iso_8859_1_or_windows_1252_encoding_is_honoured()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var latin = "<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><a note=\"café\"><b>åäö</b></a>";
        var cp1252 = "<?xml version=\"1.0\" encoding=\"windows-1252\"?><a note=\"€ 5\"/>";

        Assert.Equal(latin, await Xb.FrontAsync(Xb.Bytes(latin, Encoding.Latin1), 1));
        Assert.Equal(latin, await Xb.FrontAsync(Xb.Bytes(latin, Encoding.Latin1), 4096));
        Assert.Equal(cp1252, await Xb.FrontAsync(Xb.Bytes(cp1252, Encoding.GetEncoding(1252)), 3));

        using var reader = BoundedXml.CreateReader(new TrickleStream(Xb.Bytes(latin, Encoding.Latin1), 7), new XmlReaderSettings { Async = true });
        await reader.ReadAsync();
        await reader.ReadAsync();
        Assert.Equal("café", reader.GetAttribute("note"));
    }

    [Fact]
    public async Task A_transcoded_document_is_larger_than_its_source_and_still_fits_the_input_buffer()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        // 200 KB of euro signs: one byte of windows-1252 is three of UTF-8.
        var xml = "<?xml version=\"1.0\" encoding=\"windows-1252\"?><a>" + new string('€', 200_000) + "</a>";

        Assert.Equal(xml, await Xb.FrontAsync(Xb.Bytes(xml, Encoding.GetEncoding(1252)), 100_000));
    }

    [Fact]
    public async Task An_unknown_encoding_is_refused_and_its_name_is_not_echoed()
    {
        var declared = "x-no-such-encoding-SECRET\r\nFAKE LOG LINE";

        var refused = await Xb.RefusedAsync("<?xml version=\"1.0\" encoding=\"" + declared + "\"?><a/>");

        Assert.Equal(BoundedXmlError.UnsupportedEncoding, refused.Error);
        Assert.DoesNotContain("SECRET", refused.Message);
        Assert.DoesNotContain("\n", refused.Message);
        Assert.IsAssignableFrom<XmlException>(refused);
    }

    [Fact]
    public async Task A_declaration_of_a_wide_encoding_in_single_byte_text_is_read_as_utf8_and_a_lookalike_declaration_is_no_declaration()
    {
        var wide = "<?xml version=\"1.0\" encoding=\"UTF-16\"?><a note=\"café\"/>";
        var lookalike = "<?xml-stylesheet href=\"s.xsl\" encoding=\"latin1\"?><a note=\"café\"/>";

        Assert.Equal(wide, await Xb.FrontAsync(Xb.Bytes(wide), 1));
        Assert.Equal(lookalike, await Xb.FrontAsync(Xb.Bytes(lookalike), 1));
    }

    [Fact]
    public async Task Bytes_that_are_not_valid_utf8_decode_to_replacement_characters_and_cannot_hide_markup()
    {
        // 0xC0 0xBC is an overlong "<": a decoder that took it for one would see a tag where the front sees none.
        byte[] bytes = [.. "<a b=\""u8, 0xC0, 0xBC, .. "x\" c=\"1\"/>"u8];

        var text = await Xb.FrontAsync(bytes, 1);

        Assert.Equal("<a b=\"��x\" c=\"1\"/>", text);
        using var reader = BoundedXml.CreateReader(new MemoryStream(bytes), new XmlReaderSettings { Async = true });
        await reader.ReadAsync();
        Assert.Equal(2, reader.AttributeCount);
    }

    [Fact]
    public async Task A_string_input_with_a_byte_order_mark_character_is_read_without_it()
    {
        using var text = new BoundedXmlTextReader(new StringReader("\uFEFF<a>\U0001F600</a>"));

        Assert.Equal("<a>\U0001F600</a>", await Xb.ReadAllAsync(text, 1));
    }

    [Fact]
    public async Task The_encoding_that_was_detected_is_reported()
    {
        using var text = new BoundedXmlTextReader(new MemoryStream(Xb.Bytes("<a/>", new UnicodeEncoding(false, true), true)));
        Assert.Null(text.DetectedEncoding);
        await Xb.ReadAllAsync(text);

        Assert.Equal(1200, text.DetectedEncoding!.CodePage);
    }

    [Fact]
    public async Task A_byte_order_mark_that_is_not_at_the_start_is_text_and_is_not_dropped()
    {
        // Utf8XmlReader drops three bytes that look like a mark at the start of a block at depth 0: later in the document they are text.
        var xml = "<a/>\uFEFF<b/>";

        Assert.Equal(xml, await Xb.FrontAsync(Xb.Bytes(xml), 1));
        Assert.Equal(xml, await Xb.FrontAsync(Xb.Bytes(xml), 4096));
    }

    [Fact]
    public async Task An_empty_input_is_an_empty_text_and_a_one_byte_input_does_not_hang()
    {
        Assert.Equal("", await Xb.FrontAsync([], 1));
        Assert.Equal("a", await Xb.FrontAsync("a"u8.ToArray(), 1));
        Assert.Equal("", Xb.FrontSync([], 1));
    }

    [Fact]
    public async Task Reading_after_the_end_keeps_returning_zero_and_a_disposed_reader_refuses()
    {
        var text = new BoundedXmlTextReader(new MemoryStream(Xb.Bytes("<a/>")));
        await Xb.ReadAllAsync(text);

        Assert.Equal(0, await text.ReadAsync(new char[8], 0, 8));
        Assert.Equal(0, text.Read(new char[8], 0, 8));
        text.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await text.ReadAsync(new char[8], 0, 8));
    }

    [Fact]
    public async Task A_cancelled_token_stops_the_read()
    {
        using var cts = new CancellationTokenSource();
        using var text = new BoundedXmlTextReader(new MemoryStream(Xb.Bytes("<a/>")), cancellationToken: cts.Token);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await text.ReadAsync(new char[8], 0, 8));
        Assert.Throws<OperationCanceledException>(() => text.Read(new char[8], 0, 8));
    }

    [Fact]
    public void Peek_is_not_supported_and_single_characters_are_read()
    {
        using var text = new BoundedXmlTextReader(new MemoryStream(Xb.Bytes("<a/>")));

        Assert.Throws<NotSupportedException>(() => text.Peek());
        Assert.Equal('<', text.Read());
        Assert.Equal('a', text.Read());
    }
}
