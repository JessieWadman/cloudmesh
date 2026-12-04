using Xunit;

namespace CloudMesh.Variant.Tests;

/// <summary>Edge cases of equality, hashing, segments and conversions that distinguish the two union designs.</summary>
public class ValueEqualityAndEdgeCaseTests
{
    private record Node(int Number);
    private readonly record struct Pair(Node? A, Node? B);

    [Fact]
    public void DecimalScaleDoesNotAffectEqualityOrHash()
    {
        Assert.Equal(Value.Create(1.0m), Value.Create(1.00m));
        Assert.Equal(Value.Create(1.0m).GetHashCode(), Value.Create(1.00m).GetHashCode());
        Assert.NotEqual(Value.Create(1.0m), Value.Create(1.01m));
    }

    [Fact]
    public void SignedZeroAndNaNFollowTheFloatingPointEquality()
    {
        Assert.Equal(Value.Create(0.0), Value.Create(-0.0));
        Assert.Equal(Value.Create(0.0).GetHashCode(), Value.Create(-0.0).GetHashCode());
        Assert.Equal(Value.Create(0f), Value.Create(-0f));
        Assert.Equal(Value.Create(double.NaN), Value.Create(double.NaN));
        Assert.Equal(Value.Create(double.NaN).GetHashCode(), Value.Create(double.NaN).GetHashCode());
        // Bits are preserved even though the values compare equal.
        Assert.True(Value.Create(-0.0).TryGetValue(out double z) && double.IsNegative(z));
    }

    [Fact]
    public void DifferentCaseTypesNeverCompareEqual()
    {
        Assert.NotEqual(Value.Create(1), Value.Create(1L));
        Assert.NotEqual(Value.Create(1), Value.Create(1.0));
        Assert.NotEqual(Value.Create(1), Value.Create("1"));
        Assert.NotEqual(Value.Create(1), default);
        Assert.Equal(default, default(Value));
    }

    [Fact]
    public void InlineAndBoxedValuesAreEqualWithTheSameHash()
    {
        foreach (object boxed in new object[] { 7, 1.5m, 2.5, Guid.NewGuid(), DateTime.UnixEpoch, new DateTimeOffset(1999, 1, 2, 3, 4, 5, TimeSpan.FromMinutes(7)) })
        {
            Value inline = Value.Create((dynamic)boxed);
            Value viaBox = Value.Create(boxed);
            Assert.True(inline.IsInline);
            Assert.False(viaBox.IsInline);
            Assert.True(inline == viaBox && viaBox == inline);
            Assert.Equal(inline.GetHashCode(), viaBox.GetHashCode());
        }
    }

