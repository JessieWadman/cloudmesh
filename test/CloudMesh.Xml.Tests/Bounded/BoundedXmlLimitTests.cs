using System.Text;
using System.Xml;
using Xunit;

namespace CloudMesh.Xml.Tests.Bounded;

/// <summary>Every limit, at the limit and one past it, on every path the bytes can take.</summary>
public class BoundedXmlLimitTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly BoundedXmlOptions Small = new() { MaxNodeBytes = 10, MaxNameBytes = 8, MaxAttributesPerElement = 2, MaxDepth = 3 };

    public static TheoryData<string, BoundedXmlError, string> Refused() => new()
    {
        { "<a><!--" + new string('x', 11) + "--></a>", BoundedXmlError.NodeTooLarge, "comment" },
        { "<a><![CDATA[" + new string('x', 11) + "]]></a>", BoundedXmlError.NodeTooLarge, "CDATA" },
        { "<a><?p " + new string('x', 11) + "?></a>", BoundedXmlError.NodeTooLarge, "processing instruction" },
        { "<a b=\"" + new string('x', 11) + "\"/>", BoundedXmlError.NodeTooLarge, "attribute value" },
        { "<a b='" + new string('x', 11) + "'/>", BoundedXmlError.NodeTooLarge, "attribute value" },
        { "<" + new string('n', 9) + "/>", BoundedXmlError.NameTooLong, "element name" },
        { "<a " + new string('n', 9) + "=\"1\"/>", BoundedXmlError.NameTooLong, "attribute name" },
        { "<a></" + new string('n', 9) + ">", BoundedXmlError.NameTooLong, "end tag" },
        { "<a b=\"1\" c=\"2\" d=\"3\"/>", BoundedXmlError.TooManyAttributes, "attributes" },
        { "<a><b><c><d><e/></d></c></b></a>", BoundedXmlError.TooDeep, "nested" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task A_node_over_its_limit_is_refused_naming_the_limit_on_every_path(string xml, BoundedXmlError error, string what)
    {
        foreach (var chunk in new[] { 1, 3, 4096 })
        {
            var refused = await Xb.RefusedAsync(xml, Small, chunk);

            Assert.Equal(error, refused.Error);
            Assert.Contains(what, refused.Message);
            Assert.NotNull(refused.Limit);
            Assert.Contains(refused.Limit!, refused.Message);
            Assert.DoesNotContain("xxxx", refused.Message);
        }

        Assert.Throws<BoundedXmlException>(() => Xb.FrontSync(Xb.Bytes(xml), 3, Small));
        await Assert.ThrowsAsync<BoundedXmlException>(async () =>
        {
            using var reader = BoundedXml.CreateReader(new TrickleStream(Xb.Bytes(xml), 3), new XmlReaderSettings { Async = true }, Small);
            while (await reader.ReadAsync()) { }
        });
        Assert.Throws<BoundedXmlException>(() =>
        {
            using var reader = BoundedXml.CreateReader(new TrickleStream(Xb.Bytes(xml), 3), new XmlReaderSettings(), Small);
            while (reader.Read()) { }
        });
    }

    [Fact]
    public async Task A_node_exactly_at_its_limit_is_accepted()
    {
        var xml = "<a b=\"1234567890\" c='1234567890'><!--1234567890--><![CDATA[1234567890]]><?p 12345678?></a>";
        var edges = "<abcdefgh a2345678=\"\"></abcdefgh>";

        Assert.Equal(xml, await Xb.FrontAsync(Xb.Bytes(xml), 1, Small));
        Assert.Equal(edges, await Xb.FrontAsync(Xb.Bytes(edges), 1, Small));
        Assert.Equal("<a><b><c/></b></a>", await Xb.FrontAsync(Xb.Bytes("<a><b><c/></b></a>"), 1, Small));
    }

    [Fact]
    public async Task The_defaults_are_a_megabyte_a_name_of_256_a_thousand_attributes_and_a_thousand_levels()
    {
        string Nest(int depth) => string.Concat(Enumerable.Repeat("<n>", depth)) + string.Concat(Enumerable.Repeat("</n>", depth));
        string Attributes(int count) => "<a" + string.Concat(Enumerable.Range(0, count).Select(i => " a" + i + "=\"1\"")) + "/>";

        var comment = (int size) => "<a><!--" + new string('x', size) + "--></a>";
        var value = (int size) => "<a b=\"" + new string('x', size) + "\"/>";

        Assert.Equal(comment(1 << 20), await Xb.FrontAsync(Xb.Bytes(comment(1 << 20)), 5000));
        Assert.Equal(BoundedXmlError.NodeTooLarge, (await Xb.RefusedAsync(comment((1 << 20) + 1), chunk: 5000)).Error);
        Assert.Equal(value(1 << 20), await Xb.FrontAsync(Xb.Bytes(value(1 << 20)), 5000));
        Assert.Equal(BoundedXmlError.NodeTooLarge, (await Xb.RefusedAsync(value((1 << 20) + 1), chunk: 5000)).Error);
        Assert.Equal("<" + new string('n', 256) + "/>", await Xb.FrontAsync(Xb.Bytes("<" + new string('n', 256) + "/>"), 7));
        Assert.Equal(BoundedXmlError.NameTooLong, (await Xb.RefusedAsync("<" + new string('n', 257) + "/>")).Error);
        Assert.Equal(Attributes(1024), await Xb.FrontAsync(Xb.Bytes(Attributes(1024)), 7));
        Assert.Equal(BoundedXmlError.TooManyAttributes, (await Xb.RefusedAsync(Attributes(1025))).Error);
        Assert.Equal(Nest(1024), await Xb.FrontAsync(Xb.Bytes(Nest(1024)), 7));
        Assert.Equal(BoundedXmlError.TooDeep, (await Xb.RefusedAsync(Nest(1025))).Error);
        Assert.Equal(BoundedXmlError.TooDeep, (await Xb.RefusedAsync(Nest(5000), chunk: 1)).Error);
    }

    [Fact]
    public async Task Names_are_counted_in_bytes_and_a_long_prefix_counts_as_part_of_the_name()
    {
        var prefix = new string('p', 300);
        var onElement = "<Binary xmlns:" + prefix + "=\"urn:x\"><" + prefix + ":data value=\"QUJD\"/></Binary>";
        var onAttribute = "<Binary xmlns:" + prefix + "=\"urn:x\"><data " + prefix + ":value=\"QUJD\"/></Binary>";
        var wildcard = "<Binary><" + new string('n', 300) + " value=\"QUJD\"/></Binary>";
        var multibyte = "<" + new string('é', 129) + "/>"; // 258 bytes

        Assert.Equal(BoundedXmlError.NameTooLong, (await Xb.RefusedAsync(onElement)).Error);
        Assert.Equal(BoundedXmlError.NameTooLong, (await Xb.RefusedAsync(onAttribute)).Error);
        Assert.Equal(BoundedXmlError.NameTooLong, (await Xb.RefusedAsync(wildcard)).Error);
        Assert.Equal(BoundedXmlError.NameTooLong, (await Xb.RefusedAsync(multibyte)).Error);
        Assert.Equal("<" + new string('é', 128) + "/>", await Xb.FrontAsync(Xb.Bytes("<" + new string('é', 128) + "/>"), 1));
    }

    [Fact]
    public async Task An_end_tag_is_held_to_the_name_limit_whitespace_included()
    {
        Assert.Equal(BoundedXmlError.NameTooLong, (await Xb.RefusedAsync("<a></a" + new string(' ', 300) + ">")).Error);
        Assert.Equal("<a></a" + new string(' ', 200) + ">", await Xb.FrontAsync(Xb.Bytes("<a></a" + new string(' ', 200) + ">"), 1));
    }

    [Fact]
    public async Task The_attributes_of_a_tag_may_not_add_up_to_more_than_the_start_tag_limit()
    {
        var options = new BoundedXmlOptions { MaxNodeBytes = 1000, MaxStartTagBytes = 2500 };
        string Tag(int attributes) => "<a" + string.Concat(Enumerable.Range(0, attributes).Select(i => " a" + i + "=\"" + new string('v', 900) + "\"")) + "/>";

        Assert.Equal(Tag(2), await Xb.FrontAsync(Xb.Bytes(Tag(2)), 100, options));
        var refused = await Xb.RefusedAsync(Tag(3), options, 100);

        Assert.Equal(BoundedXmlError.StartTagTooLarge, refused.Error);
        Assert.Contains("MaxStartTagBytes", refused.Message);
        Assert.Equal(4 * 1024, new BoundedXmlOptions { MaxNodeBytes = 1024 }.EffectiveMaxStartTagBytes);
    }

    [Fact]
    public async Task Text_is_not_limited_unless_a_limit_is_set_and_then_a_run_of_text_is()
    {
        var text = new string('t', 3 << 20);
        var options = new BoundedXmlOptions { MaxTextBytes = 100 };

        Assert.Equal("<a>" + text + "</a>", await Xb.FrontAsync(Xb.Bytes("<a>" + text + "</a>"), 9999));
        Assert.Equal("<a>" + new string('t', 100) + "</a>", await Xb.FrontAsync(Xb.Bytes("<a>" + new string('t', 100) + "</a>"), 7, options));
        var refused = await Xb.RefusedAsync("<a>" + new string('t', 101) + "</a>", options, 7);
        Assert.Equal(BoundedXmlError.TextTooLarge, refused.Error);
        Assert.Contains("MaxTextBytes", refused.Message);
        // The limit is of one run: text between elements is a new run each time.
        var many = "<a>" + string.Concat(Enumerable.Repeat(new string('t', 60) + "<b/>", 50)) + "</a>";
        Assert.Equal(many, await Xb.FrontAsync(Xb.Bytes(many), 3, options));
    }

    [Fact]
    public async Task The_nodes_before_a_refusal_are_delivered_and_the_refusal_comes_from_the_read_that_reaches_it()
    {
        using var reader = BoundedXml.CreateReader(new TrickleStream(Xb.Bytes("<a><b/><c><!--" + new string('x', 20) + "--></c></a>"), 1000), new XmlReaderSettings { Async = true, IgnoreComments = false }, Small);
        var names = new List<string>();

        var refused = await Assert.ThrowsAsync<BoundedXmlException>(async () =>
        {
            while (await reader.ReadAsync()) names.Add(reader.Name);
        });

        Assert.Equal(["a", "b", "c"], names);
        Assert.Equal(BoundedXmlError.NodeTooLarge, refused.Error);
    }

    [Fact]
    public async Task Once_refused_a_reader_keeps_refusing()
    {
        using var text = new BoundedXmlTextReader(new MemoryStream(Xb.Bytes("<a><!--" + new string('x', 20) + "--></a>")), Small);
        var buffer = new char[64];

        await Assert.ThrowsAsync<BoundedXmlException>(async () => { while (await text.ReadAsync(buffer, 0, 64) > 0) { } });
        await Assert.ThrowsAsync<BoundedXmlException>(async () => await text.ReadAsync(buffer, 0, 64));
        Assert.Throws<BoundedXmlException>(() => text.Read(buffer, 0, 64));
    }

    // ---- DTD ----

    [Theory]
    [InlineData("<!DOCTYPE a [<!ENTITY x \"y\">]><a>&x;</a>")]
    [InlineData("<!DOCTYPE a><a/>")]
    [InlineData("<?xml version=\"1.0\"?><!-- c --><!DOCTYPE a SYSTEM \"http://example.invalid/x.dtd\"><a/>")]
    [InlineData("<a/><!DOCTYPE a>")]
    [InlineData("<!DOCTYPE a [<!ENTITY % p \"<!ENTITY q 'r'>\">%p;]><a/>")]
    [InlineData("<!DOCTYPE a [<!-- --> <!ENTITY l1 \"lol\"> <!ENTITY l2 \"&l1;&l1;&l1;\">]><a>&l2;</a>")]
    public async Task A_dtd_is_always_refused(string xml)
    {
        foreach (var chunk in new[] { 1, 2, 5, 4096 })
            Assert.Equal(BoundedXmlError.DtdNotAllowed, (await Xb.RefusedAsync(xml, chunk: chunk)).Error);

        // Whatever the settings of the reader say.
        var settings = new XmlReaderSettings { Async = true, DtdProcessing = DtdProcessing.Parse };
        await Assert.ThrowsAsync<BoundedXmlException>(async () =>
        {
            using var reader = BoundedXml.CreateReader(new MemoryStream(Xb.Bytes(xml)), settings);
            while (await reader.ReadAsync()) { }
        });
    }

    [Theory]
    [InlineData("<!doctype a><a/>")]
    [InlineData("<!ELEMENT a ANY><a/>")]
    [InlineData("<!X><a/>")]
    [InlineData("<!-><a/>")]
    [InlineData("<![CDAT[x]]><a/>")]
    public async Task Other_markup_declarations_are_refused_as_malformed(string xml)
    {
        foreach (var chunk in new[] { 1, 4096 })
            Assert.Equal(BoundedXmlError.Malformed, (await Xb.RefusedAsync(xml, chunk: chunk)).Error);
    }

    [Fact]
    public async Task A_dtd_with_a_huge_internal_subset_is_refused_at_its_first_bytes()
    {
        var prefix = "<!DOCTYPE a [<!ENTITY x \"";
        using var text = new BoundedXmlTextReader(new GeneratedStream(prefix, 64L << 20, "\">]><a/>", [(byte)'x']));
        var chars = 0L;
        var buffer = new char[8192];

        await Assert.ThrowsAsync<BoundedXmlException>(async () =>
        {
            int n;
            while ((n = await text.ReadAsync(buffer, 0, buffer.Length)) > 0) chars += n;
        });

        Assert.Equal(0, chars);
    }

    // ---- unterminated tokens ----

    [Theory]
    [InlineData("<a><!-- <d value=\"QUJD\"/></a>")]
    [InlineData("<a><![CDATA[ <d value=\"QUJD\"/></a>")]
    [InlineData("<a><? <d value=\"QUJD\"/></a>")]
    [InlineData("<a><d value=\"QUJD\"")]
    [InlineData("<a><d value=\"QUJD")]
    [InlineData("<a><d value=")]
    [InlineData("<a><d value")]
    [InlineData("<a><d ")]
    [InlineData("<a><d")]
    [InlineData("<a><")]
    [InlineData("<a></a")]
    [InlineData("<a/><!-- unterminated")]
    [InlineData("<a/><![CDATA[ unterminated")]
    [InlineData("<a/><?pi unterminated")]
    [InlineData("<a/><!-")]
    [InlineData("<a/><!")]
    [InlineData("<")]
    [InlineData("<a/><b x=\"1\"/")]
    public async Task A_document_that_ends_inside_markup_is_refused_and_never_passed_on_as_if_it_were_whole(string xml)
    {
        foreach (var chunk in new[] { 1, 4096 })
            Assert.Equal(BoundedXmlError.Malformed, (await Xb.RefusedAsync(xml, chunk: chunk)).Error);

        Assert.Throws<BoundedXmlException>(() => Xb.FrontSync(Xb.Bytes(xml), 1));
    }

    [Theory]
    [InlineData("<a b=\"1\"c=\"2\"/>")]
    [InlineData("<a b=1/>")]
    [InlineData("<a b/>")]
    [InlineData("<a b />")]
    [InlineData("<a =\"1\"/>")]
    [InlineData("<a b=\"1\" =\"2\"/>")]
    [InlineData("<a b=\"x<y\"/>")]
    [InlineData("<a/ >")]
    [InlineData("<a / >")]
    [InlineData("<a b\"c\"=\"1\"/>")]
    [InlineData("<a b'c'=\"1\"/>")]
    [InlineData("<a<b/>")]
    [InlineData("< a/>")]
    [InlineData("<>")]
    [InlineData("<a b=\"1\"/x>")]
    [InlineData("</>")]
    [InlineData("</ a>")]
    [InlineData("</a b>")]
    [InlineData("</a/>")]
    [InlineData("</a>")]
    public async Task Markup_that_is_not_well_formed_where_the_front_must_frame_it_is_refused(string xml)
    {
        foreach (var chunk in new[] { 1, 4096 })
            Assert.Equal(BoundedXmlError.Malformed, (await Xb.RefusedAsync(xml, chunk: chunk)).Error);
    }

    [Fact]
    public async Task The_largest_comment_that_fits_is_read_with_one_byte_reads_without_rescanning_it_quadratically()
    {
        var xml = "<a><!--" + new string('x', 1 << 20) + "--></a>";
        var watch = System.Diagnostics.Stopwatch.StartNew();

        Assert.Equal(xml, await Xb.FrontAsync(Xb.Bytes(xml), 1, readSize: 100_000));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "It took " + watch.Elapsed);
    }

    // ---- 16 MiB of a hostile token: refused, without being held ----

    public static TheoryData<string, string, string, BoundedXmlError> Hostile() => new()
    {
        { "comment", "<a><!--", "--></a>", BoundedXmlError.NodeTooLarge },
        { "cdata", "<a><![CDATA[", "]]></a>", BoundedXmlError.NodeTooLarge },
        { "pi", "<a><?p ", "?></a>", BoundedXmlError.NodeTooLarge },
        { "attribute", "<a x=\"", "\"/>", BoundedXmlError.NodeTooLarge },
        { "attribute before the element", "<a><d x=\"", "\">QUJD</d></a>", BoundedXmlError.NodeTooLarge },
        { "dtd", "<!DOCTYPE a [<!ENTITY x \"", "\">]><a/>", BoundedXmlError.DtdNotAllowed },
        { "name", "<a ", "=\"1\"/>", BoundedXmlError.NameTooLong },
        { "end tag", "<a></", "></a>", BoundedXmlError.NameTooLong },
    };

    [Theory]
    [MemberData(nameof(Hostile))]
    public async Task Sixteen_mebibytes_of_a_hostile_token_is_refused_without_the_parser_holding_it_and_with_bounded_allocation(string name, string prefix, string suffix, BoundedXmlError expected)
    {
        const long Size = 16L << 20;
        BoundedXmlException? refused = null;
        long delivered = 0;

        async Task Run()
        {
            refused = null;
            delivered = 0;
            var text = new CountingTextReader(new BoundedXmlTextReader(new GeneratedStream(prefix, Size, suffix, name is "name" or "end tag" ? [(byte)'n'] : null)));
            using var reader = XmlReader.Create(text, new XmlReaderSettings { Async = true, DtdProcessing = DtdProcessing.Prohibit, CloseInput = true });
            try
            {
                while (await reader.ReadAsync()) { }
            }
            catch (BoundedXmlException ex)
            {
                refused = ex;
            }

            delivered = text.Chars;
        }

        var allocated = Xb.Allocated(Run);
        output.WriteLine(name + " of 16 MiB: refused with " + refused?.Error + ", allocated " + allocated + " bytes, " + delivered + " characters were given to the parser");

        Assert.NotNull(refused);
        Assert.Equal(expected, refused!.Error);
        Assert.True(allocated < 8L << 20, name + " of 16 MiB allocated " + allocated + " bytes before it was refused");
        // The parser was given nothing like the whole token: at most a limit's worth of it, and a comment, CDATA or PI none of it.
        Assert.True(delivered < (2 << 20), name + ": the parser was given " + delivered + " characters");
        if (name is "comment" or "cdata" or "pi" or "attribute" or "attribute before the element") Assert.True(delivered < 64, name + ": the parser was given " + delivered + " characters of an oversized node");
    }

    [Fact]
    public void A_plain_xml_reader_does_hold_the_token_which_is_what_the_front_is_for()
    {
        const int Size = 16 << 20;
        var xml = "<a><!--" + new string('x', Size) + "--></a>";

        var allocated = Xb.Allocated(() =>
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { IgnoreComments = false });
            while (reader.Read()) { }
            return Task.CompletedTask;
        }, warmup: 0);

        output.WriteLine("a plain XmlReader allocates " + allocated + " bytes for a 16 MiB comment");
        Assert.True(allocated > Size, "A plain XmlReader allocated only " + allocated + " bytes for a 16 MiB comment");
    }
}
