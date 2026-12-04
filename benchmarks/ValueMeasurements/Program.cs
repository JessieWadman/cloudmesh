using System.Diagnostics;
using System.Runtime.CompilerServices;
using CloudMesh.Variant;

// Same workload as the expression-mapping spike's Checks/Measurements.cs, written against Value.
// Run: dotnet run -c Release --project benchmarks/ValueMeasurements -- [--bench] [--no-assert]
// Use DOTNET_TieredCompilation=0 for comparable numbers. Rows that need APIs a given build lacks are
// compiled out with the HAS_* symbols, so the identical file runs against old and new Value.
internal static class Program
{
    private interface INode { int Number { get; } }
    private record Node(int Number) : INode;
    private readonly record struct Point(long X, long Y);
    private readonly record struct Wide(long A, long B, long C);
    private readonly record struct ManagedPair(Node? A, Node? B);
    private readonly record struct Mixed(Node? A, long Bits);

    private const int Batch = 512;
    private static readonly Value[] Buffer = new Value[Batch];
    private static readonly Value[] Numbers = new Value[Batch];
    private static readonly Value[] Points = new Value[Batch];
    private static readonly object?[] Escaped = new object?[Batch];
    private static readonly Node A = new(7), B = new(11);
    private static readonly DateTimeOffset Stamp = new(1350, 3, 5, 6, 7, 8, TimeSpan.FromMinutes(-257));
    private static readonly Guid GuidA = new("7dbdd78f-4bb3-4f91-a2d5-28d39453df42");
    private static readonly Guid GuidB = new("c01c913f-b115-406a-a0ff-2ad0d822ba91");
    private static long _sink;
    private static bool _assert = true;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Value Forward<T>(T value) => Value.Create<T>(value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Read<T>(in Value v, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T value) => v.TryGetValue<T>(out value);

    private static void Main(string[] args)
    {
        bool bench = args.Contains("--bench");
        _assert = !args.Contains("--no-assert");
        Console.WriteLine($"{System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription} | {Unsafe.SizeOf<Value>()}-byte Value");
        for (int i = 0; i < Batch; i++)
        {
            Numbers[i] = Value.Create(i + 10000);
            Points[i] = Value.Create(new Point(i + 1, i + 2));
        }
        if (bench) Console.WriteLine("Median ns/op     B/op   operation (one stored or inspected item)");
        Measure("Create + read int", Ints, true, bench);
        Measure("Create + read Point (16 bytes)", PointValues, true, bench);
        Measure("Create + read mixed struct (ref + long)", MixedValues, true, bench);
        Measure("Create + read two-reference struct", ReferencePairs, true, bench);
        if (Environment.GetEnvironmentVariable("VALUE_SPLIT") is not null)
        {
            Measure("  create only mixed", CreateMixed, true, bench);
            for (int i = 0; i < Batch; i++) Buffer[i] = Value.Create(new Mixed(A, i));
            Measure("  read only mixed", ReadMixed, true, bench);
        }
        Measure("Forward + read int? through T", NullableValues, true, bench);
        Measure("Create + read DateTimeOffset", DateOffsets, true, bench);
        Measure("Forward + read Guid? through T", NullableGuids, true, bench);
        Measure("Create + read class reference", ClassValues, true, bench);
        Measure("Concrete int pattern on prepared values", IntPattern, true, bench);
        Measure("Concrete custom Point pattern on prepared values", PointPattern, false, bench);
        Measure("Value.ToObject into object array (boxing)", EscapingValue, false, bench);
        Measure("Create + read 24-byte struct", WideValues, false, bench);
        Measure("Unlisted nullable struct through unconstrained T", NullablePoints, true, bench);
#if HAS_EQ
        Measure("Equals int (prepared)", EqualsInt, true, bench);
        Measure("GetHashCode decimal (prepared)", HashDecimal, true, bench);
        Measure("Equals Point (prepared)", EqualsPoint, true, bench);
        Measure("TryCoerce int -> decimal?", CoerceInts, true, bench);
#endif
        Console.WriteLine("Done.");
        GC.KeepAlive(_sink);
    }

    private static void Measure(string name, Func<int, long> kernel, bool expectZero, bool bench)
    {
        for (int i = 0; i < 32; i++) _sink += kernel(10000 + i);
        int passes = bench ? 512 : 12;
        int repetitions = bench ? 7 : 1;
        var times = new double[repetitions];
        long allocations = 0;
        for (int r = 0; r < repetitions; r++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            long sum = 0;
            for (int i = 0; i < passes; i++) sum += kernel(i + 10000);
            long elapsed = Stopwatch.GetTimestamp() - start;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (_assert && expectZero && bytes != 0) throw new InvalidOperationException($"{name} allocated {bytes} bytes");
            _sink += sum;
            allocations += bytes;
            times[r] = elapsed * (1_000_000_000.0 / Stopwatch.Frequency) / (Batch * passes);
        }
        if (!bench) return;
        Array.Sort(times);
        Console.WriteLine($"{times[repetitions / 2],12:F2} {allocations / (double)(Batch * passes * repetitions),8:F2}   {name}");
    }

    private static long Ints(int seed)
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Value.Create(i + seed);
        long sum = 0;
        for (int i = 0; i < Batch; i++) if (Buffer[i].TryGetValue<int>(out int n)) sum += n;
        return sum;
    }

