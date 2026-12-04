using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace CloudMesh.Variant;

public readonly partial struct Value
{
    
    private static class Parsing
    {
        internal static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        internal static readonly string[] ClockFormats = ["HH:mm", "HH:mm:ss", "HH:mm:ss.FFFFFFF"];
        internal static readonly string[] TimestampFormats = ["yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF"];
        internal static readonly string[] OffsetFormats = ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"];
    }

    /// <summary>Converts a payload using invariant scalar conversions. Null succeeds for nullable targets.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryCoerce<T>(out T? coerced)
    {
        if (!HasValue)
        {
            coerced = default;
            return !typeof(T).IsValueType ||
                (typeof(T).IsGenericType && PayloadType<T>.NullableUnderlyingType is not null);
        }
        if (TryGetValue<T>(out coerced)) return true;
        if (TryConvertTo(PayloadType<T>.Kind, out var converted))
            return converted.TryGetValue<T>(out coerced);
        coerced = default;
        return false;
    }

    // SQL binds its target once and uses the same conversion kernel as TryCoerce<T>.
    internal bool TryConvertTo(ValueKind target, out Value result)
    {
        result = default;
        if (target is ValueKind.Object or ValueKind.Struct or ValueKind.Enum or ValueKind.Null) return false;
        if (!HasValue) return true;
        if (Kind == target) { result = this; return true; }
        switch (target)
        {
            case ValueKind.SByte: return Number<sbyte>(true, out result);
            case ValueKind.Byte: return Number<byte>(true, out result);
            case ValueKind.Int16: return Number<short>(true, out result);
            case ValueKind.UInt16: return Number<ushort>(true, out result);
            case ValueKind.Int32: return Number<int>(true, out result);
            case ValueKind.UInt32: return Number<uint>(true, out result);
            case ValueKind.Int64: return Number<long>(true, out result);
            case ValueKind.UInt64: return Number<ulong>(true, out result);
            case ValueKind.IntPtr: return Number<nint>(true, out result);
            case ValueKind.UIntPtr: return Number<nuint>(true, out result);
            case ValueKind.Int128: return Number<Int128>(true, out result);
            case ValueKind.UInt128: return Number<UInt128>(true, out result);
            case ValueKind.Decimal: return Number<decimal>(false, out result);
            case ValueKind.Half: return Number<Half>(false, out result);
            case ValueKind.Single: return Number<float>(false, out result);
            case ValueKind.Double: return Number<double>(false, out result);
            case ValueKind.String:
                string? s = FormatInvariant();
                if (s is null) return false;
                result = new Value((object?)s);
                return true;
        }
        if (TryGetValue<string>(out var text)) return ParseScalar(text, target, out result);
        if (TryGetValue<DateTimeOffset>(out var offset))
        {
            if (target == ValueKind.DateTime) return Set(offset.UtcDateTime, out result);
            if (target == ValueKind.DateOnly) return Set(DateOnly.FromDateTime(offset.DateTime), out result);
            if (target == ValueKind.TimeOnly) return Set(TimeOnly.FromDateTime(offset.DateTime), out result);
        }
        if (TryGetValue<DateTime>(out var time))
        {
            if (target == ValueKind.DateOnly) return Set(DateOnly.FromDateTime(time), out result);
            if (target == ValueKind.TimeOnly) return Set(TimeOnly.FromDateTime(time), out result);
            if (target == ValueKind.DateTimeOffset && time.Kind == DateTimeKind.Utc)
                return Set(new DateTimeOffset(time), out result);
        }
        if (target == ValueKind.DateTime && TryGetValue<DateOnly>(out var date))
            return Set(date.ToDateTime(TimeOnly.MinValue), out result);
        if (target == ValueKind.TimeSpan && TryGetValue<TimeOnly>(out var clock))
            return Set(clock.ToTimeSpan(), out result);
        if (target == ValueKind.TimeOnly && TryGetValue<TimeSpan>(out var span) && span >= TimeSpan.Zero && span < TimeSpan.FromDays(1))
            return Set(TimeOnly.FromTimeSpan(span), out result);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Set<T>(T value, out Value result)
    {
        result = Create<T>(value);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal T ReadKnown<T>()
    {
        if (TryGetValue<T>(out var value)) return value!;
        throw new InvalidOperationException($"Expected {typeof(T).Name}, received {Kind}.");
    }

    private bool Number<T>(bool integral, out Value result) where T : struct, INumber<T>, IMinMaxValue<T>
    {
        result = default;
        var kind = Kind;
        if (kind == ValueKind.String)
        {
            NumberStyles style = integral ? NumberStyles.Integer : NumberStyles.Float;
            return T.TryParse(ReadKnown<string>(), style, Parsing.Invariant, out T parsed) && T.IsFinite(parsed) && Set(parsed, out result);
        }
        try
        {
            return kind switch
            {
                ValueKind.Byte => NumericCast<byte, T>(ReadKnown<byte>(), integral, out result),
                ValueKind.SByte => NumericCast<sbyte, T>(ReadKnown<sbyte>(), integral, out result),
                ValueKind.Int16 => NumericCast<short, T>(ReadKnown<short>(), integral, out result),
                ValueKind.UInt16 => NumericCast<ushort, T>(ReadKnown<ushort>(), integral, out result),
                ValueKind.Int32 => NumericCast<int, T>(ReadKnown<int>(), integral, out result),
                ValueKind.UInt32 => NumericCast<uint, T>(ReadKnown<uint>(), integral, out result),
                ValueKind.Int64 => NumericCast<long, T>(ReadKnown<long>(), integral, out result),
                ValueKind.UInt64 => NumericCast<ulong, T>(ReadKnown<ulong>(), integral, out result),
                ValueKind.IntPtr => NumericCast<nint, T>(ReadKnown<nint>(), integral, out result),
                ValueKind.UIntPtr => NumericCast<nuint, T>(ReadKnown<nuint>(), integral, out result),
                ValueKind.Int128 => NumericCast<Int128, T>(ReadKnown<Int128>(), integral, out result),
                ValueKind.UInt128 => NumericCast<UInt128, T>(ReadKnown<UInt128>(), integral, out result),
                ValueKind.Decimal => NumericCast<decimal, T>(ReadKnown<decimal>(), integral, out result),
                ValueKind.Half => NumericCast<Half, T>(ReadKnown<Half>(), integral, out result),
                ValueKind.Single => NumericCast<float, T>(ReadKnown<float>(), integral, out result),
                ValueKind.Double => NumericCast<double, T>(ReadKnown<double>(), integral, out result),
                _ => false
            };
        }
        catch (OverflowException) { return false; }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool NumericCast<TFrom, TTo>(TFrom value, bool integral, out Value result)
        where TFrom : struct, INumber<TFrom> where TTo : struct, INumber<TTo>, IMinMaxValue<TTo>
    {
        result = default;
        if (!TFrom.IsFinite(value)) return false;
        bool binaryFloat = typeof(TFrom) == typeof(double) || typeof(TFrom) == typeof(float) || typeof(TFrom) == typeof(Half);
        if (integral)
        {
            if (!TFrom.IsInteger(value)) return false;
            if (binaryFloat)
            {
                // long.MaxValue rounds UP to 2^63 as a double. Use an exact, exclusive power-of-two bound.
                double d = double.CreateChecked(value);
                bool signed = TTo.IsNegative(TTo.MinValue);
                double end = Math.ScaleB(1d, Unsafe.SizeOf<TTo>() * 8 - (signed ? 1 : 0));
                if (d < (signed ? -end : 0d) || d >= end) return false;
            }
            else if (value < TFrom.CreateSaturating(TTo.MinValue) || value > TFrom.CreateSaturating(TTo.MaxValue))
                return false;
        }
        else if (typeof(TTo) == typeof(decimal))
        {
            if (binaryFloat)
            {
                if (Math.Abs(double.CreateChecked(value)) >= 79228162514264337593543950336d) return false; // 2^96
            }
            else if (value < TFrom.CreateSaturating(decimal.MinValue) || value > TFrom.CreateSaturating(decimal.MaxValue))
                return false;
        }
        TTo converted = TTo.CreateChecked(value);
        return TTo.IsFinite(converted) && Set(converted, out result);
    }


    private static bool TryOffset(ReadOnlySpan<char> text, out DateTimeOffset value)
    {
        if (text.EndsWith("Z", StringComparison.OrdinalIgnoreCase) &&
            DateTime.TryParseExact(text[..^1], Parsing.TimestampFormats, Parsing.Invariant, DateTimeStyles.None, out var utc))
        { value = new DateTimeOffset(utc, TimeSpan.Zero); return true; }
        return DateTimeOffset.TryParseExact(text, Parsing.OffsetFormats, Parsing.Invariant, DateTimeStyles.None, out value);
    }

    private static bool ParseScalar(string text, ValueKind type, out Value result)
    {
        result = default;
        ReadOnlySpan<char> s = text.AsSpan().Trim();
        switch (type)
        {
            case ValueKind.Guid: return Guid.TryParse(s, out var guid) && Set(guid, out result);
            case ValueKind.Boolean: return bool.TryParse(s, out var flag) && Set(flag, out result);
            case ValueKind.Char: return text.Length == 1 && Set(text[0], out result);
            case ValueKind.DateOnly: return DateOnly.TryParseExact(s, "yyyy-MM-dd", Parsing.Invariant, DateTimeStyles.None, out var date) && Set(date, out result);
            case ValueKind.TimeOnly: return TimeOnly.TryParseExact(s, Parsing.ClockFormats, Parsing.Invariant, DateTimeStyles.None, out var time) && Set(time, out result);
            case ValueKind.TimeSpan: return TimeSpan.TryParseExact(s, "c", Parsing.Invariant, out var interval) && Set(interval, out result);
            case ValueKind.DateTimeOffset: return TryOffset(s, out var offset) && Set(offset, out result);
            case ValueKind.DateTime:
                if (TryOffset(s, out var instant)) return Set(instant.UtcDateTime, out result);
                return DateTime.TryParseExact(s, Parsing.TimestampFormats, Parsing.Invariant, DateTimeStyles.None, out var dt) && Set(dt, out result);
            default: return false;
        }
    }

    private string? FormatInvariant() => Kind switch
    {
        ValueKind.String => ReadKnown<string>(), ValueKind.Char => ReadKnown<char>().ToString(),
        ValueKind.Boolean => ReadKnown<bool>() ? "true" : "false",
        ValueKind.Byte => Format<byte>(), ValueKind.SByte => Format<sbyte>(),
        ValueKind.Int16 => Format<short>(), ValueKind.UInt16 => Format<ushort>(),
        ValueKind.Int32 => Format<int>(), ValueKind.UInt32 => Format<uint>(),
        ValueKind.Int64 => Format<long>(), ValueKind.UInt64 => Format<ulong>(),
        ValueKind.IntPtr => Format<nint>(), ValueKind.UIntPtr => Format<nuint>(),
        ValueKind.Int128 => Format<Int128>(), ValueKind.UInt128 => Format<UInt128>(),
        ValueKind.Decimal => Format<decimal>(), ValueKind.Half => Format<Half>("R"),
        ValueKind.Single => Format<float>("R"), ValueKind.Double => Format<double>("R"),
        ValueKind.Guid => Format<Guid>("D"), ValueKind.DateOnly => Format<DateOnly>("yyyy-MM-dd"),
        ValueKind.TimeOnly => Format<TimeOnly>("O"), ValueKind.TimeSpan => Format<TimeSpan>("c"),
        ValueKind.DateTime => Format<DateTime>("O"), ValueKind.DateTimeOffset => Format<DateTimeOffset>("O"),
        _ => null
    };

    private string Format<T>(string? format = null) where T : struct, IFormattable
        => ReadKnown<T>().ToString(format, Parsing.Invariant);
}
