namespace CloudMesh.Variant;

// Generated shape: one constructor + implicit/explicit conversions per scalar case, plus nullable forms.
// A null Value is the nullable's "no value", so only the underlying value is ever stored.
public readonly partial struct Value
{

    #region bool
    public Value(bool value) : this(StraightCastFlag<bool>.Instance, null, PackBits(value)) { }
    public Value(bool? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(bool value) => new(value);
    public static implicit operator Value(bool? value) => new(value);
    public static explicit operator bool(in Value value) => value.As<bool>();
    public static explicit operator bool?(in Value value) => value.As<bool?>();
    #endregion

    #region byte
    public Value(byte value) : this(StraightCastFlag<byte>.Instance, null, PackBits(value)) { }
    public Value(byte? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(byte value) => new(value);
    public static implicit operator Value(byte? value) => new(value);
    public static explicit operator byte(in Value value) => value.As<byte>();
    public static explicit operator byte?(in Value value) => value.As<byte?>();
    #endregion

    #region sbyte
    public Value(sbyte value) : this(StraightCastFlag<sbyte>.Instance, null, PackBits(value)) { }
    public Value(sbyte? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(sbyte value) => new(value);
    public static implicit operator Value(sbyte? value) => new(value);
    public static explicit operator sbyte(in Value value) => value.As<sbyte>();
    public static explicit operator sbyte?(in Value value) => value.As<sbyte?>();
    #endregion

    #region char
    public Value(char value) : this(StraightCastFlag<char>.Instance, null, PackBits(value)) { }
    public Value(char? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(char value) => new(value);
    public static implicit operator Value(char? value) => new(value);
    public static explicit operator char(in Value value) => value.As<char>();
    public static explicit operator char?(in Value value) => value.As<char?>();
    #endregion

    #region short
    public Value(short value) : this(StraightCastFlag<short>.Instance, null, PackBits(value)) { }
    public Value(short? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(short value) => new(value);
    public static implicit operator Value(short? value) => new(value);
    public static explicit operator short(in Value value) => value.As<short>();
    public static explicit operator short?(in Value value) => value.As<short?>();
    #endregion

    #region ushort
    public Value(ushort value) : this(StraightCastFlag<ushort>.Instance, null, PackBits(value)) { }
    public Value(ushort? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(ushort value) => new(value);
    public static implicit operator Value(ushort? value) => new(value);
    public static explicit operator ushort(in Value value) => value.As<ushort>();
    public static explicit operator ushort?(in Value value) => value.As<ushort?>();
    #endregion

    #region int
    public Value(int value) : this(StraightCastFlag<int>.Instance, null, PackBits(value)) { }
    public Value(int? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(int value) => new(value);
    public static implicit operator Value(int? value) => new(value);
    public static explicit operator int(in Value value) => value.As<int>();
    public static explicit operator int?(in Value value) => value.As<int?>();
    #endregion

    #region uint
    public Value(uint value) : this(StraightCastFlag<uint>.Instance, null, PackBits(value)) { }
    public Value(uint? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(uint value) => new(value);
    public static implicit operator Value(uint? value) => new(value);
    public static explicit operator uint(in Value value) => value.As<uint>();
    public static explicit operator uint?(in Value value) => value.As<uint?>();
    #endregion

    #region long
    public Value(long value) : this(StraightCastFlag<long>.Instance, null, PackBits(value)) { }
    public Value(long? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(long value) => new(value);
    public static implicit operator Value(long? value) => new(value);
    public static explicit operator long(in Value value) => value.As<long>();
    public static explicit operator long?(in Value value) => value.As<long?>();
    #endregion

    #region ulong
    public Value(ulong value) : this(StraightCastFlag<ulong>.Instance, null, PackBits(value)) { }
    public Value(ulong? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(ulong value) => new(value);
    public static implicit operator Value(ulong? value) => new(value);
    public static explicit operator ulong(in Value value) => value.As<ulong>();
    public static explicit operator ulong?(in Value value) => value.As<ulong?>();
    #endregion

    #region nint
    public Value(nint value) : this(StraightCastFlag<nint>.Instance, null, PackBits(value)) { }
    public Value(nint? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(nint value) => new(value);
    public static implicit operator Value(nint? value) => new(value);
    public static explicit operator nint(in Value value) => value.As<nint>();
    public static explicit operator nint?(in Value value) => value.As<nint?>();
    #endregion

    #region nuint
    public Value(nuint value) : this(StraightCastFlag<nuint>.Instance, null, PackBits(value)) { }
    public Value(nuint? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(nuint value) => new(value);
    public static implicit operator Value(nuint? value) => new(value);
    public static explicit operator nuint(in Value value) => value.As<nuint>();
    public static explicit operator nuint?(in Value value) => value.As<nuint?>();
    #endregion

    #region Int128
    public Value(Int128 value) : this(StraightCastFlag<Int128>.Instance, null, PackBits(value)) { }
    public Value(Int128? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(Int128 value) => new(value);
    public static implicit operator Value(Int128? value) => new(value);
    public static explicit operator Int128(in Value value) => value.As<Int128>();
    public static explicit operator Int128?(in Value value) => value.As<Int128?>();
    #endregion

    #region UInt128
    public Value(UInt128 value) : this(StraightCastFlag<UInt128>.Instance, null, PackBits(value)) { }
    public Value(UInt128? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(UInt128 value) => new(value);
    public static implicit operator Value(UInt128? value) => new(value);
    public static explicit operator UInt128(in Value value) => value.As<UInt128>();
    public static explicit operator UInt128?(in Value value) => value.As<UInt128?>();
    #endregion

    #region Half
    public Value(Half value) : this(StraightCastFlag<Half>.Instance, null, PackBits(value)) { }
    public Value(Half? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(Half value) => new(value);
    public static implicit operator Value(Half? value) => new(value);
    public static explicit operator Half(in Value value) => value.As<Half>();
    public static explicit operator Half?(in Value value) => value.As<Half?>();
    #endregion

    #region float
    public Value(float value) : this(StraightCastFlag<float>.Instance, null, PackBits(value)) { }
    public Value(float? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(float value) => new(value);
    public static implicit operator Value(float? value) => new(value);
    public static explicit operator float(in Value value) => value.As<float>();
    public static explicit operator float?(in Value value) => value.As<float?>();
    #endregion

    #region double
    public Value(double value) : this(StraightCastFlag<double>.Instance, null, PackBits(value)) { }
    public Value(double? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(double value) => new(value);
    public static implicit operator Value(double? value) => new(value);
    public static explicit operator double(in Value value) => value.As<double>();
    public static explicit operator double?(in Value value) => value.As<double?>();
    #endregion

    #region decimal
    public Value(decimal value) : this(StraightCastFlag<decimal>.Instance, null, PackBits(value)) { }
    public Value(decimal? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(decimal value) => new(value);
    public static implicit operator Value(decimal? value) => new(value);
    public static explicit operator decimal(in Value value) => value.As<decimal>();
    public static explicit operator decimal?(in Value value) => value.As<decimal?>();
    #endregion

    #region Guid
    public Value(Guid value) : this(StraightCastFlag<Guid>.Instance, null, PackBits(value)) { }
    public Value(Guid? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(Guid value) => new(value);
    public static implicit operator Value(Guid? value) => new(value);
    public static explicit operator Guid(in Value value) => value.As<Guid>();
    public static explicit operator Guid?(in Value value) => value.As<Guid?>();
    #endregion

    #region DateOnly
    public Value(DateOnly value) : this(StraightCastFlag<DateOnly>.Instance, null, PackBits(value)) { }
    public Value(DateOnly? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(DateOnly value) => new(value);
    public static implicit operator Value(DateOnly? value) => new(value);
    public static explicit operator DateOnly(in Value value) => value.As<DateOnly>();
    public static explicit operator DateOnly?(in Value value) => value.As<DateOnly?>();
    #endregion

    #region TimeOnly
    public Value(TimeOnly value) : this(StraightCastFlag<TimeOnly>.Instance, null, PackBits(value)) { }
    public Value(TimeOnly? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(TimeOnly value) => new(value);
    public static implicit operator Value(TimeOnly? value) => new(value);
    public static explicit operator TimeOnly(in Value value) => value.As<TimeOnly>();
    public static explicit operator TimeOnly?(in Value value) => value.As<TimeOnly?>();
    #endregion

    #region TimeSpan
    public Value(TimeSpan value) : this(StraightCastFlag<TimeSpan>.Instance, null, PackBits(value)) { }
    public Value(TimeSpan? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(TimeSpan value) => new(value);
    public static implicit operator Value(TimeSpan? value) => new(value);
    public static explicit operator TimeSpan(in Value value) => value.As<TimeSpan>();
    public static explicit operator TimeSpan?(in Value value) => value.As<TimeSpan?>();
    #endregion

    #region DateTime
    public Value(DateTime value) : this(StraightCastFlag<DateTime>.Instance, null, PackBits(value)) { }
    public Value(DateTime? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(DateTime value) => new(value);
    public static implicit operator Value(DateTime? value) => new(value);
    public static explicit operator DateTime(in Value value) => value.As<DateTime>();
    public static explicit operator DateTime?(in Value value) => value.As<DateTime?>();
    #endregion

    #region DateTimeOffset
    public Value(DateTimeOffset value) : this(StraightCastFlag<DateTimeOffset>.Instance, null, PackBits(value)) { }
    public Value(DateTimeOffset? value) { this = value.HasValue ? new Value(value.GetValueOrDefault()) : default; }
    public static implicit operator Value(DateTimeOffset value) => new(value);
    public static implicit operator Value(DateTimeOffset? value) => new(value);
    public static explicit operator DateTimeOffset(in Value value) => value.As<DateTimeOffset>();
    public static explicit operator DateTimeOffset?(in Value value) => value.As<DateTimeOffset?>();
    #endregion
}
