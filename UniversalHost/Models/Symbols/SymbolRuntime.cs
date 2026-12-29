using ReactiveUI;
using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using UniversalHost.FirmwareSymbols;

namespace UniversalHost.Models.Symbols;

public abstract class SymbolRuntime<TSymbol> : ReactiveObject where TSymbol : UserSymbolInfo
{
    public TSymbol Symbol { get; }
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

    protected SymbolRuntime(TSymbol symbol)
    {
        Symbol = symbol;
        ValueSizeInBytes = symbol.ValueWidth;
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
