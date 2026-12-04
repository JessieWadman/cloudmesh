using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Xunit;

namespace CloudMesh.Variant.Tests;

/// <summary>
/// The expression-mapping spike's union checks (its 408 assertions), ported to <see cref="Value"/>: nullable
/// forwarding, arbitrary managed layouts, compacting GC, weak references, odd sizes, identity, typed equality
/// and compiler patterns. Where the spike checked a C# 15 pattern the same check also runs through TryGetValue
/// so net8.0-net10.0 exercise it.
/// </summary>
public class SpikeUnionChecks
{
    private static void Check(bool success, [CallerArgumentExpression(nameof(success))] string? expression = null)
        => Assert.True(success, expression);

    private interface INode { int Number { get; } }
    private record Node(int Number) : INode;
    private sealed record Child(int Number) : Node(Number);
    private readonly record struct Point(long X, long Y);
    private readonly record struct Wide(long A, long B, long C);
    private readonly record struct OneRef(Node? A);
    private readonly record struct ManagedPair(Node? A, Node? B);
    private readonly record struct Mixed(Node? A, long Bits);
    private readonly record struct Nested(OneRef A, ulong Bits);
    private readonly record struct WideManaged(Node? A, Node? B, long C);
    private readonly record struct WiderNullableProbe(decimal A, decimal B);
    private enum Tiny : byte { High = 0xfe }
    private enum OtherTiny : byte { High = 0xfe }
    private enum Signed : long { Min = long.MinValue }
    private enum Unsigned : ulong { Max = ulong.MaxValue }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct LastRef
    {
        [FieldOffset(0)] internal ulong Bits;
        [FieldOffset(8)] internal Node? Ref;
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct Padded { [FieldOffset(0)] internal Node? Ref; }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private unsafe struct NativeAndManaged
    {
        [FieldOffset(0)] internal delegate* managed<int, int> Function;
        [FieldOffset(8)] internal Node? Ref;
    }

    [StructLayout(LayoutKind.Auto)]
    private struct Auto { internal long Bits; internal Node? Ref; }

