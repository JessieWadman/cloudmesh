using System.Globalization;
using System.Numerics;
using Xunit;

namespace CloudMesh.Variant.Tests;

/// <summary>Invariant, allocation-free scalar coercion (<see cref="Value.TryCoerce{T}"/>), ported from the spike's tests.</summary>
public class CoercionTests
{
    public sealed record NumericCase(string Name, Value Value, Func<Value, bool> Check)
    {
        public override string ToString() => Name;
    }

    private static NumericCase Number<T>() where T : struct, INumber<T>
    {
        var expected = T.CreateChecked(42);
        return new(typeof(T).Name, Value.Create(expected), v => v.TryCoerce<T>(out var result) && result == expected);
    }

    private static NumericCase[] Numbers =>
    [
        Number<sbyte>(), Number<byte>(), Number<short>(), Number<ushort>(), Number<int>(), Number<uint>(),
        Number<long>(), Number<ulong>(), Number<nint>(), Number<nuint>(), Number<Int128>(), Number<UInt128>(),
        Number<Half>(), Number<float>(), Number<double>(), Number<decimal>()
    ];

    public static TheoryData<string, string> NumericPairs()
    {
        var data = new TheoryData<string, string>();
        foreach (var source in Numbers)
            foreach (var target in Numbers)
                data.Add(source.Name, target.Name);
        return data;
    }

    [Theory]
    [MemberData(nameof(NumericPairs))]
    public void NumericMatrix(string source, string target)
    {
        var s = Numbers.Single(n => n.Name == source);
        var t = Numbers.Single(n => n.Name == target);
        Assert.True(t.Check(s.Value));
    }

    [Theory]
    [InlineData("0012", true, 12)]
    [InlineData("bad", false, 0)]
    [InlineData("1,234", false, 0)]
    [InlineData("1.9", false, 0)]
    [InlineData("2147483648", false, 0)]
    [InlineData(" -42 ", true, -42)]
    public void IntegerText(string text, bool expected, int value)
    {
        bool ok = Value.Create(text).TryCoerce<int>(out var n);
        Assert.Equal(expected, ok);
        Assert.Equal(value, n);
    }

    [Fact]
    public void NullSuccessIsDistinctFromConversionFailure()
    {
        Value nil = default;
        Assert.True(nil.TryCoerce<int?>(out var optional));
        Assert.Null(optional);
        Assert.False(nil.TryCoerce<int>(out var required));
        Assert.Equal(0, required);
        Assert.True(nil.TryCoerce<CoercionTests>(out var reference));
        Assert.Null(reference);
        Assert.False(Value.Create("bad").TryCoerce<int?>(out optional));
        Assert.Null(optional);
        Assert.True(Value.Create("12").TryCoerce<int?>(out optional));
        Assert.Equal(12, optional);
    }

    [Fact]
    public void NarrowingChecksMagnitudeAndFraction()
    {
        Assert.True(Value.Create(12.0m).TryCoerce<int>(out var n));
        Assert.Equal(12, n);
        Assert.False(Value.Create(12.5m).TryCoerce<int>(out n));
        Assert.Equal(0, n);
        Assert.False(Value.Create(-0.2).TryCoerce<uint>(out _));
        Assert.False(Value.Create(256).TryCoerce<byte>(out _));
        Assert.False(Value.Create(-1L).TryCoerce<ulong>(out _));
        Assert.False(Value.Create(UInt128.MaxValue).TryCoerce<Int128>(out _));
        Assert.False(Value.Create(9223372036854775808d).TryCoerce<long>(out _));
        Assert.False(Value.Create(double.MaxValue).TryCoerce<float>(out _));
        Assert.False(Value.Create(double.NaN).TryCoerce<int>(out _));
        Assert.False(Value.Create(double.PositiveInfinity).TryCoerce<decimal>(out _));
    }

