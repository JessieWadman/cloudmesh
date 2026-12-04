using System.Runtime.CompilerServices;
using Xunit;

namespace CloudMesh.Variant.Tests;

/// <summary>
/// Steady-state allocation guarantees. Each path is warmed, then <see cref="GC.GetAllocatedBytesForCurrentThread"/>
/// must not move, so a regression fails the build instead of showing up in a benchmark.
/// </summary>
public class ValueAllocationTests
{
    private const int Batch = 256;
    private static readonly Value[] Buffer = new Value[Batch];

    private record Node(int Number);
    private readonly record struct Point(long X, long Y);
    private readonly record struct Wide(long A, long B, long C);
    private readonly record struct Mixed(Node? A, long Bits);
    private readonly record struct Pair(Node? A, Node? B);
    private static readonly Node A = new(7), B = new(11);
    private static readonly DateTimeOffset Stamp = new(1350, 3, 5, 6, 7, 8, TimeSpan.FromMinutes(-257));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Value Forward<T>(T value) => Value.Create<T>(value);

    private static long Allocated(Func<int, long> kernel)
    {
        for (int i = 0; i < 64; i++) kernel(i);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 16; i++) kernel(i);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static void AssertZero(Func<int, long> kernel) => Assert.Equal(0, Allocated(kernel));

    [Fact]
    public void CreateAndReadInt() => AssertZero(seed =>
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Value.Create(i + seed);
        long sum = 0;
        for (int i = 0; i < Batch; i++) if (Buffer[i].TryGetValue(out int n)) sum += n;
        return sum;
    });

    [Fact]
    public void CreateAndReadSixteenByteStruct() => AssertZero(seed =>
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Value.Create(new Point(i, i + seed));
        long sum = 0;
        for (int i = 0; i < Batch; i++) if (Buffer[i].TryGetValue(out Point p)) sum += p.Y;
        return sum;
    });

    [Fact]
    public void CreateAndReadStructWithOneReference() => AssertZero(seed =>
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Value.Create(new Mixed(A, i + seed));
        long sum = 0;
        for (int i = 0; i < Batch; i++) if (Buffer[i].TryGetValue(out Mixed p)) sum += p.Bits + p.A!.Number;
        return sum;
    });

    [Fact]
    public void CreateAndReadStructWithTwoReferences() => AssertZero(seed =>
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Value.Create(new Pair((i & 1) == 0 ? A : B, A));
        long sum = seed;
        for (int i = 0; i < Batch; i++) if (Buffer[i].TryGetValue(out Pair p)) sum += p.A!.Number + p.B!.Number;
        return sum;
    });

    [Fact]
    public void ForwardAndReadNullableThroughUnconstrainedT() => AssertZero(seed =>
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Forward<int?>((i & 3) == 0 ? null : i + seed);
        long sum = 0;
        for (int i = 0; i < Batch; i++) if (Buffer[i].TryGetValue(out int? n)) sum += n.GetValueOrDefault();
        return sum;
    });

    [Fact]
    public void ForwardAndReadNullableGuidAndDecimal() => AssertZero(seed =>
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = (i & 1) == 0 ? Forward<Guid?>(Guid.Empty) : Forward<decimal?>(i * 1.5m);
        long sum = seed;
        for (int i = 0; i < Batch; i++)
        {
            if (Buffer[i].TryGetValue(out Guid? g)) sum += g.GetValueOrDefault().GetHashCode() & 1;
            if (Buffer[i].TryGetValue(out decimal? d)) sum += (long)d.GetValueOrDefault();
        }
        return sum;
    });

    [Fact]
    public void ForwardAndReadUnlistedNullableStruct() => AssertZero(seed =>
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Forward<Point?>((i & 3) == 0 ? null : new Point(seed, i));
        long sum = 0;
        for (int i = 0; i < Batch; i++) if (Buffer[i].TryGetValue(out Point? p)) sum += p.GetValueOrDefault().Y;
        return sum;
    });

    [Fact]
    public void CreateAndReadDateTimeOffsetAnyOffset() => AssertZero(seed =>
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Value.Create(Stamp);
        long sum = seed;
        for (int i = 0; i < Batch; i++) if (Buffer[i].TryGetValue(out DateTimeOffset v)) sum += v.Ticks & 65535;
        return sum;
    });

    [Fact]
    public void CreateAndReadReference() => AssertZero(seed =>
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Value.Create((i & 1) == 0 ? A : B);
        long sum = seed;
        for (int i = 0; i < Batch; i++) if (Buffer[i].TryGetValue<Node>(out var node)) sum += node.Number;
        return sum;
    });

    [Fact]
    public void EqualityAndHashing() => AssertZero(seed =>
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = (i % 5) switch
        {
            0 => Value.Create(i + seed), 1 => Value.Create(i * 1.5m), 2 => Value.Create(new Point(i, seed)),
            3 => Value.Create(new Pair(A, B)), _ => Value.Create(Stamp)
        };
        long sum = 0;
        for (int i = 0; i < Batch; i++)
        {
            sum += Buffer[i].GetHashCode() & 1;
            if (Buffer[i].Equals(Buffer[(i + 5) % Batch])) sum++;
            if (Buffer[i] == Buffer[i]) sum++;
        }
        return sum;
    });

    [Fact]
    public void ScalarCoercionBetweenKinds() => AssertZero(seed =>
    {
        long sum = 0;
        for (int i = 0; i < Batch; i++)
        {
            if (Value.Create(i + seed).TryCoerce<decimal?>(out var d)) sum += (long)d!.Value;
            if (Value.Create((double)i).TryCoerce<long>(out var l)) sum += l;
            if (Value.Create((byte)(i & 127)).TryCoerce<Int128>(out var w)) sum += (long)w;
        }
        return sum;
    });

#if NET11_0_OR_GREATER
    [Fact]
    public void ConcretePatternMatch() => AssertZero(seed =>
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Value.Create(i + seed);
        long sum = 0;
        for (int i = 0; i < Batch; i++) if (Buffer[i] is int n) sum += n;
        return sum + (Buffer[0] is null ? 1 : 0) + (Buffer[0] is long ? 1 : 0);
    });
#endif

    [Fact]
    public void StructLargerThanSixteenBytesBoxesExactlyOnce()
    {
        var bytes = Allocated(seed =>
        {
            for (int i = 0; i < Batch; i++) Buffer[i] = Value.Create(new Wide(i, seed, i + seed));
            long sum = 0;
            for (int i = 0; i < Batch; i++) if (Buffer[i].TryGetValue(out Wide p)) sum += p.C;
            return sum;
        });

        // Wide is 24 bytes: one 40-byte box per Create, none on read. 16 passes of Batch creates.
        Assert.Equal(16L * Batch * 40, bytes);
    }

    [Fact]
    public void ReadingInlineValueAsObjectBoxesOncePerRead()
    {
        Value v = Value.Create(5);
        for (int i = 0; i < 64; i++) v.TryGetValue<object>(out _);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) v.TryGetValue<object>(out _);
        Assert.Equal(100L * 24, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
