using System.Xml;
using Xunit;
using Xunit.Abstractions;

namespace CloudMesh.Xml.Tests.Bounded;

/// <summary>
/// A document of any size costs what a small one does: the base64 is streamed through pooled buffers, never held. The numbers are
/// of the current thread's allocations; the test project is built with whatever configuration the run uses, and in Debug every
/// asynchronous call allocates its state machine (a few hundred bytes per 48 KiB chunk), which is why the bounds are a percentage of
/// the document and not zero: holding the document, or garbage per byte, is 100% or more.
/// </summary>
public class BoundedXmlAllocationTests(ITestOutputHelper output)
{
    private const long MiB = 1024 * 1024;

    [Fact]
    public void A_64_MiB_attribute_taken_out_allocates_what_a_1_MiB_one_does()
    {
        long Run(long encoded)
        {
            var sink = new DiscardingSink();
            var divert = Xb.Divert("/Binary/data/@value", sink.TakeAsync);
            return Xb.Allocated(async () =>
            {
                using var reader = BoundedXml.CreateDivertingReader(new GeneratedStream("<Binary><data value=\"", encoded, "\"/></Binary>"), divert, out _, new XmlReaderSettings { Async = true });
                while (await reader.ReadAsync()) { }
                Assert.Equal(encoded / 4 * 3, sink.Total);
                sink.Total = 0;
            });
        }

        var small = Run(1 * MiB);
        var large = Run(64 * MiB);
        output.WriteLine("attribute: 1 MiB allocates " + small + " bytes, 64 MiB allocates " + large + " bytes");

        Assert.True(large - small < 63 * MiB / 100, "Allocated " + small + " bytes for 1 MiB and " + large + " bytes for 64 MiB of base64: it grows with the document.");
        Assert.True(large < 4 * MiB, "A 64 MiB attribute allocated " + large + " bytes in all: it is being held, not streamed.");
    }

    [Fact]
    public void A_64_MiB_element_text_read_as_base64_allocates_what_a_1_MiB_one_does()
    {
        long Run(long encoded)
        {
            return Xb.Allocated(async () =>
            {
                using var reader = BoundedXml.CreateReader(new GeneratedStream("<Binary><data>", encoded, "</data></Binary>"), new XmlReaderSettings { Async = true });
                await reader.ReadAsync();
                await reader.ReadAsync();
                var buffer = new byte[64 * 1024];
                long total = 0;
                int n;
                while ((n = await reader.ReadElementContentAsBase64Async(buffer, 0, buffer.Length)) > 0) total += n;
                Assert.Equal(encoded / 4 * 3, total);
            });
        }

        var small = Run(1 * MiB);
        var large = Run(64 * MiB);
        output.WriteLine("element: 1 MiB allocates " + small + " bytes, 64 MiB allocates " + large + " bytes");

        // XmlReader allocates a small async state per chunk it decodes (a constant of the framework): about 2% of the document as garbage, nothing retained.
        Assert.True(large - small < 63 * MiB / 50, "Allocated " + small + " bytes for 1 MiB and " + large + " bytes for 64 MiB of base64: it grows with the document.");
        Assert.True(large < 4 * MiB, "A 64 MiB element allocated " + large + " bytes in all: it is being held, not streamed.");
    }

    [Fact]
    public void Several_large_attributes_in_one_document_allocate_nothing_that_grows_with_their_size()
    {
        long Run(long each)
        {
            var sink = new DiscardingSink();
            var divert = Xb.Divert("/c/d/@value", sink.TakeAsync, many: true, max: 8);
            return Xb.Allocated(async () =>
            {
                var bytes = new ChainStream(
                    new GeneratedStream("<c><d value=\"", each, "\"/><d value=\""),
                    new GeneratedStream("", each, "\"/><d value=\""),
                    new GeneratedStream("", each, "\"/></c>"));
                using var reader = BoundedXml.CreateDivertingReader(bytes, divert, out _, new XmlReaderSettings { Async = true });
                while (await reader.ReadAsync()) { }
            });
        }

        var small = Run(1 * MiB);
        var large = Run(32 * MiB);
        output.WriteLine("3 attributes: 3 x 1 MiB allocates " + small + " bytes, 3 x 32 MiB allocates " + large + " bytes");

        Assert.True(large - small < 3 * 31 * MiB / 100, "Allocated " + small + " bytes for 3 x 1 MiB and " + large + " bytes for 3 x 32 MiB: it grows with the documents.");
        Assert.True(large < 8 * MiB, "Three 32 MiB documents allocated " + large + " bytes in all: they are being held, not streamed.");
    }

