using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace CloudMesh.Variant;

public readonly partial struct Value
{
    // Testing default(T) for null can box a zero-initialised value in Debug. The IsGenericType guards at the
    // use sites let the Release JIT discard the nullable path for primitives and non-generic structs.
    private static class PayloadType<T>
    {
        internal static readonly Type? NullableUnderlyingType = Nullable.GetUnderlyingType(typeof(T));
        internal static readonly ValueKind Kind = Classify(NullableUnderlyingType ?? typeof(T));
    }

    private interface INullableCodec<T>
    {
        Value Pack(T value);
        bool Read(in Value source, [MaybeNullWhen(false)] out T value);
    }

    private sealed class NullableCodec<T> : INullableCodec<T?> where T : struct
    {
        internal static readonly NullableCodec<T> Instance = new();
        public Value Pack(T? value) => Create<T>(value);

        public bool Read(in Value source, out T? value)
        {
            if (source.TryGetValue<T>(out T present))
            {
                value = present;
                return true;
            }
            value = null;
            return !source.HasValue;
        }
    }

    // Closed value-type instantiations let the JIT fold these tests and devirtualise the sealed codec.
    // Any other Nullable<U> uses one cached adapter per U (needs dynamic code; otherwise the nullable is boxed).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static INullableCodec<T>? GetNullableCodec<T>()
    {
        if (typeof(T) == typeof(bool?)) return (INullableCodec<T>)(object)NullableCodec<bool>.Instance;
        if (typeof(T) == typeof(byte?)) return (INullableCodec<T>)(object)NullableCodec<byte>.Instance;
        if (typeof(T) == typeof(sbyte?)) return (INullableCodec<T>)(object)NullableCodec<sbyte>.Instance;
        if (typeof(T) == typeof(char?)) return (INullableCodec<T>)(object)NullableCodec<char>.Instance;
        if (typeof(T) == typeof(short?)) return (INullableCodec<T>)(object)NullableCodec<short>.Instance;
        if (typeof(T) == typeof(ushort?)) return (INullableCodec<T>)(object)NullableCodec<ushort>.Instance;
        if (typeof(T) == typeof(int?)) return (INullableCodec<T>)(object)NullableCodec<int>.Instance;
        if (typeof(T) == typeof(uint?)) return (INullableCodec<T>)(object)NullableCodec<uint>.Instance;
        if (typeof(T) == typeof(long?)) return (INullableCodec<T>)(object)NullableCodec<long>.Instance;
        if (typeof(T) == typeof(ulong?)) return (INullableCodec<T>)(object)NullableCodec<ulong>.Instance;
        if (typeof(T) == typeof(nint?)) return (INullableCodec<T>)(object)NullableCodec<nint>.Instance;
        if (typeof(T) == typeof(nuint?)) return (INullableCodec<T>)(object)NullableCodec<nuint>.Instance;
        if (typeof(T) == typeof(Int128?)) return (INullableCodec<T>)(object)NullableCodec<Int128>.Instance;
        if (typeof(T) == typeof(UInt128?)) return (INullableCodec<T>)(object)NullableCodec<UInt128>.Instance;
        if (typeof(T) == typeof(Half?)) return (INullableCodec<T>)(object)NullableCodec<Half>.Instance;
        if (typeof(T) == typeof(float?)) return (INullableCodec<T>)(object)NullableCodec<float>.Instance;
        if (typeof(T) == typeof(double?)) return (INullableCodec<T>)(object)NullableCodec<double>.Instance;
        if (typeof(T) == typeof(decimal?)) return (INullableCodec<T>)(object)NullableCodec<decimal>.Instance;
        if (typeof(T) == typeof(Guid?)) return (INullableCodec<T>)(object)NullableCodec<Guid>.Instance;
        if (typeof(T) == typeof(DateOnly?)) return (INullableCodec<T>)(object)NullableCodec<DateOnly>.Instance;
        if (typeof(T) == typeof(TimeOnly?)) return (INullableCodec<T>)(object)NullableCodec<TimeOnly>.Instance;
        if (typeof(T) == typeof(TimeSpan?)) return (INullableCodec<T>)(object)NullableCodec<TimeSpan>.Instance;
        if (typeof(T) == typeof(DateTime?)) return (INullableCodec<T>)(object)NullableCodec<DateTime>.Instance;
        if (typeof(T) == typeof(DateTimeOffset?)) return (INullableCodec<T>)(object)NullableCodec<DateTimeOffset>.Instance;
        return RuntimeFeature.IsDynamicCodeSupported ? NullableCache<T>.Codec : null;
    }

    // Direct, codec-free paths for the common nullables: the JIT folds the typeof ladder per closed T.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Value PackNullable<T>(T value)
    {
        if (typeof(T) == typeof(bool?)) return Create(Unsafe.As<T, bool?>(ref value));
        if (typeof(T) == typeof(byte?)) return Create(Unsafe.As<T, byte?>(ref value));
        if (typeof(T) == typeof(sbyte?)) return Create(Unsafe.As<T, sbyte?>(ref value));
        if (typeof(T) == typeof(char?)) return Create(Unsafe.As<T, char?>(ref value));
        if (typeof(T) == typeof(short?)) return Create(Unsafe.As<T, short?>(ref value));
        if (typeof(T) == typeof(ushort?)) return Create(Unsafe.As<T, ushort?>(ref value));
        if (typeof(T) == typeof(int?)) return Create(Unsafe.As<T, int?>(ref value));
        if (typeof(T) == typeof(uint?)) return Create(Unsafe.As<T, uint?>(ref value));
        if (typeof(T) == typeof(long?)) return Create(Unsafe.As<T, long?>(ref value));
        if (typeof(T) == typeof(ulong?)) return Create(Unsafe.As<T, ulong?>(ref value));
        if (typeof(T) == typeof(nint?)) return Create(Unsafe.As<T, nint?>(ref value));
        if (typeof(T) == typeof(nuint?)) return Create(Unsafe.As<T, nuint?>(ref value));
        if (typeof(T) == typeof(Int128?)) return Create(Unsafe.As<T, Int128?>(ref value));
        if (typeof(T) == typeof(UInt128?)) return Create(Unsafe.As<T, UInt128?>(ref value));
        if (typeof(T) == typeof(Half?)) return Create(Unsafe.As<T, Half?>(ref value));
        if (typeof(T) == typeof(float?)) return Create(Unsafe.As<T, float?>(ref value));
        if (typeof(T) == typeof(double?)) return Create(Unsafe.As<T, double?>(ref value));
        if (typeof(T) == typeof(decimal?)) return Create(Unsafe.As<T, decimal?>(ref value));
        if (typeof(T) == typeof(Guid?)) return Create(Unsafe.As<T, Guid?>(ref value));
        if (typeof(T) == typeof(DateOnly?)) return Create(Unsafe.As<T, DateOnly?>(ref value));
        if (typeof(T) == typeof(TimeOnly?)) return Create(Unsafe.As<T, TimeOnly?>(ref value));
        if (typeof(T) == typeof(TimeSpan?)) return Create(Unsafe.As<T, TimeSpan?>(ref value));
        if (typeof(T) == typeof(DateTime?)) return Create(Unsafe.As<T, DateTime?>(ref value));
        if (typeof(T) == typeof(DateTimeOffset?)) return Create(Unsafe.As<T, DateTimeOffset?>(ref value));
        var codec = GetNullableCodec<T>();
        return codec is null ? new Value((object?)value) : codec.Pack(value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryGetNullable<T>([MaybeNullWhen(false)] out T value)
    {
        if (typeof(T) == typeof(bool?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, bool?>(ref value)); }
        if (typeof(T) == typeof(byte?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, byte?>(ref value)); }
        if (typeof(T) == typeof(sbyte?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, sbyte?>(ref value)); }
        if (typeof(T) == typeof(char?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, char?>(ref value)); }
        if (typeof(T) == typeof(short?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, short?>(ref value)); }
        if (typeof(T) == typeof(ushort?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, ushort?>(ref value)); }
        if (typeof(T) == typeof(int?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, int?>(ref value)); }
        if (typeof(T) == typeof(uint?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, uint?>(ref value)); }
        if (typeof(T) == typeof(long?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, long?>(ref value)); }
        if (typeof(T) == typeof(ulong?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, ulong?>(ref value)); }
        if (typeof(T) == typeof(nint?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, nint?>(ref value)); }
        if (typeof(T) == typeof(nuint?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, nuint?>(ref value)); }
        if (typeof(T) == typeof(Int128?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, Int128?>(ref value)); }
        if (typeof(T) == typeof(UInt128?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, UInt128?>(ref value)); }
        if (typeof(T) == typeof(Half?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, Half?>(ref value)); }
        if (typeof(T) == typeof(float?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, float?>(ref value)); }
        if (typeof(T) == typeof(double?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, double?>(ref value)); }
        if (typeof(T) == typeof(decimal?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, decimal?>(ref value)); }
        if (typeof(T) == typeof(Guid?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, Guid?>(ref value)); }
        if (typeof(T) == typeof(DateOnly?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, DateOnly?>(ref value)); }
        if (typeof(T) == typeof(TimeOnly?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, TimeOnly?>(ref value)); }
        if (typeof(T) == typeof(TimeSpan?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, TimeSpan?>(ref value)); }
        if (typeof(T) == typeof(DateTime?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, DateTime?>(ref value)); }
        if (typeof(T) == typeof(DateTimeOffset?)) { Unsafe.SkipInit(out value); return ReadNullable(ref Unsafe.As<T, DateTimeOffset?>(ref value)); }
        var codec = GetNullableCodec<T>();
        return codec is null ? ReadNullableObject(out value) : codec.Read(in this, out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool ReadNullable<U>(ref U? slot) where U : struct
    {
        if (TryGetValue<U>(out U present))
        {
            slot = present;
            return true;
        }
        slot = null;
        return _object is null;
    }

    private static class NullableCache<T>
    {
        internal static readonly INullableCodec<T> Codec = (INullableCodec<T>)Activator.CreateInstance(
            typeof(NullableCodec<>).MakeGenericType(PayloadType<T>.NullableUnderlyingType!))!;
    }

    internal static ValueKind Classify(Type type)
    {
        if (type == typeof(string)) return ValueKind.String;
        if (!type.IsValueType) return ValueKind.Object;
        if (type.IsEnum) return ValueKind.Enum;
        if (type == typeof(bool)) return ValueKind.Boolean;
        if (type == typeof(byte)) return ValueKind.Byte;
        if (type == typeof(sbyte)) return ValueKind.SByte;
        if (type == typeof(char)) return ValueKind.Char;
        if (type == typeof(short)) return ValueKind.Int16;
        if (type == typeof(ushort)) return ValueKind.UInt16;
        if (type == typeof(int)) return ValueKind.Int32;
        if (type == typeof(uint)) return ValueKind.UInt32;
        if (type == typeof(long)) return ValueKind.Int64;
        if (type == typeof(ulong)) return ValueKind.UInt64;
        if (type == typeof(nint)) return ValueKind.IntPtr;
        if (type == typeof(nuint)) return ValueKind.UIntPtr;
        if (type == typeof(Int128)) return ValueKind.Int128;
        if (type == typeof(UInt128)) return ValueKind.UInt128;
        if (type == typeof(Half)) return ValueKind.Half;
        if (type == typeof(float)) return ValueKind.Single;
        if (type == typeof(double)) return ValueKind.Double;
        if (type == typeof(decimal)) return ValueKind.Decimal;
        if (type == typeof(Guid)) return ValueKind.Guid;
        if (type == typeof(DateOnly)) return ValueKind.DateOnly;
        if (type == typeof(TimeOnly)) return ValueKind.TimeOnly;
        if (type == typeof(TimeSpan)) return ValueKind.TimeSpan;
        if (type == typeof(DateTime)) return ValueKind.DateTime;
        if (type == typeof(DateTimeOffset)) return ValueKind.DateTimeOffset;
        return ValueKind.Struct;
    }
}
