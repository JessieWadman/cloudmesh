using System.Text;
using System.Xml;
using Xunit;

namespace CloudMesh.Xml.Tests.Bounded;

/// <summary>
/// Parser differentials. The front frames markup by itself (where a tag, a comment, a CDATA section or a processing
/// instruction ends), and System.Xml frames it again behind the front. If they could disagree, something the front took
/// for a quoted value, a comment or text could be markup to the parser, or the other way round. So for every document
/// here, with every size of read, one property holds: when System.Xml accepts the document, the nodes it yields behind the
/// front are exactly the nodes it yields without it; when System.Xml refuses the document, it is also refused behind the front
/// (by the front, or by System.Xml). Nothing is accepted that is read differently, and nothing is refused that is fine.
/// </summary>
public class BoundedXmlDifferentialTests
{
    private static async Task AssertAgreesAsync(string xml)
    {
        var plain = await Xb.PlainNodesAsync(xml);
        foreach (var chunk in new[] { 1, 3, 4096 })
        {
            var bounded = await Xb.BoundedNodesAsync(xml, chunk);
            if (plain.EndsWith("XmlException", StringComparison.Ordinal))
                Assert.True(bounded.EndsWith("XmlException", StringComparison.Ordinal) || bounded.EndsWith("Refused", StringComparison.Ordinal),
                    "System.Xml refuses " + Show(xml) + " but behind the front (chunk " + chunk + ") it read:\n" + bounded);
            else
                Assert.True(plain == bounded, "System.Xml reads " + Show(xml) + " as\n" + plain + "but behind the front (chunk " + chunk + ") as\n" + bounded);
        }
    }

    private static string Show(string xml) => "[" + xml.Replace("\n", "\\n").Replace("\r", "\\r") + "]";

