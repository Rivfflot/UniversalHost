using ReactiveUI;
using ReactiveUI.SourceGenerators;
using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using UniversalHost.Symbols;

namespace UniversalHost.Models;

public abstract partial class SymbolRuntime : ReactiveObject
{
    public UserSymbolInfo Symbol { get; init; }
    private readonly record struct LayoutKey(ScalarType Type, int StorageBits, uint Address, uint Offset,
        AccessMode Mode, AccessResolution? Access, string MemberPath, int AddressUnitBits, string? LinkageName);
    private readonly LayoutKey _layoutKey;
    public bool LayoutMatches => _layoutKey == GetLayoutKey(Symbol);
    private static LayoutKey GetLayoutKey(UserSymbolInfo s) =>
        new(s.DataType, s.StorageBits, s.Address, s.Offset, s.Mode, s.Access, s.MemberPath,
            s.Target.AddressUnitBits, s.Definition?.LinkageName);

    // UI 绑定的属性保留在基类
    [Reactive] protected string _valueString = "";
    // 提供给外部的非泛型只读属性
    public abstract byte ValueSizeInBytes { get; }
    /// <summary>供采样历史查询、CSV 导出和绘图共用。</summary>
    public abstract SampleHistoryBuffer SampleHistory { get; }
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
        _layoutKey = GetLayoutKey(symbol);
    }
    public void ClearHistory()
    {
        SampleHistory.Clear();
        ValueString = "";
    }
    public abstract bool UpdateValueFromBytes(ReadOnlySpan<byte> data, bool isLittleEndian);
    public abstract byte[]? StringToValue();
    public abstract byte[] EncodeValue(string text);
    public abstract bool MatchesDeviceValue(ReadOnlySpan<byte> encoded);
    public abstract string ValueToString();
    public abstract string ValueToStringWithoutUpdate();
    /// <summary>按时间顺序格式化采样值，最旧值为 0。采样缺失时返回 null。</summary>
    public abstract string? FormatHistoryValue(int index);
    /// <summary>将采样值写为 CSV 使用的 UTF-8 格式，布尔值写为 1 或 0。缺失采样写入零字节，无法直接写入时返回 false。</summary>
    public abstract bool FormatHistoryValue(int index, Span<byte> destination, out int written);
    public abstract bool TryGetBitsValue(Span<byte> data);
    //TEST
    public abstract void AddRandomData();

    // ================= 工厂方法：动态创建强类型实例 =================
    public static SymbolRuntime CreateSymbolRuntime(UserSymbolInfo symbol, int maxSaveLen)
    {
        return symbol.DataType switch
        {
            ScalarType.Int8 => new SymbolRuntime<sbyte>(symbol, maxSaveLen),
            ScalarType.Uint8 => new SymbolRuntime<byte>(symbol, maxSaveLen),
            ScalarType.Int16 => new SymbolRuntime<short>(symbol, maxSaveLen),
            ScalarType.Uint16 => new SymbolRuntime<ushort>(symbol, maxSaveLen),
            ScalarType.Int32 => new SymbolRuntime<int>(symbol, maxSaveLen),
            ScalarType.Uint32 => new SymbolRuntime<uint>(symbol, maxSaveLen),
            ScalarType.Int64 => new SymbolRuntime<long>(symbol, maxSaveLen),
            ScalarType.Uint64 => new SymbolRuntime<ulong>(symbol, maxSaveLen),
            ScalarType.Float32 => new SymbolRuntime<float>(symbol, maxSaveLen),
            ScalarType.Float64 => new SymbolRuntime<double>(symbol, maxSaveLen),
            ScalarType.Boolean => new SymbolRuntime<bool>(symbol, maxSaveLen),
            _ => new SymbolRuntime<byte>(symbol, maxSaveLen),//Unknown
        };
    }
}

public partial class SymbolRuntime<T> : SymbolRuntime where T : struct
{
    public T Value { get; private set; }
    private int _valueUpdated;
    private readonly SampleHistoryBuffer<T> _sampleHistory;
    public override SampleHistoryBuffer SampleHistory => _sampleHistory;
    public override byte ValueSizeInBytes => typeof(T) == typeof(bool)
        ? (byte)(Symbol.StorageBits / 8)
        : (byte)Unsafe.SizeOf<T>();

