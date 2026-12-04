using System.Text;
using System.Xml;
using Xunit;

namespace CloudMesh.Xml.Tests.Bounded;

public class XmlAttributePathTests
{
    [Fact]
    public void A_path_takes_names_and_a_last_attribute_step()
    {
        Assert.True(XmlAttributePath.TryParse("/a/b/@value", out var path, out _));
        Assert.Equal(["a", "b"], path!.Names);
        Assert.Equal("value", path.Attribute);
        Assert.Equal("/a/b/@value", path.ToString());

        Assert.True(XmlAttributePath.TryParse("/a/ns:b/*/@x:value", out var prefixed, out _));
        Assert.Equal(["a", "b", "*"], prefixed!.Names);
        Assert.Equal("value", prefixed.Attribute);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a/b/@c")]
    [InlineData("/@b")]
    [InlineData("/a")]
    [InlineData("/a/b")]
    [InlineData("/a/@")]
    [InlineData("/a/@*")]
    [InlineData("/a/b[1]/@c")]
    [InlineData("/a/@b/c")]
    [InlineData("//b/@c")]
    [InlineData("/a//@c")]
    [InlineData("/a b/@c")]
    [InlineData("/a/@b c")]
    public void A_path_that_is_not_names_and_an_attribute_is_refused(string path)
    {
        Assert.False(XmlAttributePath.TryParse(path, out var result, out var error));
        Assert.Null(result);
        Assert.False(string.IsNullOrEmpty(error));
        Assert.Throws<ArgumentException>(() => XmlAttributePath.Parse(path));
    }

    [Fact]
    public void A_path_name_longer_than_256_bytes_says_so()
    {
        Assert.False(XmlAttributePath.TryParse("/Binary/" + new string('d', 300) + "/@value", out _, out var element));
        Assert.False(XmlAttributePath.TryParse("/Binary/data/@" + new string('v', 300), out _, out var attribute));
        Assert.True(XmlAttributePath.TryParse("/Binary/" + new string('d', 256) + "/@value", out _, out _));

        Assert.Contains("256", element);
        Assert.Contains("256", attribute);
    }

    [Fact]
    public void A_divert_needs_a_path_and_a_sink_and_a_positive_maximum()
    {
        var path = XmlAttributePath.Parse("/a/@b");

        Assert.Throws<ArgumentNullException>(() => new XmlAttributeDivert(null!, (_, _) => ValueTask.FromResult("")));
        Assert.Throws<ArgumentNullException>(() => new XmlAttributeDivert(path, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlAttributeDivert(path, (_, _) => ValueTask.FromResult(""), true, 0));
        Assert.Equal(1, new XmlAttributeDivert(path, (_, _) => ValueTask.FromResult(""), false, 99).MaxItems);
    }
}

public class XmlAttributeDivertTests
{
    private static readonly string PdfB64 = Xb.B64(Xb.Pdf);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(11)]
    [InlineData(4096)]
    public async Task A_fhir_binary_data_attribute_is_decoded_while_it_streams_and_replaced_by_the_handle(int chunk)
    {
        var xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Binary xmlns=\"http://hl7.org/fhir\"><id value=\"b1\"/><contentType value=\"application/pdf\"/><data value=\"" + PdfB64 + "\"/></Binary>";

        var (output, sink, count) = await Xb.DivertAsync(xml, "/Binary/data/@value", chunk: chunk);

        Assert.Equal(1, count);
        Assert.Equal(Xb.Pdf, sink.Bytes);
        Assert.Equal("<?xml version=\"1.0\" encoding=\"UTF-8\"?><Binary xmlns=\"http://hl7.org/fhir\"><id value=\"b1\"/><contentType value=\"application/pdf\"/><data value=\"h\"/></Binary>", output);
    }

    [Fact]
    public async Task An_attribute_deep_in_a_document_is_found_and_the_rest_is_kept()
    {
        var xml = "<DocumentReference xmlns=\"http://hl7.org/fhir\"><status value=\"current\"/><content><attachment><contentType value=\"application/pdf\"/><data value=\"" + PdfB64 + "\"/><title value=\"Report\"/></attachment></content></DocumentReference>";

        var (output, sink, count) = await Xb.DivertAsync(xml, "/DocumentReference/content/attachment/data/@value");

        Assert.Equal(1, count);
        Assert.Equal(Xb.Pdf, sink.Bytes);
        Assert.Equal("<DocumentReference xmlns=\"http://hl7.org/fhir\"><status value=\"current\"/><content><attachment><contentType value=\"application/pdf\"/><data value=\"h\"/><title value=\"Report\"/></attachment></content></DocumentReference>", output);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(13)]
    public async Task With_many_every_match_is_taken_in_message_order(int chunk)
    {
        var xml = "<DocumentReference><content><attachment><data value=\"" + Xb.B64([1, 2]) + "\"/><title value=\"a\"/></attachment></content><content><attachment><data value=\"" + Xb.B64([3]) + "\"/></attachment></content></DocumentReference>";
        var sink = new CapturingSink("h");
        var calls = 0;
        var divert = Xb.Divert("/DocumentReference/content/attachment/data/@value", async (s, ct) => { var handle = await sink.TakeAsync(s, ct); return handle + ++calls; }, many: true);
        using var text = new BoundedXmlTextReader(new TrickleStream(Xb.Bytes(xml), chunk), null, divert);

        var output = await Xb.ReadAllAsync(text);

        Assert.Equal(2, text.Count);
        Assert.Equal([1, 2], sink.Documents[0]);
        Assert.Equal([3], sink.Documents[1]);
        Assert.Equal("<DocumentReference><content><attachment><data value=\"h1\"/><title value=\"a\"/></attachment></content><content><attachment><data value=\"h2\"/></attachment></content></DocumentReference>", output);
    }

    [Fact]
    public async Task Without_many_a_second_match_is_refused_and_with_many_one_more_than_the_maximum_is_refused()
    {
        var xml = "<R><c><d value=\"" + Xb.B64([1]) + "\"/></c><c><d value=\"" + Xb.B64([2]) + "\"/></c></R>";
        var handleAsText = "<R><c><d value=\"QUJD\"/></c><c><d value='{\"upload\":\"0b6e9cbb-2ddc-4b3c-9d4d-3f6bd1f3a001\"}'/></c></R>";

        // The second would reach the record as literal text (base64, or a handle the source wrote itself): the message is ambiguous, not "the first one".
        foreach (var chunk in new[] { 1, 4096 })
        {
            var sink = new CapturingSink();
            Assert.Equal(BoundedXmlError.MatchedMoreThanOnce, (await Xb.RefusedAsync(xml, chunk: chunk, divert: Xb.Divert("/R/c/d/@value", sink.TakeAsync))).Error);
            Assert.Equal(BoundedXmlError.MatchedMoreThanOnce, (await Xb.RefusedAsync(handleAsText, chunk: chunk, divert: Xb.Divert("/R/c/d/@value", new CapturingSink().TakeAsync))).Error);
            var many = await Xb.RefusedAsync(xml, chunk: chunk, divert: Xb.Divert("/R/c/d/@value", new CapturingSink().TakeAsync, many: true, max: 1));
            Assert.Equal(BoundedXmlError.TooManyMatches, many.Error);
            Assert.Contains("more than 1", many.Message);
        }
    }

    [Fact]
    public async Task A_path_that_matches_nothing_copies_the_message_and_never_calls_the_sink()
    {
        var xml = "<Binary><contentType value=\"" + Xb.B64([1, 2, 3]) + "\"/><data>" + Xb.B64([4]) + "</data></Binary>";

        var (output, sink, count) = await Xb.DivertAsync(xml, "/Binary/data/@value");
        var (_, other, otherCount) = await Xb.DivertAsync(xml, "/Binary/nothing/@value");
        var (_, wrong, wrongCount) = await Xb.DivertAsync(xml, "/Binary/contentType/@nope");
        var (_, shallow, shallowCount) = await Xb.DivertAsync(xml, "/contentType/@value");

        Assert.Equal([0, 0, 0, 0], new[] { count, otherCount, wrongCount, shallowCount });
        Assert.Equal([0, 0, 0, 0], new[] { sink.Calls, other.Calls, wrong.Calls, shallow.Calls });
        Assert.Equal(xml, output);
    }

    [Fact]
    public async Task A_wildcard_step_matches_any_element_and_a_prefix_is_ignored_on_both_sides()
    {
        var xml = "<Binary xmlns:f=\"urn:f\"><f:data x:value=\"QUJD\" xmlns:x=\"urn:x\"/></Binary>";

        var (output, sink, count) = await Xb.DivertAsync(xml, "/Binary/*/@value");
        var (_, prefixedPath, prefixedCount) = await Xb.DivertAsync(xml, "/Binary/q:data/@y:value");

        Assert.Equal(1, count);
        Assert.Equal("ABC"u8.ToArray(), sink.Bytes);
        Assert.Equal("<Binary xmlns:f=\"urn:f\"><f:data x:value=\"h\" xmlns:x=\"urn:x\"/></Binary>", output);
        Assert.Equal(1, prefixedCount);
        Assert.Equal("ABC"u8.ToArray(), prefixedPath.Bytes);
    }

    [Fact]
    public async Task Markup_that_only_looks_like_the_element_is_not_taken_for_it()
    {
        var xml = "<Binary><!-- <data value=\"QUJD\"/> --><?pi <data value=\"QUJD\"/> ?><x><![CDATA[<data value=\"QUJD\"/>]]></x><other title=\"a > b / data value='QUJD'\" ><data value=\"x\"/></other><data note=\"n>m\" other='1' value='" + PdfB64 + "' tail=\"t\"/></Binary>";
        var counted = new CapturingSink("h");

        // "/Binary/data": the <data> inside <other> is on another path; the comment, PI, CDATA and quoted text are not elements.
        var (output, sink, count) = await Xb.DivertAsync(xml, "/Binary/data/@value", chunk: 3);

        Assert.Equal(1, count);
        Assert.Equal(Xb.Pdf, sink.Bytes);
        Assert.Equal("<Binary><!-- <data value=\"QUJD\"/> --><?pi <data value=\"QUJD\"/> ?><x><![CDATA[<data value=\"QUJD\"/>]]></x><other title=\"a > b / data value='QUJD'\" ><data value=\"x\"/></other><data note=\"n>m\" other='1' value='h' tail=\"t\"/></Binary>", output);
        _ = counted;
    }

    [Theory]
    [InlineData("not base64 at all!")]
    [InlineData("QUJD*EFG")]
    [InlineData("QUJ=QUJD")]
    [InlineData("QUJD=QUJD")]
    [InlineData("QQ==QQ==")]
    [InlineData("Q===")]
    [InlineData("=QUJ")]
    [InlineData("QUJDQQ")]
    [InlineData("QUJDQ")]
    [InlineData("QU\"JD")]
    [InlineData("QUJ&#x3C;JD")]
    [InlineData("QU&#xe9;JD")]
    [InlineData("QU&#0;JD")]
    public async Task An_attribute_that_is_not_base64_fails_the_message(string value)
    {
        var quote = value.Contains('"') ? '\'' : '"';
        var xml = "<Binary><data value=" + quote + value + quote + "/></Binary>";

        foreach (var chunk in new[] { 1, 4096 })
        {
            var refused = await Xb.RefusedAsync(xml, chunk: chunk, divert: Xb.Divert("/Binary/data/@value", new DiscardingSink().TakeAsync));
            Assert.Equal(BoundedXmlError.InvalidBase64, refused.Error);
        }
    }

    [Fact]
    public async Task Base64_that_is_padded_correctly_with_whitespace_anywhere_is_accepted()
    {
        var (_, sink, count) = await Xb.DivertAsync("<a><d value=\"  Q U\tJ\nD\r\n RA==  \"/></a>", "/a/d/@value", chunk: 1);

        Assert.Equal(1, count);
        Assert.Equal("ABCD"u8.ToArray(), sink.Bytes);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public async Task Numeric_character_references_in_the_value_are_understood_and_a_named_entity_is_refused(int chunk)
    {
        // base64 of 0xFB 0xEF 0xBE ("++++") and of "ABC" ("QUJD"), with line breaks written as references, a plus as &#43; and a slash as &#x2F;
        var xml = "<Binary><data value=\"&#xA;QUJD&#13;&#10;&#32;&#9;&#43;&#x2B;&#43;+&#x2F;w==\"/></Binary>";

        var (output, sink, count) = await Xb.DivertAsync(xml, "/Binary/data/@value", chunk: chunk);

        Assert.Equal(1, count);
        Assert.Equal(new byte[] { 0x41, 0x42, 0x43, 0xFB, 0xEF, 0xBE, 0xFF }, sink.Bytes);
        Assert.Equal("<Binary><data value=\"h\"/></Binary>", output);
        foreach (var named in new[] { "&amp;", "&lt;", "&quot;", "&unknown;", "&#;", "&#x;", "&#xZZ;", "&#1234567;", "&;", "&#X41;" })
        {
            var refused = await Xb.RefusedAsync("<Binary><data value=\"QU" + named + "JD\"/></Binary>", chunk: chunk, divert: Xb.Divert("/Binary/data/@value", new DiscardingSink().TakeAsync));
            Assert.Equal(BoundedXmlError.EntityInValue, refused.Error);
        }
    }

    [Theory]
    [InlineData("QUJD&#x4\"/></a>")]
    [InlineData("QUJD&#x4")]
    [InlineData("QUJD&")]
    [InlineData("QUJD&#")]
    [InlineData("QUJD&#1234567;\"/></a>")]
    [InlineData("QUJD&#;\"/></a>")]
    [InlineData("QUJD&#x;\"/></a>")]
    public async Task A_value_that_ends_inside_a_reference_or_has_a_malformed_one_fails_the_message(string tail)
    {
        var refused = await Xb.RefusedAsync("<a><d value=\"" + tail, chunk: 1, divert: Xb.Divert("/a/d/@value", new DiscardingSink().TakeAsync));

        Assert.True(refused.Error is BoundedXmlError.EntityInValue or BoundedXmlError.Malformed, refused.Error.ToString());
    }

    [Fact]
    public async Task An_attribute_that_is_never_closed_fails_the_message()
    {
        foreach (var xml in new[] { "<Binary><data value=\"QUJD", "<Binary><data value=\"QUJD\"", "<Binary><data value=\"" })
        {
            var refused = await Xb.RefusedAsync(xml, chunk: 1, divert: Xb.Divert("/Binary/data/@value", new DiscardingSink().TakeAsync));
            Assert.True(refused.Error is BoundedXmlError.Malformed, xml);
        }
    }

    [Fact]
    public async Task The_replacement_is_put_in_the_attribute_escaped_so_that_it_reads_back_as_the_same_text()
    {
        var handle = "{\"upload\":\"0b6e9cbb-2ddc-4b3c-9d4d-3f6bd1f3a001\"}";
        var (output, _, _) = await Xb.DivertAsync("<Binary><data value=\"QUJD\"/></Binary>", "/Binary/data/@value", handle);
        var (odd, _, _) = await Xb.DivertAsync("<Binary><data value='QUJD'/></Binary>", "/Binary/data/@value", "a<&\"'>\t\r\n");
        var (empty, _, _) = await Xb.DivertAsync("<Binary><data value=\"QUJD\"/></Binary>", "/Binary/data/@value", "");

        Assert.Equal("<Binary><data value=\"{&quot;upload&quot;:&quot;0b6e9cbb-2ddc-4b3c-9d4d-3f6bd1f3a001&quot;}\"/></Binary>", output);
        Assert.Equal(handle, System.Xml.Linq.XDocument.Parse(output).Root!.Element("data")!.Attribute("value")!.Value);
        Assert.Equal("a<&\"'>\t\r\n", System.Xml.Linq.XDocument.Parse(odd).Root!.Element("data")!.Attribute("value")!.Value);
        Assert.Equal("<Binary><data value=\"\"/></Binary>", empty);
    }

    [Fact]
    public async Task A_sink_that_returns_null_replaces_the_value_with_nothing_and_one_that_reads_nothing_still_has_the_value_checked()
    {
        using (var text = new BoundedXmlTextReader(new MemoryStream(Xb.Bytes("<a><d value=\"QUJD\"/></a>")), null, Xb.Divert("/a/d/@value", (_, _) => ValueTask.FromResult<string>(null!))))
            Assert.Equal("<a><d value=\"\"/></a>", await Xb.ReadAllAsync(text));

        var ignoring = Xb.Divert("/a/d/@value", (_, _) => ValueTask.FromResult("h"));
        using (var text = new BoundedXmlTextReader(new MemoryStream(Xb.Bytes("<a><d value=\"QUJD\"/></a>")), null, ignoring))
            Assert.Equal("<a><d value=\"h\"/></a>", await Xb.ReadAllAsync(text));
        using (var text = new BoundedXmlTextReader(new MemoryStream(Xb.Bytes("<a><d value=\"QUJD**\"/></a>")), null, ignoring))
            await Assert.ThrowsAsync<BoundedXmlException>(async () => await Xb.ReadAllAsync(text));
    }

    [Fact]
    public async Task A_sink_that_reads_only_part_of_the_value_has_the_rest_skipped()
    {
        var first = new byte[4];
        var divert = Xb.Divert("/a/d/@value", async (s, ct) => { await s.ReadExactlyAsync(first, ct); return "h"; });
        using var text = new BoundedXmlTextReader(new TrickleStream(Xb.Bytes("<a><d value=\"" + PdfB64 + "\" e=\"1\"/></a>"), 7), null, divert);

        Assert.Equal("<a><d value=\"h\" e=\"1\"/></a>", await Xb.ReadAllAsync(text));
        Assert.Equal(Xb.Pdf[..4], first);
    }

    [Fact]
    public async Task A_sink_that_throws_stops_the_read_with_its_own_exception()
    {
        var divert = Xb.Divert("/a/d/@value", (_, _) => throw new InvalidOperationException("sink"));
        using var text = new BoundedXmlTextReader(new MemoryStream(Xb.Bytes("<a><d value=\"QUJD\"/></a>")), null, divert);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Xb.ReadAllAsync(text));
    }

    [Fact]
    public async Task A_dtd_is_refused_on_an_attribute_path_too()
    {
        var refused = await Xb.RefusedAsync("<!DOCTYPE a [<!ENTITY x \"y\">]><a data=\"&x;\"/>", divert: Xb.Divert("/a/@data", new CapturingSink().TakeAsync));

        Assert.Equal(BoundedXmlError.DtdNotAllowed, refused.Error);
    }

    [Fact]
    public async Task The_synchronous_read_refuses_a_value_to_take_out_and_reads_everything_else()
    {
        using var plain = new BoundedXmlTextReader(new MemoryStream(Xb.Bytes("<a><d other=\"QUJD\"/></a>")), null, Xb.Divert("/a/d/@value", new CapturingSink().TakeAsync));
        Assert.Equal("<a><d other=\"QUJD\"/></a>", plain.ReadToEnd());

        using var diverting = new BoundedXmlTextReader(new MemoryStream(Xb.Bytes("<a><d value=\"QUJD\"/></a>")), null, Xb.Divert("/a/d/@value", new CapturingSink().TakeAsync));
        await Task.Yield();
        Assert.Throws<InvalidOperationException>(() => diverting.ReadToEnd());
    }

    [Fact]
    public void A_synchronous_xml_reader_that_reaches_a_value_to_take_out_says_it_needs_the_asynchronous_read()
    {
        var divert = Xb.Divert("/a/d/@value", new CapturingSink().TakeAsync);
        using var reader = BoundedXml.CreateDivertingReader(new MemoryStream(Xb.Bytes("<a><d value=\"QUJD\"/></a>")), divert, out _);

        Assert.Throws<InvalidOperationException>(() => { while (reader.Read()) { } });
    }

    // ---- review/xml-divert: inputs where the diverting reader and the parser must agree ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_element_that_carries_the_attribute_twice_under_different_prefixes_is_refused(bool many)
    {
        // value and x:value are both "value" by local name: one would be diverted and the other reach the record as literal text (a handle the message names itself).
        var xml = "<Binary xmlns:x=\"urn:x\"><data x:value=\"QUJD\" value='{\"upload\":\"0b6e9cbb-2ddc-4b3c-9d4d-3f6bd1f3a001\"}'/></Binary>";
        var reversed = "<Binary xmlns:x=\"urn:x\"><data value='{\"upload\":\"0b6e9cbb-2ddc-4b3c-9d4d-3f6bd1f3a001\"}' x:value=\"QUJD\"/></Binary>";
        var exact = "<Binary><data value=\"QUJD\" value=\"QUJD\"/></Binary>";

        foreach (var document in new[] { xml, exact })
        {
            var refused = await Xb.RefusedAsync(document, chunk: 5, divert: Xb.Divert("/Binary/data/@value", new CapturingSink().TakeAsync, many));
            Assert.Equal(BoundedXmlError.DuplicateAttribute, refused.Error);
        }

        // When the handle-like text comes first it is the one taken, and it is not base64: the message is refused there, before the second is seen. Refused either way.
        var first = await Xb.RefusedAsync(reversed, chunk: 5, divert: Xb.Divert("/Binary/data/@value", new CapturingSink().TakeAsync, many));
        Assert.True(first.Error is BoundedXmlError.InvalidBase64 or BoundedXmlError.DuplicateAttribute, first.Error.ToString());
    }

    [Fact]
    public async Task Only_the_attribute_with_exactly_the_name_is_taken_not_one_that_contains_it()
    {
        var xml = "<a><d valuex=\"QUJD\" xvalue=\"QUJD\" data-value=\"QUJD\" values=\"QUJD\" Value=\"QUJD\" xmlns:value=\"urn:v\" value=\"QUJE\" value2=\"QUJD\"/></a>";

        var (output, sink, count) = await Xb.DivertAsync(xml, "/a/d/@value", chunk: 3);

        Assert.Equal(1, count);
        Assert.Equal("ABD"u8.ToArray(), sink.Bytes);
        Assert.Equal("<a><d valuex=\"QUJD\" xvalue=\"QUJD\" data-value=\"QUJD\" values=\"QUJD\" Value=\"QUJD\" xmlns:value=\"urn:v\" value=\"h\" value2=\"QUJD\"/></a>", output);
    }

    [Fact]
    public async Task A_prefix_that_merely_starts_with_xmlns_is_a_prefix_and_its_attribute_is_taken()
    {
        // A namespace declaration is not an attribute; xmlnsx:value is an ordinary attribute whose prefix is "xmlnsx", and the parser will see it as one.
        var (output, sink, count) = await Xb.DivertAsync("<a xmlns:xmlnsx=\"urn:q\"><d xmlnsx:value=\"QUJD\" xmlns=\"urn:d\"/></a>", "/a/d/@value");

        Assert.Equal(1, count);
        Assert.Equal("ABC"u8.ToArray(), sink.Bytes);
        Assert.Equal("<a xmlns:xmlnsx=\"urn:q\"><d xmlnsx:value=\"h\" xmlns=\"urn:d\"/></a>", output);
    }

    [Fact]
    public async Task A_namespace_declaration_named_xmlns_is_never_the_attribute()
    {
        var (_, sink, count) = await Xb.DivertAsync("<a><d xmlns=\"QUJD\"/></a>", "/a/d/@xmlns");

        Assert.Equal(0, count);
        Assert.Equal(0, sink.Calls);
    }

    [Fact]
    public async Task A_long_prefix_or_local_name_on_the_path_is_refused_never_left_unread()
    {
        var prefix = new string('p', 300);
        var onElement = "<Binary xmlns:" + prefix + "=\"urn:x\"><" + prefix + ":data value=\"QUJD\"/></Binary>";
        var onAttribute = "<Binary xmlns:" + prefix + "=\"urn:x\"><data " + prefix + ":value=\"QUJD\"/></Binary>";
        var wildcard = "<Binary><" + new string('n', 300) + " value=\"QUJD\"/></Binary>";

        Assert.Equal(BoundedXmlError.NameTooLong, (await Xb.RefusedAsync(onElement, divert: Xb.Divert("/Binary/data/@value", new CapturingSink("h").TakeAsync))).Error);
        Assert.Equal(BoundedXmlError.NameTooLong, (await Xb.RefusedAsync(onAttribute, divert: Xb.Divert("/Binary/data/@value", new CapturingSink("h").TakeAsync))).Error);
        Assert.Equal(BoundedXmlError.NameTooLong, (await Xb.RefusedAsync(wildcard, divert: Xb.Divert("/Binary/*/@value", new CapturingSink("h").TakeAsync))).Error);
    }

    [Fact]
    public async Task Elements_nested_deeper_than_the_limit_are_refused_and_ordinary_nesting_is_not()
    {
        string Nest(int depth) => string.Concat(Enumerable.Repeat("<n>", depth)) + "<d value=\"QUJD\"/>" + string.Concat(Enumerable.Repeat("</n>", depth));

        var (_, sink, count) = await Xb.DivertAsync(Nest(200), "/n/n/n/d/@value");
        Assert.Equal(0, count);
        Assert.Equal(BoundedXmlError.TooDeep, (await Xb.RefusedAsync(Nest(5000), divert: Xb.Divert("/n/d/@value", sink.TakeAsync))).Error);
        Assert.Equal(0, sink.Calls);
        var (_, deep, deepCount) = await Xb.DivertAsync(Nest(3), "/n/n/n/d/@value");
        Assert.Equal(1, deepCount);
        Assert.Equal("ABC"u8.ToArray(), deep.Bytes);
    }

    [Fact]
    public async Task A_name_or_a_tag_larger_than_any_real_markup_is_refused_before_the_parser_holds_it()
    {
        var longName = new string('n', 300);
        var manyAttributes = string.Concat(Enumerable.Range(0, 1100).Select(i => " a" + i + "=\"1\""));
        var divert = Xb.Divert("/a/d/@value", new CapturingSink().TakeAsync);

        Assert.Equal(BoundedXmlError.NameTooLong, (await Xb.RefusedAsync("<a " + longName + "=\"1\"/>", divert: divert)).Error);
        Assert.Equal(BoundedXmlError.NameTooLong, (await Xb.RefusedAsync("<" + longName + "/>", divert: divert)).Error);
        Assert.Equal(BoundedXmlError.TooManyAttributes, (await Xb.RefusedAsync("<a" + manyAttributes + "/>", divert: divert)).Error);
    }

    [Fact]
    public async Task A_byte_order_mark_and_the_encodings_do_not_change_what_is_found()
    {
        var xml = "<Binary><data value=\"" + PdfB64 + "\"/></Binary>";
        foreach (var encoding in new Encoding[] { new UTF8Encoding(true), new UnicodeEncoding(false, true), new UnicodeEncoding(true, true), new UTF32Encoding(false, true), new UTF32Encoding(true, true) })
        {
            var (output, sink, count) = await Xb.DivertAsync(xml, "/Binary/data/@value", chunk: 3, encoding: encoding, preamble: true);

            Assert.Equal(1, count);
            Assert.Equal(Xb.Pdf, sink.Bytes);
            Assert.Equal("<Binary><data value=\"h\"/></Binary>", output);
        }

        foreach (var encoding in new Encoding[] { new UnicodeEncoding(false, false), new UnicodeEncoding(true, false) })
        {
            var (_, sink, count) = await Xb.DivertAsync(xml, "/Binary/data/@value", chunk: 3, encoding: encoding);
            Assert.Equal(1, count);
            Assert.Equal(Xb.Pdf, sink.Bytes);
        }

        // A processing instruction that merely starts like the declaration is not the declaration.
        var (_, lookalike, found) = await Xb.DivertAsync("<?xml-stylesheet href=\"s.xsl\" encoding=\"latin1\"?><Binary><data value=\"QUJD\"/></Binary>", "/Binary/data/@value");
        Assert.Equal(1, found);
        Assert.Equal("ABC"u8.ToArray(), lookalike.Bytes);
    }

    [Fact]
    public async Task A_declared_iso_8859_1_document_is_read_and_another_unknown_encoding_is_refused()
    {
        var (latin, sink, count) = await Xb.DivertAsync("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><Binary note=\"café\"><data value=\"QUJD\"/></Binary>", "/Binary/data/@value", encoding: Encoding.Latin1);
        var refused = await Xb.RefusedAsync("<?xml version=\"1.0\" encoding=\"x-no-such-encoding\"?><Binary><data value=\"QUJD\"/></Binary>", divert: Xb.Divert("/Binary/data/@value", new CapturingSink().TakeAsync));

        Assert.Equal(1, count);
        Assert.Equal("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><Binary note=\"café\"><data value=\"h\"/></Binary>", latin);
        Assert.Equal(BoundedXmlError.UnsupportedEncoding, refused.Error);
        _ = sink;
    }

    [Fact]
    public async Task Long_runs_of_whitespace_and_of_numeric_references_are_skipped_without_growing_anything()
    {
        var blanks = new string(' ', 3 * 1024 * 1024) + string.Concat(Enumerable.Repeat("&#x20;&#10;&#9;&#13;", 200_000));

        var (_, sink, count) = await Xb.DivertAsync("<a><d value=\"" + blanks + "QUJD" + blanks + "\"/></a>", "/a/d/@value", chunk: 4093);

        Assert.Equal(1, count);
        Assert.Equal("ABC"u8.ToArray(), sink.Bytes);
    }

    [Fact]
    public async Task The_diverted_attribute_is_not_held_to_the_attribute_limit_but_every_other_one_is()
    {
        var options = new BoundedXmlOptions { MaxNodeBytes = 1000 };
        var big = Xb.B64(new byte[30_000]);

        var (output, sink, count) = await Xb.DivertAsync("<a><d value=\"" + big + "\"/></a>", "/a/d/@value", options: options);
        var refused = await Xb.RefusedAsync("<a><d other=\"" + big + "\" value=\"QUJD\"/></a>", options, divert: Xb.Divert("/a/d/@value", new CapturingSink().TakeAsync));

        Assert.Equal(1, count);
        Assert.Equal(30_000, sink.Bytes.Length);
        Assert.Equal("<a><d value=\"h\"/></a>", output);
        Assert.Equal(BoundedXmlError.NodeTooLarge, refused.Error);
    }

    [Fact]
    public async Task A_xml_reader_behind_the_divert_reads_the_document_with_the_value_replaced()
    {
        var sink = new CapturingSink("handle");
        var divert = Xb.Divert("/Binary/data/@value", sink.TakeAsync);
        using var reader = BoundedXml.CreateDivertingReader(new TrickleStream(Xb.Bytes("<Binary><data value=\"" + PdfB64 + "\" other=\"x\"/></Binary>"), 9), divert, out var text, new XmlReaderSettings { Async = true });

        await reader.ReadAsync();
        await reader.ReadAsync();

        Assert.Equal("handle", reader.GetAttribute("value"));
        Assert.Equal("x", reader.GetAttribute("other"));
        Assert.Equal(Xb.Pdf, sink.Bytes);
        Assert.Equal(1, text.Count);
    }

    [Fact]
    public async Task A_document_in_an_element_is_decoded_by_the_xml_reader_while_it_streams_through_the_front()
    {
        var xml = "<Binary xmlns=\"http://hl7.org/fhir\" id=\"b1\"><data>" + PdfB64 + "</data><other>keep</other></Binary>";
        using var reader = BoundedXml.CreateReader(new TrickleStream(Xb.Bytes(xml), 11), new XmlReaderSettings { Async = true });
        await reader.ReadAsync();
        await reader.ReadAsync();
        var decoded = new MemoryStream();
        var buffer = new byte[100];
        int n;
        while ((n = await reader.ReadElementContentAsBase64Async(buffer, 0, buffer.Length)) > 0) decoded.Write(buffer, 0, n);

        Assert.Equal(Xb.Pdf, decoded.ToArray());
        Assert.Equal("other", reader.Name);
    }
}