    [Fact]
    public void A_huge_run_of_text_allocates_nothing_that_grows_with_its_size()
    {
        long Run(long size) => Xb.Allocated(async () =>
        {
            using var text = new BoundedXmlTextReader(new GeneratedStream("<a>", size, "</a>"));
            var buffer = new char[8192];
            while (await text.ReadAsync(buffer, 0, buffer.Length) > 0) { }
        });

        var small = Run(1 * MiB);
        var large = Run(64 * MiB);
        output.WriteLine("text: 1 MiB allocates " + small + " bytes, 64 MiB allocates " + large + " bytes");

        Assert.True(large - small < 63 * MiB / 100, "Allocated " + small + " bytes for 1 MiB and " + large + " bytes for 64 MiB of text.");
    }

    [Fact]
    public void A_non_utf8_document_is_transcoded_in_chunks_and_allocates_nothing_that_grows_with_its_size()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        long Run(long size) => Xb.Allocated(async () =>
        {
            using var text = new BoundedXmlTextReader(new GeneratedStream("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><a>", size, "</a>"));
            var buffer = new char[8192];
            while (await text.ReadAsync(buffer, 0, buffer.Length) > 0) { }
        });

        var small = Run(1 * MiB);
        var large = Run(64 * MiB);
        output.WriteLine("latin-1 text: 1 MiB allocates " + small + " bytes, 64 MiB allocates " + large + " bytes");

        Assert.True(large - small < 63 * MiB / 100, "Allocated " + small + " bytes for 1 MiB and " + large + " bytes for 64 MiB of transcoded text.");
    }

    private sealed class ChainStream(params Stream[] parts) : Stream
    {
        private int _index;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Take(buffer.AsSpan(offset, count));
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Take(buffer.Span));
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int Take(Span<byte> span)
        {
            while (_index < parts.Length)
            {
                var n = parts[_index].Read(span);
                if (n > 0) return n;
                _index++;
            }

            return 0;
        }
    }
}

/// <summary>What an XmlReader behind the front is given, and what it is never given.</summary>
public class BoundedXmlFeedTests
{
    [Fact]
    public async Task An_oversized_comment_is_refused_before_the_xml_reader_is_given_any_of_it()
    {
        var options = new BoundedXmlOptions { MaxNodeBytes = 1000 };
        var counted = new CountingTextReader(new BoundedXmlTextReader(new GeneratedStream("<a><!--", 5_000_000, "--></a>"), options));
        using var reader = XmlReader.Create(counted, new XmlReaderSettings { Async = true, CloseInput = true, IgnoreComments = false });

        var refused = await Assert.ThrowsAsync<BoundedXmlException>(async () => { while (await reader.ReadAsync()) { } });

        Assert.Equal(BoundedXmlError.NodeTooLarge, refused.Error);
        Assert.Equal(3, counted.Chars); // "<a>": nothing of the comment, not even its "<!--"
    }

    [Fact]
    public async Task An_oversized_attribute_value_is_refused_before_the_xml_reader_is_given_any_of_it()
    {
        var options = new BoundedXmlOptions { MaxNodeBytes = 1000 };
        var counted = new CountingTextReader(new BoundedXmlTextReader(new GeneratedStream("<a b=\"", 5_000_000, "\"/>"), options));
        using var reader = XmlReader.Create(counted, new XmlReaderSettings { Async = true, CloseInput = true });

        await Assert.ThrowsAsync<BoundedXmlException>(async () => { while (await reader.ReadAsync()) { } });

        Assert.Equal("<a b=\"".Length, counted.Chars); // the tag so far, and not a byte of the value
    }