    public SymbolRuntime(UserSymbolInfo symbol, int maxSaveLen)
                                     : base(symbol)
    {
        _sampleHistory = new SampleHistoryBuffer<T>(maxSaveLen);
    }

    public override string? FormatHistoryValue(int index) =>
        (uint)index < (uint)_sampleHistory.Count ? _sampleHistory.GetChronologicalValue(index).ToString() : null;

    public override bool FormatHistoryValue(int index, Span<byte> destination, out int written)
    {
        written = 0;
        if ((uint)index >= (uint)_sampleHistory.Count) return true;

        var value = _sampleHistory.GetChronologicalValue(index);
        if (typeof(T) == typeof(bool))
        {
            if (destination.IsEmpty) return false;
            destination[0] = Unsafe.As<T, bool>(ref value) ? (byte)'1' : (byte)'0';
            written = 1;
            return true;
        }
        // JIT 会消除无关类型分支，直接调用具体类型的 TryFormat，避免接口装箱。
        if (typeof(T) == typeof(double)) return Unsafe.As<T, double>(ref value).TryFormat(destination, out written);
        if (typeof(T) == typeof(float)) return Unsafe.As<T, float>(ref value).TryFormat(destination, out written);
        if (typeof(T) == typeof(int)) return Unsafe.As<T, int>(ref value).TryFormat(destination, out written);
        if (typeof(T) == typeof(uint)) return Unsafe.As<T, uint>(ref value).TryFormat(destination, out written);
        if (typeof(T) == typeof(short)) return Unsafe.As<T, short>(ref value).TryFormat(destination, out written);
        if (typeof(T) == typeof(ushort)) return Unsafe.As<T, ushort>(ref value).TryFormat(destination, out written);
        if (typeof(T) == typeof(long)) return Unsafe.As<T, long>(ref value).TryFormat(destination, out written);
        if (typeof(T) == typeof(ulong)) return Unsafe.As<T, ulong>(ref value).TryFormat(destination, out written);
        if (typeof(T) == typeof(byte)) return Unsafe.As<T, byte>(ref value).TryFormat(destination, out written);
        if (typeof(T) == typeof(sbyte)) return Unsafe.As<T, sbyte>(ref value).TryFormat(destination, out written);
        return false;
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ConvertToDouble(T value)
    {
        return value switch
        {
            bool bl => bl ? 1.0 : 0.0,
            byte b => b,
            sbyte sb => sb,
            short s => s,
            ushort us => us,
            int i => i,
            uint ui => ui,
            float f => f,
            long lo => lo,
            ulong ulo => ulo,
            double d => d,
            _ => Convert.ToDouble(value)
        };
    }
    /// <summary>
    /// 支持端序转换的数据解析
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override bool UpdateValueFromBytes(ReadOnlySpan<byte> data, bool isLittleEndian)
    {
        // 大多数设备是小端序，或大小为1字节，不需要翻转端序，直接快速读取
        if (data.Length < ValueSizeInBytes) throw new ArgumentException("变量数据长度不足");
        if (typeof(T) == typeof(bool))
        {
            bool value = false;
            foreach (byte b in data[..ValueSizeInBytes]) value |= b != 0;
            Value = (T)(object)value;
        }
        else if (isLittleEndian || ValueSizeInBytes == 1)
        {
            Value = MemoryMarshal.Read<T>(data);
        }
        else
        {
            // 需要翻转端序时，调用泛型安全的翻转读取方法
            Value = ReadWithByteSwap(data);
        }

        _sampleHistory.Add(Value);
        Volatile.Write(ref _valueUpdated, 1);
        return true;
    }
    /// <summary>
    /// 借助 BinaryPrimitives 实现无分配、无装箱的端序翻转读取
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private T ReadWithByteSwap(ReadOnlySpan<byte> data)
    {
        // 使用 Unsafe.As 变换类型，配合 typeof(T) 分支。
        if (typeof(T) == typeof(short))
        {
            short val = BinaryPrimitives.ReverseEndianness(MemoryMarshal.Read<short>(data));
            return Unsafe.As<short, T>(ref val);
        }
        if (typeof(T) == typeof(ushort))
        {
            ushort val = BinaryPrimitives.ReverseEndianness(MemoryMarshal.Read<ushort>(data));
            return Unsafe.As<ushort, T>(ref val);
        }
        if (typeof(T) == typeof(int))
        {
            int val = BinaryPrimitives.ReverseEndianness(MemoryMarshal.Read<int>(data));
            return Unsafe.As<int, T>(ref val);
        }
        if (typeof(T) == typeof(uint))
        {
            uint val = BinaryPrimitives.ReverseEndianness(MemoryMarshal.Read<uint>(data));
            return Unsafe.As<uint, T>(ref val);
        }
        if (typeof(T) == typeof(long))
        {
            long val = BinaryPrimitives.ReverseEndianness(MemoryMarshal.Read<long>(data));
            return Unsafe.As<long, T>(ref val);
        }
        if (typeof(T) == typeof(ulong))
        {
            ulong val = BinaryPrimitives.ReverseEndianness(MemoryMarshal.Read<ulong>(data));
            return Unsafe.As<ulong, T>(ref val);
        }
        if (typeof(T) == typeof(float))
        {
            // 单精度浮点数：先当做 Int32 翻转，再强转回 float
            int intVal = BinaryPrimitives.ReverseEndianness(MemoryMarshal.Read<int>(data));
            float val = Unsafe.As<int, float>(ref intVal);
            return Unsafe.As<float, T>(ref val);
        }
        if (typeof(T) == typeof(double))
        {
            // 双精度浮点数：先当做 Int64 翻转，再强转回 double
            long longVal = BinaryPrimitives.ReverseEndianness(MemoryMarshal.Read<long>(data));
            double val = Unsafe.As<long, double>(ref longVal);
            return Unsafe.As<double, T>(ref val);
        }

        // 兜底降级方案（基本不会触发，因为外层工厂限制了基本类型）
        return MemoryMarshal.Read<T>(data);
    }

    /// <summary>
    /// 将写入的字符串转换为值和发送字节，同时更新ValueHistory。标定时使用。
    /// </summary>
    /// <returns>表示转换后值的字节数组</returns>
    public override byte[]? StringToValue()
    {
        var bytes = EncodeValue(ValueString);
        UpdateValueFromBytes(bytes, true);
        ValueToString();
        return bytes;
    }

    public override byte[] EncodeValue(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("输入数值为空");
        text = text.Trim();
        T parsedValue = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ParseHex(text.AsSpan(2))
            : (T)(typeof(T) == typeof(bool)
                ? (object)(text switch { "0" => false, "1" => true, _ => bool.Parse(text) })
                : Convert.ChangeType(text, typeof(T), CultureInfo.CurrentCulture));
        double val = ConvertToDouble(parsedValue);
        if (!double.IsFinite(val)) throw new ArgumentOutOfRangeException(nameof(text), "不允许 NaN 或无穷大标定值");
        if (Symbol.MaxValue is { } maximum && CompareToLimit(parsedValue, val, maximum) > 0)
        {
            throw new ArgumentOutOfRangeException($"变量 {Symbol.Name} 写入值 {text} 大于上限 {Symbol.MaxValue}");
        }
        else if (Symbol.MinValue is { } minimum && CompareToLimit(parsedValue, val, minimum) < 0)
        {
            throw new ArgumentOutOfRangeException($"变量 {Symbol.Name} 写入值 {text} 小于下限 {Symbol.MinValue}");
        }

        byte[] bytes = new byte[ValueSizeInBytes];
        WriteValue(parsedValue, bytes);
        return bytes;
    }

    private static int CompareToLimit(T value, double approximate, double limit) =>
        approximate != limit ? approximate.CompareTo(limit) : value switch
        {
            long signed => new BigInteger(signed).CompareTo(new BigInteger(limit)),
            ulong unsigned => new BigInteger(unsigned).CompareTo(new BigInteger(limit)),
            _ => 0
        };

    private T ParseHex(ReadOnlySpan<char> digits)
    {
        if (!Symbol.CanDisplayHex) throw new FormatException($"{Symbol.Name} 的类型不支持十六进制输入");
        ulong bits = ulong.Parse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        if (ValueSizeInBytes < sizeof(ulong) && bits >> (ValueSizeInBytes * 8) != 0)
            throw new OverflowException($"{Symbol.Name} 的输入值超出 {Symbol.DataType} 的范围");

        object value = Symbol.DataType switch
        {
            ScalarType.Int8 => unchecked((sbyte)bits),
            ScalarType.Uint8 => (byte)bits,
            ScalarType.Int16 => unchecked((short)bits),
            ScalarType.Uint16 => (ushort)bits,
            ScalarType.Int32 => unchecked((int)bits),
            ScalarType.Uint32 => (uint)bits,
            ScalarType.Int64 => unchecked((long)bits),
            _ => bits
        };
        return (T)value;
    }

    private static void WriteValue(T value, Span<byte> bytes)
    {
        if (value is bool flag)
        {
            bytes.Clear();
            bytes[0] = flag ? (byte)1 : (byte)0;
        }
        else MemoryMarshal.Write(bytes, in value);
        if (!BitConverter.IsLittleEndian) bytes.Reverse();
    }

    public override bool MatchesDeviceValue(ReadOnlySpan<byte> encoded)
    {
        if (_sampleHistory.Count == 0) return false;
        Span<byte> current = stackalloc byte[ValueSizeInBytes];
        WriteValue(Value, current);
        return encoded.SequenceEqual(current);
    }

    public override string ValueToString()
    {
        if (_sampleHistory.Count == 0) return "";
        if (Volatile.Read(ref _valueUpdated) == 0 || Interlocked.Exchange(ref _valueUpdated, 0) == 0)
            return ValueString;

        ValueString = Symbol.IsDisplayingHex && Value is IFormattable number
            ? "0x" + number.ToString($"X{ValueSizeInBytes * 2}", CultureInfo.InvariantCulture)
            : Value.ToString() ?? "";

        return ValueString;
    }
    public override string ValueToStringWithoutUpdate()
    {
        if (_sampleHistory.Count == 0) return "";

        return Value.ToString() ?? "";
    }
    /// <summary>
    /// 测试用，添加随机数据
    /// </summary>
    public override void AddRandomData()
    {
        double r = Random.Shared.NextDouble() - 0.5;

        if (Value is bool bl)
        {
            Value = (T)(object)(r > 0 ? bl : !bl);
        }
        else if (Value is byte ub)
        {
            Value = (T)(object)(r > 0 ? (byte)(ub + 1) : (byte)(ub - 1));
        }
        else if (Value is sbyte sb)
        {
            Value = (T)(object)(r > 0 ? (sbyte)(sb + 1) : (sbyte)(sb - 1));
        }
        else if (Value is short s)
        {
            Value = (T)(object)(r > 0 ? (short)(s + 1) : (short)(s - 1));
        }
        else if (Value is ushort us)
        {
            Value = (T)(object)(r > 0 ? (ushort)(us + 1) : (ushort)(us - 1));
        }
        else if (Value is int i)
        {
            Value = (T)(object)(r > 0 ? (int)(i + 1) : (int)(i - 1));
        }
        else if (Value is uint ui)
        {
            Value = (T)(object)(r > 0 ? (uint)(ui + 1) : (uint)(ui - 1));
        }
        else if (Value is float f)
        {
            Value = (T)(object)(f += (float)r);
        }
        else if (Value is long l)
        {
            Value = (T)(object)(r > 0 ? (long)(l + 1) : (long)(l - 1));
        }
        else if (Value is ulong ul)
        {
            Value = (T)(object)(r > 0 ? (ulong)(ul + 1) : (ulong)(ul - 1));
        }
        else if (Value is double d)
        {
            Value = (T)(object)(d += r);
        }
        _sampleHistory.Add(Value);
        Volatile.Write(ref _valueUpdated, 1);
    }

    public override bool TryGetBitsValue(Span<byte> data)
    {
        if (_sampleHistory.Count == 0) return false;
        if (typeof(T) == typeof(bool))
        {
            data.Clear();
            if (data.Length > 0) data[0] = (bool)(object)Value ? (byte)1 : (byte)0;
            return true;
        }
        T tempValue = this.Value;
        ReadOnlySpan<byte> valueBytes = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<T, byte>(ref tempValue), ValueSizeInBytes);
        for (int i = 0; i < data.Length; i++)
        {
            // i >> 3 等价于 i / 8（定位到哪个字节）
            // i & 7  等价于 i % 8（定位到字节内的哪一位）
            data[i] = (byte)((valueBytes[i >> 3] >> (i & 7)) & 1);
        }
        return true;
    }
}