    [InlineArray(2)] private struct RefArray { private Node? _element0; }
    [InlineArray(3)] private struct Bytes3 { private byte _element0; }
    [InlineArray(7)] private struct Bytes7 { private byte _element0; }
    [InlineArray(9)] private struct Bytes9 { private byte _element0; }
    [InlineArray(15)] private struct Bytes15 { private byte _element0; }
    [InlineArray(16)] private struct Bytes16 { private byte _element0; }
    [InlineArray(17)] private struct Bytes17 { private byte _element0; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Value Forward<T>(T value) => Value.Create<T>(value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Read<T>(in Value v, [MaybeNullWhen(false)] out T value) => v.TryGetValue<T>(out value);

    private static void RoundTrip<T>(T input, ValueKind expectedKind) where T : notnull
    {
        Value v = Forward(input);
        Check(v.IsInline == (typeof(T).IsValueType && Unsafe.SizeOf<T>() <= Value.InlineCapacity));
        Check(v.HasValue && v.Kind == expectedKind && v.Type == input.GetType());
        Check(Read<T>(v, out var output) && EqualityComparer<T>.Default.Equals(input, output));
        Check(v.ToObject() is T obj && EqualityComparer<T>.Default.Equals(input, obj));
        Value previouslyBoxed = Value.Create((object)input);
        Check(!previouslyBoxed.IsInline);
        Check(previouslyBoxed.Kind == v.Kind && previouslyBoxed == v && v == previouslyBoxed);
        Check(previouslyBoxed.GetHashCode() == v.GetHashCode());
    }

    [Fact]
    public void SizeIsThirtyTwoBytes() => Assert.Equal(32, Unsafe.SizeOf<Value>());

    [Fact]
    public void Primitives()
    {
        RoundTrip(false, ValueKind.Boolean); RoundTrip(byte.MaxValue, ValueKind.Byte);
        RoundTrip(sbyte.MinValue, ValueKind.SByte); RoundTrip('￿', ValueKind.Char);
        RoundTrip(short.MinValue, ValueKind.Int16); RoundTrip(ushort.MaxValue, ValueKind.UInt16);
        RoundTrip(int.MinValue, ValueKind.Int32); RoundTrip(uint.MaxValue, ValueKind.UInt32);
        RoundTrip(long.MinValue, ValueKind.Int64); RoundTrip(ulong.MaxValue, ValueKind.UInt64);
        RoundTrip(nint.MinValue, ValueKind.IntPtr); RoundTrip(nuint.MaxValue, ValueKind.UIntPtr);
        RoundTrip(Int128.MinValue + 19, ValueKind.Int128); RoundTrip(UInt128.MaxValue - 7, ValueKind.UInt128);
        RoundTrip(Half.Epsilon, ValueKind.Half); RoundTrip(float.NaN, ValueKind.Single);
        RoundTrip(double.NegativeZero, ValueKind.Double); RoundTrip(decimal.MaxValue, ValueKind.Decimal);
        RoundTrip(new Guid("aabbccdd-eeff-1234-9988-776655443322"), ValueKind.Guid);
        RoundTrip(DateOnly.MinValue, ValueKind.DateOnly); RoundTrip(TimeOnly.MaxValue, ValueKind.TimeOnly);
        RoundTrip(TimeSpan.MinValue, ValueKind.TimeSpan); RoundTrip(DateTime.UnixEpoch, ValueKind.DateTime);
        RoundTrip("value", ValueKind.String); RoundTrip(Tiny.High, ValueKind.Enum);
        RoundTrip(Signed.Min, ValueKind.Enum); RoundTrip(Unsigned.Max, ValueKind.Enum);
        RoundTrip(new Point(42, -3), ValueKind.Struct); RoundTrip(new Wide(13, 14, 15), ValueKind.Struct);
        var tiny = Value.Create(Tiny.High);
        Check(!tiny.TryGetValue(out byte _) && !tiny.TryGetValue(out OtherTiny _));
        Check(tiny.TryGetValue<Enum>(out var e) && e is Tiny.High);
        Check(Value.Create(0.0) == Value.Create(-0.0));
        Check(Value.Create(1.0m) == Value.Create(1.00m));
        Check(Value.Create(1.0m).GetHashCode() == Value.Create(1.00m).GetHashCode());
        Check(Value.Create(-0.0).TryGetValue(out double z) && BitConverter.DoubleToInt64Bits(z) == long.MinValue);
        long nanBits = unchecked((long)0xfff8000000000037);
        Check(Value.Create(BitConverter.Int64BitsToDouble(nanBits)).TryGetValue(out double nan)
            && BitConverter.DoubleToInt64Bits(nan) == nanBits);
        var date = new DateTime(123456789, DateTimeKind.Local);
        Check(Value.Create(date).TryGetValue(out DateTime output) && date.ToBinary() == output.ToBinary());
        foreach (var dateOffset in new[] { DateTimeOffset.MinValue, DateTimeOffset.MaxValue,
            new DateTimeOffset(1400, 3, 5, 6, 7, 8, TimeSpan.FromMinutes(13)).AddTicks(1234),
            new DateTimeOffset(9000, 3, 5, 6, 7, 8, TimeSpan.FromMinutes(-257)),
            DateTimeOffset.UnixEpoch.ToOffset(TimeSpan.FromHours(-14)), DateTimeOffset.UnixEpoch.ToOffset(TimeSpan.FromHours(14)) })
        {
            Check(Value.Create(dateOffset).TryGetValue(out DateTimeOffset actual) && actual.EqualsExact(dateOffset));
            Check(Forward<DateTimeOffset?>(dateOffset).TryGetValue(out DateTimeOffset? maybe) && maybe!.Value.EqualsExact(dateOffset));
            Check(Value.Create(dateOffset).IsInline);
        }
        Check(Unsafe.SizeOf<DateTimeOffset>() <= Value.InlineCapacity);
        Check(Value.Create(17).ToString() == "17");
    }

    private static void Bytes<T>(int size) where T : unmanaged
    {
        Check(Unsafe.SizeOf<T>() == size);
        T input = default;
        var expected = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref input, 1));
        for (int i = 0; i < expected.Length; i++) expected[i] = (byte)(13 * i + 71);
        Value v = Value.Create(input);
        Check(v.IsInline == (size <= Value.InlineCapacity));
        Check(v.TryGetValue<T>(out var output));
        var actual = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref output, 1));
        Check(actual.SequenceEqual(expected));
    }

    [Fact]
    public void OddSizedStructs()
    {
        Bytes<Bytes3>(3); Bytes<Bytes7>(7); Bytes<Bytes9>(9); Bytes<Bytes15>(15); Bytes<Bytes16>(16); Bytes<Bytes17>(17);
    }

    [Fact]
    public void MissingAndNullable()
    {
        int? nil = null, number = 47;
        Node? absentNode = null;
        foreach (Value empty in new Value[] { default, new(), new Value((object?)null), Value.Create((object?)null), new Value(nil),
            Value.Create(nil), Value.Create<int?>(nil), Forward<int?>(nil), Forward<Guid?>(null),
            Value.Create(absentNode), Forward(absentNode), Value.Create<WiderNullableProbe?>(null) })
        {
            Check(!empty.HasValue && empty.ToObject() is null && empty.Type is null && empty.Kind == ValueKind.Null);
            Check(empty.IsNull && empty == default && empty.GetHashCode() == 0);
            Check(empty.TryGetValue(out bool? b) && b is null && !empty.TryGetValue(out bool _));
            Check(Read<int?>(empty, out var n) && n is null && !Read<int>(empty, out _));
            Check(!empty.TryGetValue(out Node? missing) && missing is null);
            Check(empty.TryGetReferenceOrNull<Node>(out var nullableNode) && nullableNode is null);
#if NET11_0_OR_GREATER
            Check(empty is null);
#endif
        }
        Value implicitInt = 47;
        Value implicitNullable = number;
        Value implicitMissing = nil;
        foreach (Value v in new[] { implicitInt, implicitNullable, Value.Create(number),
            Value.Create<int?>(number), Forward(number), new Value(number) })
        {
            Check(v.TryGetValue(out int i) && i == 47 && v.Kind == ValueKind.Int32 && v.Type == typeof(int));
            Check(Read<int?>(v, out var n) && n == 47);
            Check(v.TryGetValue(out int? inferred) && inferred == 47);
            Check(!v.TryGetValue(out long? wrong) && wrong is null);
        }
        Check(!implicitMissing.HasValue);
        Guid g = Guid.NewGuid();
        Check(Forward<Guid?>(g).IsInline && Forward<Guid?>(g).TryGetValue(out Guid? g2) && g2 == g);
        Check(Forward<Point?>(new Point(-1, 7)).TryGetValue(out Point? p) && p == new Point(-1, 7));
        Check(Forward<Wide?>(new Wide(-1, 7, 9)).TryGetValue(out Wide? w) && w == new Wide(-1, 7, 9));
    }

    [Fact]
    public void ReferenceAndPatterns()
    {
        var child = new Child(32);
        Value entity = Forward<Node>(child);
        Value directlyAssigned = new Value(child);
        Check(directlyAssigned.TryGetValue(out Child? matched) && ReferenceEquals(child, matched));
        Check(entity.Kind == ValueKind.Object && entity.Type == typeof(Child));
        Check(ReferenceEquals(child, entity.ToObject()));
        Check(entity.TryGetValue(out INode? node) && ReferenceEquals(child, node));
        Check(entity.TryGetValue(out Child? actual) && ReferenceEquals(child, actual));
        Check(entity.TryGetReferenceOrNull<Node>(out var nullableNode) && ReferenceEquals(child, nullableNode));
        Check(!entity.TryGetReferenceOrNull<string>(out _));
        Value text = new Value("sample");
        Check(text.TryGetValue(out string? s) && s == "sample");
        var array = new[] { "a" };
        Check(ReferenceEquals(Value.Create(array).ToObject(), array));
        var point = Value.Create(new Point(1, 2));
        Check(point.TryGetValue(out Point pp) && pp is { X: 1, Y: 2 });
        Check(point.TryGetValue<IEquatable<Point>>(out var eq) && eq.Equals(new Point(1, 2)));
        Check(!point.TryGetValue(out IFormattable? _));
        object alreadyBoxed = 9001;
        Value reused = Value.Create(alreadyBoxed);
        Check(ReferenceEquals(reused.ToObject(), alreadyBoxed) && reused.TryGetValue(out int i) && i == 9001);
        Check(reused.TryGetValue(out int? nullable) && nullable == 9001);
        Check(Value.Create(9001).Equals((object)reused));
        Check(!Value.Create(9001).Equals(alreadyBoxed));
        Check(Forward(null as object).IsNull);
        Check(Value.Create(new Value(3)).TryGetValue(out Value nested) && nested.TryGetValue(out int k) && k == 3);
#if NET11_0_OR_GREATER
        Check(directlyAssigned is Child);
        Check(entity is Child { Number: 32 });
        Check(text is string s2 && s2 == "sample");
        Check(point is Point { X: 1, Y: 2 });
        IUnion erased = point;
        Check(erased is { Value: Point { X: 1, Y: 2 } });
        Check(erased is Value concrete && concrete.TryGetValue(out Point pt) && pt.Y == 2);
        Check(reused is int j && j == 9001);
        Check(Forward(null as object) is null);
        Check(Value.Create(new Value(3)).TryGetValue(out Value nested2) && nested2 is int k2 && k2 == 3);
#endif
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Value[] GcRoots()
    {
        Node a = new(1001), b = new(1002);
        RefArray refs = default; refs[0] = a; refs[1] = b;
        return [Value.Create(new OneRef(a)), Value.Create(new Mixed(a, long.MinValue)),
            Value.Create(new LastRef { Ref = b, Bits = ulong.MaxValue - 6 }), Value.Create(new ManagedPair(a, b)),
            Value.Create(refs), Value.Create(new Nested(new OneRef(b), 800)), Value.Create(new Padded { Ref = b }),
            Value.Create(new Auto { Ref = a, Bits = -29 }), Forward<ManagedPair?>(new(a, b)),
            Value.Create(new WideManaged(a, b, 33)), Value.Create(new ManagedPair(null, null))];
    }

    [Fact]
    public void MovingGc()
    {
        var roots = GcRoots();
        for (int round = 0; round < 3; round++)
        {
            for (int i = 0; i < 2048; i++) GC.KeepAlive(new byte[127 + (i & 255)]);
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            Check(roots[0].TryGetValue(out OneRef one) && one.A?.Number == 1001);
            Check(roots[1].TryGetValue(out Mixed mixed) && ReferenceEquals(mixed.A, one.A) && mixed.Bits == long.MinValue);
            Check(roots[2].TryGetValue(out LastRef last) && last.Ref?.Number == 1002 && last.Bits == ulong.MaxValue - 6);
            Check(roots[3].TryGetValue(out ManagedPair pair) && ReferenceEquals(pair.A, one.A) && ReferenceEquals(pair.B, last.Ref));
            Check(roots[4].TryGetValue(out RefArray arr) && ReferenceEquals(arr[0], one.A) && ReferenceEquals(arr[1], last.Ref));
            Check(roots[5].TryGetValue(out Nested nested) && ReferenceEquals(nested.A.A, last.Ref) && nested.Bits == 800);
            Check(roots[6].TryGetValue(out Padded padded) && ReferenceEquals(padded.Ref, last.Ref));
            Check(roots[7].TryGetValue(out Auto auto) && ReferenceEquals(auto.Ref, one.A) && auto.Bits == -29);
            Check(roots[8].TryGetValue(out ManagedPair? nullable) && nullable == pair);
            Check(roots[9].TryGetValue(out WideManaged wide) && wide.C == 33 && ReferenceEquals(wide.B, last.Ref));
            Check(roots[10].HasValue && roots[10].TryGetValue(out ManagedPair nulls) && nulls == default);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Value Value, WeakReference<Node> A, WeakReference<Node> B) OnlyOwner()
    {
        Node a = new(25), b = new(26);
        return (Value.Create(new ManagedPair(a, b)), new WeakReference<Node>(a), new WeakReference<Node>(b));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Value Value, WeakReference<Node> A) OnlyOwnerOfOne()
    {
        Node a = new(27);
        return (Value.Create(new Mixed(a, 5)), new WeakReference<Node>(a));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Node> DroppedPair()
    {
        Node a = new(28);
        _ = Value.Create(new ManagedPair(a, null));
        return new WeakReference<Node>(a);
    }

    private static int Twice(int x) => 2 * x;

    [Fact]
    public unsafe void OtherManagedLayouts()
    {
        var owner = OnlyOwner();
        var single = OnlyOwnerOfOne();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        Check(owner.Value.IsInline && owner.Value.TryGetValue(out ManagedPair pair)
            && owner.A.TryGetTarget(out var a) && owner.B.TryGetTarget(out var b)
            && ReferenceEquals(a, pair.A) && ReferenceEquals(b, pair.B));
        Check(single.Value.TryGetValue(out Mixed mixed) && single.A.TryGetTarget(out var sa) && ReferenceEquals(sa, mixed.A));
        // A Value keeps its references alive, and releases them once it is gone.
        var dropped = DroppedPair();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        Check(!dropped.TryGetTarget(out _));
        byte[] source = [12, 13, 14, 15, 16];
        ReadOnlyMemory<byte> slice = source.AsMemory(1, 3);
        Value memory = Value.Create(slice);
        Check(memory.IsInline && memory.TryGetValue(out ReadOnlyMemory<byte> read) && read.Equals(slice));
        Value refs = Value.Create(new KeyValuePair<string, string>("first", "second"));
        Check(refs.IsInline && refs.TryGetValue(out KeyValuePair<string, string> kv) && kv.Key == "first" && kv.Value == "second");
        Node n = new(71);
        Value fn = Value.Create(new NativeAndManaged { Function = &Twice, Ref = n });
        Check(fn.IsInline && fn.TryGetValue(out NativeAndManaged p) && p.Function(21) == 42 && ReferenceEquals(p.Ref, n));
    }

    [Fact]
    public void InlineReferenceStructsAreNotMistakenForReferences()
    {
        // A two-reference struct keeps its references in the object slots; they must never read as a payload.
        var node = new Node(5);
        Value pair = Value.Create(new ManagedPair(node, node));
        Check(pair.IsInline && !pair.TryGetValue(out Node? _) && !pair.TryGetValue<int>(out _) && pair.TryGetValue<object>(out var boxed) && boxed is ManagedPair);
    }
}
