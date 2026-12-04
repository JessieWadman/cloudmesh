using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[assembly: InternalsVisibleTo("CloudMesh.Variant.Tests")]

namespace CloudMesh.Variant;

/// <summary>The category of the value held by a <see cref="Value"/>.</summary>
public enum ValueKind : byte
{
    Null, Boolean, Byte, SByte, Char, Int16, UInt16, Int32, UInt32, Int64, UInt64,
    IntPtr, UIntPtr, Int128, UInt128, Half, Single, Double, Decimal, Guid,
    DateOnly, TimeOnly, TimeSpan, DateTime, DateTimeOffset, String, Enum, Struct, Object
}

/// <summary>
/// A boxing-free discriminated union that carries any common value type (or any reference) in a fixed-size,
/// 32-byte struct: two object slots plus a 16-byte scalar buffer.
/// </summary>
/// <remarks>
/// <para>
/// Storing a value type as <see cref="object"/> boxes it. <see cref="Value"/> instead keeps primitives, enums,
/// <see cref="Guid"/>, <see cref="decimal"/>, <see cref="DateTime"/>, <see cref="DateTimeOffset"/> (any offset, any date),
/// and every other struct of up to 16 bytes inline, including structs holding one or two object references.
/// Reference types are held as-is, so object identity is kept. Structs larger than 16 bytes box once on entry.
/// </para>
/// <para>
/// Layout: <c>_object</c> is the payload itself (reference types, boxed values, arrays of an
/// <see cref="ArraySegment{T}"/>) or the type flag of an inline case. <c>_second</c> is the GC-tracked slot for
/// the references of an inline struct. <c>_union</c> holds the scalar bits. A struct with two references uses
/// <c>_object</c> and <c>_second</c> for them and records its type id and a marker in the scalar buffer.
/// All reference slots are ordinary managed fields, so the GC always sees and relocates them.
/// </para>
/// <para>
/// Equality and hashing are typed: a stored <c>1.0m</c> equals <c>1.00m</c>, <c>0.0</c> equals <c>-0.0</c>, and an inline
/// value equals the same value held boxed. A stored <c>int</c> never equals a stored <c>long</c>.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public readonly partial struct Value : IEquatable<Value>
{
    /// <summary>The largest struct, in bytes, that is stored inline.</summary>
    public const int InlineCapacity = 16;

    // Stored in Union.High when _object/_second hold the two references of a struct, never by any other case.
    private const ulong TwoRefMarker = 0x9E3779B97F4A7C15UL;

    // Stands in for a null first reference of a two-reference struct, so _object is non-null for every present value.
    private static class Sentinel
    {
        internal static readonly object NullFirstReference = new();
    }

    internal readonly object? _object;
    internal readonly object? _second;
    internal readonly Union _union;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Value(object? tag, object? second, Union union)
    {
        _object = tag;
        _second = second;
        _union = union;
    }

    /// <summary>
    /// Wraps a reference (or an already boxed value) directly and keeps its identity. Prefer the typed constructors or
    /// <see cref="Create{T}(T)"/> for value types so they are stored inline.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Value(object? value)
    {
        _object = value;
        _second = null;
        _union = default;
    }

    /// <summary>Creates a value from an object. A boxed value type is kept as that box.</summary>
    public static Value Create(object? value) => new(value);

    /// <summary>Gets whether this <see cref="Value"/> stores <see langword="null"/>.</summary>
    public bool IsNull => _object is null;

    /// <summary>Gets whether a non-<see langword="null"/> value is stored.</summary>
    public bool HasValue
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _object is not null;
    }

    /// <summary>True when the stored value occupies this struct's own slots (no heap object holds it).</summary>
    public bool IsInline => TryGetFlag(out _);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsTwoReference() => _union.High == TwoRefMarker && _object is not null and not TypeFlag;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryGetFlag([NotNullWhen(true)] out TypeFlag? flag)
    {
        if (_object is TypeFlag f)
        {
            flag = f;
            return true;
        }
        if (_union.High == TwoRefMarker && _object is not null)
        {
            flag = FlagRegistry.Get((int)_union.Low);
            return true;
        }
        flag = null;
        return false;
    }

    private bool IsSegmentArray => _union.Low != 0 && _union.High != TwoRefMarker && _object is byte[] or char[];

    /// <summary>
    /// Gets the runtime <see cref="System.Type"/> of the stored value, or <see langword="null"/> when the value is
    /// <see langword="null"/>. Inline value types report their real type.
    /// </summary>
    public readonly Type? Type
    {
        get
        {
            if (_object is null) return null;
            if (TryGetFlag(out var flag)) return flag.Type;
            if (IsSegmentArray) return _object is byte[] ? typeof(ArraySegment<byte>) : typeof(ArraySegment<char>);
            return _object.GetType();
        }
    }

    /// <summary>Gets the category of the stored value.</summary>
    public ValueKind Kind
    {
        get
        {
            if (_object is null) return ValueKind.Null;
            if (TryGetFlag(out var flag)) return flag.Kind;
            return Classify(Type!);
        }
    }

    /// <summary>Gets the stored value as an <see cref="object"/>. Inline value types are boxed.</summary>
    public object? ToObject() => TryGetValue<object>(out var boxed) ? boxed : null;

    /// <summary>Renders the carried value's own <see cref="object.ToString"/>, never the wrapper's type name.</summary>
    public override string ToString()
    {
        if (_object is null) return string.Empty;
        if (TryGetFlag(out var flag)) return flag.Format(in this) ?? string.Empty;
        return _object.ToString() ?? string.Empty;
    }

    #region Equality

    /// <summary>Typed equality: same case type and equal payload (by the payload's own equality), whether inline or boxed.</summary>
    public bool Equals(Value other)
    {
        if (TryGetFlag(out var mine)) return mine.Equal(in this, in other);
        if (other.TryGetFlag(out var theirs)) return theirs.Equal(in other, in this);
        return PlainEquals(in other);
    }

    private bool PlainEquals(in Value other)
    {
        if (ReferenceEquals(_object, other._object)) return _union.Low == other._union.Low;
        if (_object is null || other._object is null || _union.Low != other._union.Low) return false;
        return _object.GetType() == other._object.GetType() && _object.Equals(other._object);
    }

    public override bool Equals(object? obj) => obj is Value other && Equals(other);

    // With an object union case, C# can otherwise prefer converting a reference to Value for Equals(Value)
    // over calling the inherited Equals(object) slot.
    public bool Equals<T>(T? obj) where T : class => obj is Value other && Equals(other);

    public override int GetHashCode()
    {
        if (_object is null) return 0;
        if (TryGetFlag(out var flag)) return flag.Hash(in this);
        return _union.Low == 0 ? _object.GetHashCode() : HashCode.Combine(_object.GetHashCode(), _union.Low);
    }

    public static bool operator ==(Value left, Value right) => left.Equals(right);
    public static bool operator !=(Value left, Value right) => !left.Equals(right);

    #endregion

    [DoesNotReturn]
    private static void ThrowInvalidCast() => throw new InvalidCastException();

    [DoesNotReturn]
    private static void ThrowArgumentNull(string paramName) => throw new ArgumentNullException(paramName);

    #region ArraySegment
    public Value(ArraySegment<byte> segment)
    {
        if (segment.Array is null) ThrowArgumentNull(nameof(segment));
        _object = segment.Array;
        _second = null;
        _union = SegmentBits(segment.Offset, segment.Count);
    }

    public Value(ArraySegment<char> segment)
    {
        if (segment.Array is null) ThrowArgumentNull(nameof(segment));
        _object = segment.Array;
        _second = null;
        _union = SegmentBits(segment.Offset, segment.Count);
    }

    // Offset in the low half, count in the high half; (0, 0) is ulong.MaxValue so a segment is never all-zero.
    private static Union SegmentBits(int offset, int count)
        => new() { Low = offset == 0 && count == 0 ? ulong.MaxValue : (uint)offset | ((ulong)(uint)count << 32) };

    public static implicit operator Value(ArraySegment<byte> value) => new(value);
    public static explicit operator ArraySegment<byte>(in Value value) => value.As<ArraySegment<byte>>();
    public static implicit operator Value(ArraySegment<char> value) => new(value);
    public static explicit operator ArraySegment<char>(in Value value) => value.As<ArraySegment<char>>();
    public static implicit operator Value(Array value) => new(value);
    public static explicit operator Array(in Value value) => value.As<Array>();

    private ArraySegment<TElement> ReadSegment<TElement>(TElement[] array)
        => _union.Low == ulong.MaxValue
            ? new ArraySegment<TElement>(array, 0, 0)
            : new ArraySegment<TElement>(array, (int)(uint)_union.Low, (int)(_union.Low >> 32));
    #endregion

    #region Create

    /// <summary>
    /// Creates a <see cref="Value"/> from any value, choosing the boxing-free inline representation whenever
    /// one exists: structs up to <see cref="InlineCapacity"/> bytes (with or without object references), any
    /// <see cref="Nullable{T}"/> (stored as its underlying value or null), and references (kept by identity).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Value Create<T>(T value)
    {
        if (!typeof(T).IsValueType)
            return new Value((object?)value);
        if (typeof(T).IsGenericType && PayloadType<T>.NullableUnderlyingType is not null)
        {
            return PackNullable(value);
        }
        if (typeof(T) == typeof(ArraySegment<byte>)) return new Value(Unsafe.As<T, ArraySegment<byte>>(ref value));
        if (typeof(T) == typeof(ArraySegment<char>)) return new Value(Unsafe.As<T, ArraySegment<char>>(ref value));
        if (Unsafe.SizeOf<T>() > InlineCapacity)
            return new Value((object?)value);
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            return PackManaged(ref value);
        return new Value(StraightCastFlag<T>.Instance, null, PackBits(ref value));
    }

    /// <summary>
    /// Creates a <see cref="Value"/> from a <see cref="Nullable{T}"/>: null when empty, otherwise the underlying value stored inline.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Value Create<T>(T? value) where T : struct
        => value.HasValue ? Create<T>(value.GetValueOrDefault()) : default;

    // The size is a JIT constant per value type. Widening the small unsigned load avoids a partial-width
    // stack store followed by a wider reload.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Union PackBits<T>(T value) => PackBits(ref value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Union PackBits<T>(ref T value)
    {
        ref byte start = ref Unsafe.As<T, byte>(ref value);
        switch (Unsafe.SizeOf<T>())
        {
            case 1: return new Union { Low = start };
            case 2: return new Union { Low = Unsafe.ReadUnaligned<ushort>(ref start) };
            case 4: return new Union { Low = Unsafe.ReadUnaligned<uint>(ref start) };
            case 8: return new Union { Low = Unsafe.ReadUnaligned<ulong>(ref start) };
            case 16: return Unsafe.ReadUnaligned<Union>(ref start);
            default:
                // Odd sizes copy exactly their own bytes into zeroed storage.
                Union bits = default;
                Unsafe.CopyBlockUnaligned(ref Unsafe.As<Union, byte>(ref bits), ref start, (uint)Unsafe.SizeOf<T>());
                return bits;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal T ReadInline<T>()
        => Unsafe.As<Union, T>(ref Unsafe.AsRef(in _union));

    #endregion

    #region TryGetValue / As

    /// <summary>
    /// Attempts to read the stored value as <typeparamref name="T"/> without boxing when <typeparamref name="T"/> is the
    /// stored type. Honours <see cref="Nullable{T}"/> (a stored <c>int</c> reads as <c>int?</c>; a stored null
    /// succeeds for any nullable). Reading an inline value as an interface or <see cref="object"/> it implements boxes
    /// it, as any such conversion must. No implicit widening: a stored <c>int</c> is not a <c>long</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool TryGetValue<T>([MaybeNullWhen(false)] out T value)
    {
        if (typeof(T).IsValueType)
        {
            if (typeof(T).IsGenericType && PayloadType<T>.NullableUnderlyingType is not null)
            {
                return TryGetNullable(out value);
            }
            if (Unsafe.SizeOf<T>() <= InlineCapacity)
            {
                if (!RuntimeHelpers.IsReferenceOrContainsReferences<T>())
                {
                    if (ReferenceEquals(_object, StraightCastFlag<T>.Instance))
                    {
                        value = ReadInline<T>();
                        return true;
                    }
                }
                else if (TryReadManaged(out value))
                {
                    return true;
                }
            }
            return TryGetValueSlow(out value);
        }
        if (typeof(T) != typeof(object) && typeof(T) != typeof(byte[]) && typeof(T) != typeof(char[])
            && _union.High != TwoRefMarker && _object is T reference)
        {
            value = reference;
            return true;
        }
        return TryGetObjectSlow(out value);
    }

    /// <summary>A null-capable reference read: both an empty value and a compatible reference succeed.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetReferenceOrNull<T>(out T? value) where T : class
    {
        if (HasValue) return TryGetValue<T>(out value);
        value = null;
        return true;
    }

    private bool ReadNullableObject<T>([MaybeNullWhen(false)] out T value)
    {
        if (ToObject() is T result)
        {
            value = result;
            return true;
        }
        value = default!;
        return !HasValue;
    }

    // Value-type T that is not an inline match: a boxed value, a segment, null, or a different inline case.
    private bool TryGetValueSlow<T>([MaybeNullWhen(false)] out T value)
    {
        if (_object is not null && _union.High != TwoRefMarker)
        {
            if (_object is T boxed)
            {
                value = boxed;
                return true;
            }
            if (typeof(T) == typeof(ArraySegment<byte>) && _union.Low != 0 && _object is byte[] bytes)
            {
                var segment = ReadSegment(bytes);
                value = Unsafe.As<ArraySegment<byte>, T>(ref segment);
                return true;
            }
            if (typeof(T) == typeof(ArraySegment<char>) && _union.Low != 0 && _object is char[] chars)
            {
                var segment = ReadSegment(chars);
                value = Unsafe.As<ArraySegment<char>, T>(ref segment);
                return true;
            }
        }
        value = default!;
        return false;
    }

    private bool TryGetObjectSlow<T>([MaybeNullWhen(false)] out T value)
    {
        if (_object is null)
        {
            value = default!;
            return false;
        }
        if (typeof(T) == typeof(byte[]) || typeof(T) == typeof(char[]))
        {
            // A segment is not implicitly an array.
            if (_union.Low == 0 && _object is T array)
            {
                value = array;
                return true;
            }
            value = default!;
            return false;
        }
        if (typeof(T) != typeof(object) && _union.High != TwoRefMarker && _object is T reference)
        {
            value = reference;
            return true;
        }
        if (TryGetFlag(out var flag))
        {
            // An inline value may satisfy object, ValueType, Enum, or an interface it implements. Producing
            // that reference needs a box; a miss does not.
            if (typeof(T) == typeof(object) || typeof(T).IsAssignableFrom(flag.Type))
            {
                value = (T)flag.ToObject(in this);
                return true;
            }
            value = default!;
            return false;
        }
        if (typeof(T) == typeof(object))
        {
            if (_union.Low != 0 && _object is byte[] bytes) value = (T)(object)ReadSegment(bytes);
            else if (_union.Low != 0 && _object is char[] chars) value = (T)(object)ReadSegment(chars);
            else value = (T)_object;
            return true;
        }
        value = default!;
        return false;
    }

    /// <summary>Reads the stored value as <typeparamref name="T"/>, throwing <see cref="InvalidCastException"/> on a mismatch.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly T As<T>()
    {
        if (!TryGetValue(out T? value))
        {
            ThrowInvalidCast();
        }

        return value!;
    }

    #endregion
}