    public static TheoryData<string> Corpus() => new()
    {
        // quotes
        "<a b=\"x'y\" c='x\"y'/>",
        "<a b=\"'\" c='\"'><d e=\"&quot;\"/></a>",
        "<a b=\"1\"><c d='2'>t</c></a>",
        "<a b=\"unclosed><c d='2'/></a>",
        "<a b='unclosed><c d=\"2\"/></a>",
        "<a b=\"x\" \"y\"/>",
        "<a b=\"x\"'y'/>",
        // > in values and names
        "<a b=\"x>y\"/>",
        "<a b=\"x>y\" c='>'>t</a>",
        "<a b=\"a > b / c\"><d/></a>",
        "<a b=\"/>\"/>",
        "<a b=\"/>\">text</a>",
        "<a b='\"/><c/>\"'/>",
        "<a b=\"<c/>\"/>",
        "<a b=\"x\"/><c d=\"y\"/>",
        // comments with --
        "<a><!-- a -- b --></a>",
        "<a><!-- a --- b --></a>",
        "<a><!---></a>",
        "<a><!----></a>",
        "<a><!------></a>",
        "<a><!-- a ---></a>",
        "<a><!-- <b/> --><c/></a>",
        "<a><!-- --> --></a>",
        "<a><!-- a --!></a>",
        "<a><!-- <![CDATA[ x ]]> --></a>",
        "<a><!-- <?pi ?> --></a>",
        "<!-- before --><a/><!-- after -->",
        // CDATA, ]]> splits
        "<a><![CDATA[ ]]]]><![CDATA[> ]]></a>",
        "<a><![CDATA[]]]></a>",
        "<a><![CDATA[ ]] ]]></a>",
        "<a><![CDATA[ ] ]> ]]></a>",
        "<a><![CDATA[ <b> ]]><![CDATA[ </b> ]]></a>",
        "<a><![CDATA[]]></a>",
        "<a><![CDATA[ <!-- ]]> --></a>",
        "<a>]]></a>",
        "<a> ]]> </a>",
        "<a><![CDATA[ unterminated </a>",
        "<a><![CDATA[ x ]]]></a>",
        "<a><![cdata[ x ]]></a>",
        // processing instruction lookalikes
        "<?xml version=\"1.0\"?><a/>",
        "<?xml-stylesheet href=\"s.xsl\" encoding=\"latin1\"?><a/>",
        "<?xml-stylesheet href=\"s.xsl\"?><?xml version=\"1.0\"?><a/>",
        "<a/><?xml version=\"1.0\"?>",
        "<a><?xml version=\"1.0\"?></a>",
        "<?xmlfoo?><a/>",
        "<?xml?><a/>",
        "<?pi ?><a><?pi?><?pi x?y?></a>",
        "<?pi ?><a><?pi ?></a>",
        "<a><?pi <b/> ?></a>",
        "<a><?pi ?> ?></a>",
        "<a><??></a>",
        "<a><? ?></a>",
        "<a><?pi \"?>\" ?></a>",
        // end tags and spacing
        "<a></a >",
        "<a></a\n>",
        "<a ></a>",
        "<a\t\r\nb=\"1\"\n/>",
        "<a b = \"1\" c\n=\n'2' />",
        "<a b=\"1\"c=\"2\"/>",
        "<a b=\"1\" b=\"2\"/>",
        "<a:b xmlns:a=\"urn:a\" a:c=\"1\" a:c=\"2\"/>",
        "<a xmlns:p=\"urn:p\" xmlns:q=\"urn:p\" p:x=\"1\" q:x=\"2\"/>",
        "<a/ ><b/>",
        "<a><b></a></b>",
        "<a><b/></a></a>",
        "<a>",
        "</a>",
        "<a/><b/>",
        "<a/>text",
        "text<a/>",
        "<a>&amp;&lt;&gt;&quot;&apos;&#65;&#x42;</a>",
        "<a>&nbsp;</a>",
        "<a b=\"&nbsp;\"/>",
        "<a b=\"&#xD800;\"/>",
        "<a>&#0;</a>",
        "<a>&am</a>",
        "<a>&amp</a>",
        "<a>&#</a>",
        "<a>&</a>",
        "<a>&am",
        "<a>&#x4",
        "<a>&#",
        "<a b=\"&am",
        "<a>text &",
        "<a b=\"&\"/>",
        // DTD lookalikes
        "<a><!DOCTYPE a></a>",
        "<!DOCTYPE a><a/>",
        "<a><!DOCTYPE></a>",
        "<a><!-- <!DOCTYPE a [<!ENTITY x \"y\">]> --></a>",
        "<a><![CDATA[ <!DOCTYPE a ]]></a>",
        "<a b=\"<!DOCTYPE a>\"/>",
        // names
        "<a.b-c_d/>",
        "<:a/>",
        "<a:/>",
        "<a:b:c/>",
        "<1a/>",
        "<a b:c:d=\"1\"/>",
        "<\u00e9\u00e8 \u00e5=\"1\">\u00f6</\u00e9\u00e8>",
        "<a \u00e5=\"\u00e4\u00f6\"/>",
        // misc
        "<a b=\"1\"\n\n\n   c=\"2\"   />",
        "<a><b><c><d><e><f/></e></d></c></b></a>",
        "<a>\r\n<b>\r\n</b>\r\n</a>",
        "<a b=\"x\ny\tz\"/>",
        "  <a/>  ",
        "\n<a/>\n",
        "<a/>\n\n",
        "",
        "   ",
    };

    [Theory]
    [MemberData(nameof(Corpus))]
    public async Task The_front_and_the_parser_read_a_hostile_document_the_same_way(string xml) => await AssertAgreesAsync(xml);

    [Fact]
    public async Task A_byte_order_mark_character_in_the_middle_of_the_document_is_read_as_the_parser_reads_it()
    {
        await AssertAgreesAsync("<a/>\uFEFF");
        await AssertAgreesAsync("<a>\uFEFF</a>");
        await AssertAgreesAsync("<a b=\"\uFEFF\"/>");
    }

    private static readonly string[] Seeds =
    [
        "<?xml version=\"1.0\"?><a x=\"1\" y='2'><b>text &amp; more</b><!-- c --><![CDATA[ d ]]><?pi e?><f g=\"h\"/></a>",
        "<a xmlns:p=\"urn:p\"><p:b p:c=\"1\" d='2'>t</p:b><e/></a>",
        "<root><item id=\"1\">one</item><item id=\"2\">two</item><!-- end --></root>",
        "<a b=\"x > y\" c='z / w'><d>]]></d><![CDATA[ ]] ]]></a>",
        "<a><b><c><d/></c></b><!-- -- --><?p q?></a>",
    ];