    private static long PointValues(int seed)
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Value.Create(new Point(i, i + seed));
        long sum = 0;
        for (int i = 0; i < Batch; i++) if (Buffer[i].TryGetValue<Point>(out Point p)) sum += p.Y;
        return sum;
    }

    private static long MixedValues(int seed)
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Value.Create(new Mixed(A, i + seed));
        long sum = 0;
        for (int i = 0; i < Batch; i++) if (Buffer[i].TryGetValue<Mixed>(out Mixed p)) sum += p.Bits + p.A!.Number;
        return sum;
    }

    private static long CreateMixed(int seed)
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Value.Create(new Mixed(A, i + seed));
        return seed;
    }

    private static long ReadMixed(int seed)
    {
        long sum = 0;
        for (int i = 0; i < Batch; i++) if (Buffer[i].TryGetValue<Mixed>(out Mixed p)) sum += p.Bits + p.A!.Number;
        return sum;
    }

    private static long ReferencePairs(int seed)
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Value.Create(new ManagedPair((i & 1) == 0 ? A : B, A));
        long sum = seed;
        for (int i = 0; i < Batch; i++) if (Buffer[i].TryGetValue<ManagedPair>(out ManagedPair p)) sum += p.A!.Number + p.B!.Number;
        return sum;
    }

    private static long NullableValues(int seed)
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Forward<int?>((i & 3) == 0 ? null : i + seed);
        long sum = 0;
        for (int i = 0; i < Batch; i++) if (Read<int?>(in Buffer[i], out int? n)) sum += n.GetValueOrDefault();
        return sum;
    }

    private static long DateOffsets(int seed)
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Value.Create(Stamp);
        long sum = seed;
        for (int i = 0; i < Batch; i++) if (Buffer[i].TryGetValue<DateTimeOffset>(out DateTimeOffset v)) sum += v.Ticks & 65535;
        return sum;
    }

    private static long NullableGuids(int seed)
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Forward<Guid?>((i & 1) == 0 ? GuidA : GuidB);
        long sum = seed;
        for (int i = 0; i < Batch; i++) if (Read<Guid?>(in Buffer[i], out Guid? g)) sum += g.GetValueOrDefault().GetHashCode();
        return sum;
    }

    private static long NullablePoints(int seed)
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Forward<Point?>((i & 3) == 0 ? null : new Point(seed, i));
        long sum = 0;
        for (int i = 0; i < Batch; i++) if (Read<Point?>(in Buffer[i], out var p)) sum += p.GetValueOrDefault().Y;
        return sum;
    }

    private static long ClassValues(int seed)
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Value.Create((i & 1) == 0 ? A : B);
        long sum = seed;
        for (int i = 0; i < Batch; i++) if (Buffer[i].TryGetValue<Node>(out var value)) sum += value.Number;
        return sum;
    }

    private static long IntPattern(int seed)
    {
        long sum = seed;
#if NET11_0_OR_GREATER
        for (int i = 0; i < Batch; i++) if (Numbers[i] is int value) sum += value;
#else
        for (int i = 0; i < Batch; i++) if (Numbers[i].TryGetValue<int>(out int value)) sum += value;
#endif
        return sum;
    }

    private static long PointPattern(int seed)
    {
        long sum = seed;
#if NET11_0_OR_GREATER
        for (int i = 0; i < Batch; i++) if (Points[i] is Point value) sum += value.Y;
#else
        for (int i = 0; i < Batch; i++) if (Points[i].TryGetValue<Point>(out Point value)) sum += value.Y;
#endif
        return sum;
    }

    private static long EscapingValue(int seed)
    {
        long sum = seed;
        for (int i = 0; i < Batch; i++)
        {
            Numbers[i].TryGetValue<object>(out var obj);
            Escaped[i] = obj;
            if (obj is int n) sum += n;
        }
        return sum;
    }

    private static long WideValues(int seed)
    {
        for (int i = 0; i < Batch; i++) Buffer[i] = Value.Create(new Wide(i, seed, i + seed));
        long sum = 0;
        for (int i = 0; i < Batch; i++) if (Buffer[i].TryGetValue<Wide>(out Wide p)) sum += p.C;
        return sum;
    }

#if HAS_EQ
    private static readonly Value[] Decimals = Enumerable.Range(0, Batch).Select(i => Value.Create(i * 1.5m)).ToArray();

    private static long EqualsInt(int seed)
    {
        long sum = seed;
        for (int i = 0; i < Batch; i++) if (Numbers[i].Equals(Numbers[(i + 1) & (Batch - 1)])) sum++;
        return sum;
    }

    private static long HashDecimal(int seed)
    {
        long sum = seed;
        for (int i = 0; i < Batch; i++) sum += Decimals[i].GetHashCode();
        return sum;
    }

    private static long EqualsPoint(int seed)
    {
        long sum = seed;
        for (int i = 0; i < Batch; i++) if (Points[i].Equals(Points[(i + 1) & (Batch - 1)])) sum++;
        return sum;
    }

    private static long CoerceInts(int seed)
    {
        long sum = seed;
        for (int i = 0; i < Batch; i++) if (Numbers[i].TryCoerce<decimal?>(out var d)) sum += (long)d!.Value;
        return sum;
    }
#endif
}
