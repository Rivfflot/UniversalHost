using ReactiveUI;
using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using UniversalHost.Symbols;

namespace UniversalHost.Models;

public abstract class SymbolRuntime : ReactiveObject
{
    public UserSymbolInfo Symbol { get; init; }
    private readonly record struct LayoutKey(ScalarType Type, int StorageBits, uint Address, uint Offset,
        AccessMode Mode, AccessResolution? Access, string MemberPath, int AddressUnitBits, string? LinkageName);
    private readonly LayoutKey _layoutKey;
    public bool LayoutMatches => _layoutKey == GetLayoutKey(Symbol);
    private static LayoutKey GetLayoutKey(UserSymbolInfo s) =>
        new(s.DataType, s.StorageBits, s.Address, s.Offset, s.Mode, s.Access, s.MemberPath,
            s.Target.AddressUnitBits, s.Definition?.LinkageName);

    private string _valueString = "";
    public virtual string ValueString
    {
        get => _valueString;
        set => this.RaiseAndSetIfChanged(ref _valueString, value);
    }

    public byte ValueSizeInBytes { get; }
    internal static byte GetValueWidth(UserSymbolInfo symbol) => symbol.DataType switch
    {
        ScalarType.Boolean => (byte)(symbol.StorageBits / 8),
        ScalarType.Int16 or ScalarType.Uint16 => 2,
        ScalarType.Int32 or ScalarType.Uint32 or ScalarType.Float32 => 4,
        ScalarType.Int64 or ScalarType.Uint64 or ScalarType.Float64 => 8,
        _ => 1
    };

    protected SymbolRuntime(UserSymbolInfo symbol)
    {
        Symbol = symbol;
        ValueSizeInBytes = GetValueWidth(symbol);
        _layoutKey = GetLayoutKey(symbol);
    }
    public abstract bool UpdateValueFromBytes(ReadOnlySpan<byte> data, bool isLittleEndian);

    protected string FormatValue<T>(T value) where T : struct =>
        Symbol.IsDisplayingHex && value is IFormattable number
            ? "0x" + number.ToString($"X{ValueSizeInBytes * 2}", CultureInfo.InvariantCulture)
            : value.ToString() ?? "";

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected T Decode<T>(ReadOnlySpan<byte> data, bool isLittleEndian) where T : struct
    {
        int width = ValueSizeInBytes;
        if (data.Length < width) throw new ArgumentException(Strings.InsufficientVariableData);
        if (typeof(T) == typeof(bool))
        {
            bool value = false;
            foreach (byte b in data[..width]) value |= b != 0;
            return Unsafe.As<bool, T>(ref value);
        }
        if (isLittleEndian == BitConverter.IsLittleEndian || width == 1) return MemoryMarshal.Read<T>(data);
        Span<byte> swapped = stackalloc byte[8];
        data[..width].CopyTo(swapped);
        swapped[..width].Reverse();
        return MemoryMarshal.Read<T>(swapped);
    }
}