    [Fact]
    public async Task Thirty_thousand_mutated_documents_are_read_the_same_way_by_the_front_and_the_parser()
    {
        const string Alphabet = "<>/\"'=&;!-[]?: \nxA#";
        var random = new Random(20260101);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        int accepted = 0, parserRefused = 0, frontRefused = 0;
        for (var i = 0; i < 30_000; i++)
        {
            var sb = new StringBuilder(Seeds[random.Next(Seeds.Length)]);
            for (var m = random.Next(1, 4); m > 0 && sb.Length > 0; m--)
            {
                var at = random.Next(sb.Length);
                switch (random.Next(5))
                {
                    case 0: sb.Remove(at, 1); break;
                    case 1: sb.Insert(at, Alphabet[random.Next(Alphabet.Length)]); break;
                    case 2: sb[at] = Alphabet[random.Next(Alphabet.Length)]; break;
                    case 3: sb.Insert(at, sb.ToString(at, Math.Min(random.Next(1, 12), sb.Length - at))); break;
                    default: sb.Length = at; break;
                }
            }

            var xml = sb.ToString();
            var plain = await Xb.PlainNodesAsync(xml);
            if (plain.EndsWith("XmlException", StringComparison.Ordinal)) parserRefused++; else accepted++;
            foreach (var chunk in new[] { 1, 5, 4096 })
            {
                var bounded = await Xb.BoundedNodesAsync(xml, chunk);
                if (chunk == 1 && bounded.EndsWith("Refused", StringComparison.Ordinal)) frontRefused++;
                if (plain.EndsWith("XmlException", StringComparison.Ordinal))
                    Assert.True(bounded.EndsWith("XmlException", StringComparison.Ordinal) || bounded.EndsWith("Refused", StringComparison.Ordinal),
                        "System.Xml refuses " + Show(xml) + " but behind the front (chunk " + chunk + ") it read:\n" + bounded);
                else
                    Assert.True(plain == bounded, "System.Xml reads " + Show(xml) + " as\n" + plain + "but behind the front (chunk " + chunk + ") as\n" + bounded);
            }
        }

        // The mutations must be a real mix: documents the parser accepts (and so must be read the same), ones it refuses, and ones the front refuses first.
        Assert.InRange(accepted, 1000, 29_000);
        Assert.InRange(parserRefused, 1000, 29_000);
        Assert.InRange(frontRefused, 100, 29_000);
        Assert.True(watch.Elapsed < TimeSpan.FromMinutes(3), "It took " + watch.Elapsed);
    }

    [Fact]
    public async Task The_attribute_a_divert_takes_is_the_one_the_parser_would_read_as_that_attribute()
    {
        // For documents the parser accepts: replace the value with the handle in the front, and the parser must read the attribute it names as the handle, everything else as before.
        string[] documents =
        [
            "<a><d value=\"QUJD\" other=\"x\"/></a>",
            "<a><d other='x>y' value='QUJD'/></a>",
            "<a xmlns:x=\"urn:x\"><d x:value=\"QUJD\"/></a>",
            "<a><d  value =  \"QUJD\"  /></a>",
            "<a><!-- <d value=\"QUJD\"/> --><d value=\"QUJD\"/></a>",
            "<a><![CDATA[<d value=\"QUJD\"/>]]><d value=\"QUJD\"/></a>",
            "<a><?p <d value=\"QUJD\"/> ?><d value=\"QUJD\"/></a>",
            "<a b=\"<\"><d value=\"QUJD\"/></a>".Replace("<\"", "&lt;\""),
        ];

        foreach (var xml in documents)
        {
            var (output, _, count) = await Xb.DivertAsync(xml, "/a/d/@value", "HANDLE", chunk: 3);
            Assert.Equal(1, count);
            var at = xml.LastIndexOf("QUJD", StringComparison.Ordinal);
            var expected = await Xb.PlainNodesAsync(xml[..at] + "HANDLE" + xml[(at + 4)..]);
            Assert.Equal(expected, await Xb.PlainNodesAsync(output));
        }
    }
}
