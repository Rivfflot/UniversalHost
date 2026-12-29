using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using UniversalHost.Symbols;

namespace UniversalHost.Models;

public abstract class MonitorSymbolRuntime(UserSymbolInfo symbol) : SymbolRuntime(symbol)
{
    /// <summary>供采样历史查询、CSV 导出和绘图共用。</summary>
    public abstract SampleHistoryBuffer SampleHistory { get; }
    public void ClearHistory()
    {
        SampleHistory.Clear();
        ValueString = "";
    }
    public abstract string ValueToString();
    /// <summary>按时间顺序格式化采样值，最旧值为 0。采样缺失时返回 null。</summary>
    public abstract string? FormatHistoryValue(int index);
    public abstract bool TryGetBitsValue(Span<byte> data);
    //TEST
    public abstract void AddRandomData();

    // ================= 工厂方法：动态创建强类型实例 =================
    public static MonitorSymbolRuntime CreateSymbolRuntime(UserSymbolInfo symbol, int maxSaveLen)
    {
        return symbol.DataType switch
        {
            ScalarType.Int8 => new MonitorSymbolRuntime<sbyte>(symbol, maxSaveLen),
            ScalarType.Uint8 => new MonitorSymbolRuntime<byte>(symbol, maxSaveLen),
            ScalarType.Int16 => new MonitorSymbolRuntime<short>(symbol, maxSaveLen),
            ScalarType.Uint16 => new MonitorSymbolRuntime<ushort>(symbol, maxSaveLen),
            ScalarType.Int32 => new MonitorSymbolRuntime<int>(symbol, maxSaveLen),
            ScalarType.Uint32 => new MonitorSymbolRuntime<uint>(symbol, maxSaveLen),
            ScalarType.Int64 => new MonitorSymbolRuntime<long>(symbol, maxSaveLen),
            ScalarType.Uint64 => new MonitorSymbolRuntime<ulong>(symbol, maxSaveLen),
            ScalarType.Float32 => new MonitorSymbolRuntime<float>(symbol, maxSaveLen),
            ScalarType.Float64 => new MonitorSymbolRuntime<double>(symbol, maxSaveLen),
            ScalarType.Boolean => new MonitorSymbolRuntime<bool>(symbol, maxSaveLen),
            _ => new MonitorSymbolRuntime<byte>(symbol, maxSaveLen),//Unknown
        };
    }
}

public sealed class MonitorSymbolRuntime<T> : MonitorSymbolRuntime where T : struct
{
    public T Value { get; private set; }
    private int _valueUpdated;
    private readonly SampleHistoryBuffer<T> _sampleHistory;
    public override SampleHistoryBuffer SampleHistory => _sampleHistory;

    public MonitorSymbolRuntime(UserSymbolInfo symbol, int maxSaveLen)
                                     : base(symbol)
    {
        _sampleHistory = new SampleHistoryBuffer<T>(maxSaveLen);
    }

    public override string? FormatHistoryValue(int index) =>
        (uint)index < (uint)_sampleHistory.Count ? _sampleHistory.GetChronologicalValue(index).ToString() : null;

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
        Value = Decode<T>(data, isLittleEndian);

        _sampleHistory.Add(Value);
        Volatile.Write(ref _valueUpdated, 1);
        return true;
    }

    public override string ValueToString()
    {
        if (_sampleHistory.Count == 0) return "";
        if (Volatile.Read(ref _valueUpdated) == 0 || Interlocked.Exchange(ref _valueUpdated, 0) == 0)
            return ValueString;

        ValueString = FormatValue(Value);

        return ValueString;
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