    [Fact]
    public void InvariantParsingAndFormatting()
    {
        var saved = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("sv-SE");
        try
        {
            Assert.False(Value.Create("1,25").TryCoerce<decimal>(out _));
            Assert.True(Value.Create("1.25").TryCoerce<decimal>(out var n));
            Assert.Equal(1.25m, n);
            Assert.True(Value.Create(n).TryCoerce<string>(out var s));
            Assert.Equal("1.25", s);
            Assert.True(Value.Create("1e2").TryCoerce<double>(out var d));
            Assert.Equal(100, d);
            Assert.True(Value.Create("TRUE").TryCoerce<bool>(out var flag));
            Assert.True(flag);
            Assert.True(Value.Create(" ").TryCoerce<char>(out var space));
            Assert.Equal(' ', space);
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public void IsoScalarsRoundTripWithoutUsingLocalTime()
    {
        var dto = new DateTimeOffset(1400, 7, 9, 10, 11, 12, TimeSpan.FromMinutes(-257)).AddTicks(1234567);
        Assert.True(Value.Create(dto).TryCoerce<string>(out var s));
        Assert.True(Value.Create(s).TryCoerce<DateTimeOffset?>(out var back));
        Assert.True(back!.Value.EqualsExact(dto));
        Assert.True(Value.Create("2024-02-29T18:20:00Z").TryCoerce<DateTimeOffset>(out var z));
        Assert.Equal(TimeSpan.Zero, z.Offset);
        Assert.False(Value.Create("2024-02-29T18:20:00").TryCoerce<DateTimeOffset>(out _));
        Assert.False(Value.Create("2023-02-29").TryCoerce<DateOnly>(out _));
        Assert.True(Value.Create("2024-02-29").TryCoerce<DateOnly>(out var date));
        Assert.Equal(29, date.Day);
        Assert.True(Value.Create(date).TryCoerce<DateTime>(out var dt));
        Assert.Equal(DateTimeKind.Unspecified, dt.Kind);
        Assert.False(Value.Create(dt).TryCoerce<DateTimeOffset>(out _));
        Assert.True(Value.Create(dto).TryCoerce<DateTime>(out var utc));
        Assert.Equal(dto.UtcDateTime, utc);
        Assert.True(Value.Create("10:20").TryCoerce<TimeOnly>(out var t));
        Assert.True(Value.Create(t).TryCoerce<TimeSpan>(out var ts));
        Assert.Equal(new TimeSpan(10, 20, 0), ts);
        Assert.False(Value.Create(TimeSpan.FromDays(1)).TryCoerce<TimeOnly>(out _));
        var g = Guid.NewGuid();
        Assert.True(Value.Create(g.ToString()).TryCoerce<Guid?>(out var id));
        Assert.Equal(g, id);
    }

    private readonly record struct Payload(string? Name, long Number);

    [Fact]
    public void AssignabilityAndCustomStructIdentity()
    {
        var list = new List<string>();
        Assert.True(Value.Create(list).TryCoerce<IList<string>>(out var same));
        Assert.Same(list, same);
        var p = new Payload("p", 23);
        var v = Value.Create(p);
        Assert.True(v.IsInline);
        Assert.True(v.TryCoerce<Payload?>(out var payload));
        Assert.Equal(p, payload);
        Assert.False(v.TryCoerce<int>(out _));
        Assert.False(v.TryCoerce<string>(out _));
        Assert.False(Value.Create("0007").TryGetValue<int>(out _));
    }

    [Fact]
    public void NoSteadyStateAllocationsForNumericAndNullableConversion()
    {
        Value source = Value.Create(12345);
        long sum = 0;
        for (var i = 0; i < 1000; i++)
            if (source.TryCoerce<decimal?>(out var d))
                sum += (long)d!.Value;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10000; i++)
            if (source.TryCoerce<decimal?>(out var d))
                sum += (long)d!.Value;
        var used = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(11000L * 12345, sum);
        Assert.Equal(0, used);
    }

    [Fact]
    public void NullSourceCoercionDoesNotBoxTargetDefaults()
    {
        static bool CheckTargets(in Value source)
        {
            var required = source.TryCoerce<KeyValuePair<string, int>>(out var pair);
            var optional = source.TryCoerce<KeyValuePair<string, int>?>(out var nullablePair);
            var reference = source.TryCoerce<List<string>>(out var list);
            return !required && pair.Key is null && pair.Value == 0
                   && optional && !nullablePair.HasValue && reference && list is null;
        }

        Value empty = default;
        for (var i = 0; i < 1_000; i++) CheckTargets(in empty);
        var correct = 0;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10_000; i++)
        {
            if (CheckTargets(in empty)) correct++;
        }

        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(10_000, correct);
        Assert.Equal(0, bytes);
    }

    [Fact]
    public void DirtyNumericRowsRejectOverflowWithoutAllocatingExceptions()
    {
        Value tooWide = Value.Create(ulong.MaxValue), roundedUp = Value.Create(9223372036854775808d);
        Value tooLargeForDecimal = Value.Create(UInt128.MaxValue);
        var failures = 0;
        for (var batch = 0; batch < 2; batch++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 10_000; i++)
            {
                if (!tooWide.TryCoerce<int>(out _)) failures++;
                if (!roundedUp.TryCoerce<long>(out _)) failures++;
                if (!tooLargeForDecimal.TryCoerce<decimal>(out _)) failures++;
            }

            var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (batch == 1) Assert.Equal(0, bytes);
        }

        Assert.Equal(60_000, failures);
    }

    [Fact]
    public void IntegerBoundsUseTheSourcePrecision()
    {
        const double two63 = 9223372036854775808d;
        Assert.True(Value.Create(-two63).TryCoerce<long>(out var signed));
        Assert.Equal(long.MinValue, signed);
        Assert.False(Value.Create(Math.BitDecrement(-two63)).TryCoerce<long>(out _));
        Assert.True(Value.Create(Math.BitDecrement(two63)).TryCoerce<long>(out signed));
        Assert.Equal(9223372036854774784L, signed);
        Assert.True(Value.Create((Int128)decimal.MaxValue).TryCoerce<decimal>(out var money));
        Assert.Equal(decimal.MaxValue, money);
        Assert.False(Value.Create((Int128)decimal.MaxValue + 1).TryCoerce<decimal>(out _));
        Assert.False(Value.Create(-1m).TryCoerce<UInt128>(out _));
    }
}