    [Fact]
    public void DateTimeOffsetEqualityComparesTheInstant()
    {
        var utc = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);
        var local = utc.ToOffset(TimeSpan.FromMinutes(13));
        Assert.Equal(Value.Create(utc), Value.Create(local));
        Assert.Equal(Value.Create(utc).GetHashCode(), Value.Create(local).GetHashCode());
        Assert.True(Value.Create(local).TryGetValue(out DateTimeOffset back) && back.EqualsExact(local));
    }

    [Fact]
    public void ReferencesCompareByTheirOwnEquality()
    {
        Assert.Equal(Value.Create(new Node(1)), Value.Create(new Node(1)));
        Assert.NotEqual(Value.Create(new Node(1)), Value.Create(new Node(2)));
        Assert.Equal(Value.Create("a"), Value.Create(new string('a', 1)));
    }

    [Fact]
    public void StructsWithReferencesCompareByContent()
    {
        var node = new Node(3);
        Assert.Equal(Value.Create(new Pair(node, null)), Value.Create(new Pair(node, null)));
        Assert.NotEqual(Value.Create(new Pair(node, null)), Value.Create(new Pair(null, node)));
        Assert.Equal(Value.Create(new Pair(null, null)), Value.Create(new Pair(null, null)));
        Assert.Equal(Value.Create(new Pair(node, null)).GetHashCode(), Value.Create(new Pair(node, null)).GetHashCode());
        Assert.NotEqual(Value.Create(new Pair(node, null)), default);
    }

    [Fact]
    public void TwoReferenceStructWithNullFirstReferenceRoundTrips()
    {
        var node = new Node(9);
        var v = Value.Create(new Pair(null, node));
        Assert.True(v.IsInline && v.HasValue);
        Assert.True(v.TryGetValue(out Pair p) && p.A is null && ReferenceEquals(p.B, node));
        Assert.False(v.TryGetValue(out Node? _));
        Assert.True(v.TryGetValue<object>(out var boxed) && boxed is Pair);
    }

    [Fact]
    public void TwoReferenceStructWhoseReferenceIsABoxedValueIsNotReadAsThatValue()
    {
        var v = Value.Create(new KeyValuePair<object, object>(5, "x"));
        Assert.False(v.TryGetValue(out int _));
        Assert.False(v.TryGetValue(out string? _));
        Assert.False(v.TryGetValue<object[]>(out _));
        Assert.True(v.TryGetValue(out KeyValuePair<object, object> kv) && (int)kv.Key == 5);
    }

    [Fact]
    public void SegmentsKeepTheArrayIdentityAndBounds()
    {
        byte[] bytes = [1, 2, 3, 4];
        var seg = new ArraySegment<byte>(bytes, 1, 2);
        Value v = seg;
        Assert.True(v.TryGetValue(out ArraySegment<byte> back) && back.Array == bytes && back.Offset == 1 && back.Count == 2);
        Assert.False(v.TryGetValue(out byte[]? _));
        Assert.Equal(typeof(ArraySegment<byte>), v.Type);
        Assert.NotEqual(v, Value.Create(bytes));
        Assert.Equal(v, (Value)new ArraySegment<byte>(bytes, 1, 2));
        Assert.NotEqual(v, (Value)new ArraySegment<byte>(bytes, 0, 2));

        Value whole = new ArraySegment<byte>(bytes, 0, 0);
        Assert.True(whole.TryGetValue(out ArraySegment<byte> empty) && empty.Array == bytes && empty.Count == 0);

        char[] chars = ['a', 'b', 'c'];
        Value cv = new ArraySegment<char>(chars, 1, 2);
        Assert.True(cv.TryGetValue(out ArraySegment<char> cb) && cb.Offset == 1 && cb.Count == 2);
        Assert.True(Value.Create(chars).TryGetValue(out char[]? same) && ReferenceEquals(same, chars));
    }

    [Fact]
    public void ToStringRendersTheCarriedValue()
    {
        Assert.Equal("", default(Value).ToString());
        Assert.Equal("hello", Value.Create("hello").ToString());
        Assert.Equal(Guid.Empty.ToString(), Value.Create(Guid.Empty).ToString());
        Assert.Equal(1.50m.ToString(), Value.Create(1.50m).ToString());
        Assert.Equal(new Node(1).ToString(), Value.Create(new Node(1)).ToString());
    }

    [Fact]
    public void ConversionOperatorsRoundTripEveryScalar()
    {
        Value a = 5; Value b = 5L; Value c = (nint)5; Value d = (Half)2; Value e = TimeSpan.FromSeconds(3);
        Value f = new DateOnly(2020, 1, 2); Value g = new TimeOnly(1, 2); Value h = (Int128)9;
        Assert.Equal(5, (int)a); Assert.Equal(5L, (long)b); Assert.Equal((nint)5, (nint)c); Assert.Equal((Half)2, (Half)d);
        Assert.Equal(TimeSpan.FromSeconds(3), (TimeSpan)e); Assert.Equal(new DateOnly(2020, 1, 2), (DateOnly)f);
        Assert.Equal(new TimeOnly(1, 2), (TimeOnly)g); Assert.Equal((Int128)9, (Int128)h);
        Assert.Throws<InvalidCastException>(() => (long)a);
        int? none = null;
        Assert.Null((int?)(Value)none);
    }

    [Fact]
    public void KindAndTypeDescribeBoxedAndInlineValuesAlike()
    {
        Assert.Equal(ValueKind.Int32, Value.Create(1).Kind);
        Assert.Equal(ValueKind.Int32, Value.Create((object)1).Kind);
        Assert.Equal(typeof(int), Value.Create((object)1).Type);
        Assert.Equal(ValueKind.Null, default(Value).Kind);
        Assert.Equal(ValueKind.String, Value.Create("s").Kind);
    }

    [Fact]
    public void ReferenceTypeReadsOfNullFailButTheOrNullReadSucceeds()
    {
        Value none = default;
        Assert.False(none.TryGetValue(out string? _));
        Assert.True(none.TryGetReferenceOrNull<string>(out var s) && s is null);
        Assert.True(none.TryGetValue(out int? n) && n is null);
    }
}