    [Fact]
    public void An_attribute_value_is_passed_on_only_when_it_is_closed_and_a_tag_as_it_is_read()
    {
        var parts = new[] { "<a b=\"1234", "5678\" c=\"1\"", "/>" };
        long delivered = 0;
        var seen = new List<long>();
        var stream = new StagedStream(parts.Select(p => Xb.Bytes(p)).ToArray(), () => seen.Add(delivered));
        using var text = new BoundedXmlTextReader(stream);
        var buffer = new char[64];
        var all = new System.Text.StringBuilder();
        int n;
        while ((n = text.Read(buffer, 0, buffer.Length)) > 0)
        {
            delivered += n;
            all.Append(buffer, 0, n);
        }

        Assert.Equal(string.Concat(parts), all.ToString());
        // What had been passed on when the source was asked for each part: nothing; the tag as far as the value that was still open; then the value, once closed, and the second
        // attribute, which closed in the same part; then the whole.
        Assert.Equal([0L, "<a b=\"".Length, (parts[0] + parts[1]).Length, all.Length], seen.ToArray());
    }

    private sealed class StagedStream(byte[][] parts, Action beforeRead) : Stream
    {
        private int _index;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            beforeRead();
            if (_index >= parts.Length) return 0;
            var part = parts[_index++];
            part.CopyTo(buffer, offset);
            return part.Length;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task The_refusal_reaches_the_caller_of_the_xml_reader_as_it_is_and_is_an_xml_exception()
    {
        using var reader = BoundedXml.CreateReader(new MemoryStream(Xb.Bytes("<a><!DOCTYPE a></a>")), new XmlReaderSettings { Async = true });

        var refused = await Assert.ThrowsAnyAsync<XmlException>(async () => { while (await reader.ReadAsync()) { } });

        Assert.IsType<BoundedXmlException>(refused);
    }

    [Fact]
    public void A_synchronous_xml_reader_is_refused_the_same_way()
    {
        using var reader = BoundedXml.CreateReader(new MemoryStream(Xb.Bytes("<a b=\"" + new string('x', 2 << 20) + "\"/>")));

        var refused = Assert.Throws<BoundedXmlException>(() => { while (reader.Read()) { } });

        Assert.Equal(BoundedXmlError.NodeTooLarge, refused.Error);
    }

    [Fact]
    public void A_text_reader_input_is_bounded_too()
    {
        using var reader = BoundedXml.CreateReader(new StringReader("<a><!--" + new string('x', 2 * 1024 * 1024) + "--></a>"));

        Assert.Throws<BoundedXmlException>(() => { while (reader.Read()) { } });
    }

    [Fact]
    public async Task A_source_that_really_is_asynchronous_is_read_the_same_with_big_and_small_reads()
    {
        var xml = "<a x=\"1\"><!-- c --><b>" + new string('t', 50_000) + "</b><d value=\"QUJD\"/></a>";
        foreach (var chunk in new[] { 1, 7, 4096, 100_000 })
        foreach (var readSize in new[] { 1, 13, 8192, 1 << 20 })
        {
            using var plain = new BoundedXmlTextReader(new YieldingStream(Xb.Bytes(xml), chunk));
            Assert.Equal(xml, await Xb.ReadAllAsync(plain, readSize));

            var sink = new CapturingSink("h");
            using var diverting = new BoundedXmlTextReader(new YieldingStream(Xb.Bytes(xml), chunk), null, Xb.Divert("/a/d/@value", sink.TakeAsync));
            Assert.Equal(xml.Replace("QUJD", "h"), await Xb.ReadAllAsync(diverting, readSize));
            Assert.Equal("ABC"u8.ToArray(), sink.Bytes);
        }
    }

    [Fact]
    public async Task A_dom_that_materialises_text_can_have_it_limited()
    {
        var options = new BoundedXmlOptions { MaxTextBytes = 1000 };
        using var reader = BoundedXml.CreateReader(new MemoryStream(Xb.Bytes("<a>" + new string('t', 5000) + "</a>")), new XmlReaderSettings { Async = true }, options);

        var refused = await Assert.ThrowsAsync<BoundedXmlException>(async () => await System.Xml.Linq.XDocument.LoadAsync(reader, System.Xml.Linq.LoadOptions.None, CancellationToken.None));

        Assert.Equal(BoundedXmlError.TextTooLarge, refused.Error);
    }

    [Fact]
    public async Task The_text_reader_is_usable_on_its_own_for_a_consumer_that_reads_text()
    {
        using var text = BoundedXml_TextReader(Xb.Bytes("<a>x</a>"));

        Assert.Equal("<a>x</a>", await Xb.ReadAllAsync(text));
    }

    private static BoundedXmlTextReader BoundedXml_TextReader(byte[] bytes) => new(new MemoryStream(bytes));
}
