using ReactiveUI;
using ReactiveUI.SourceGenerators;
using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using UniversalHost.FirmwareSymbols;

namespace UniversalHost.Models.Symbols;

public sealed partial class CalibrateSymbolInfo : UserSymbolInfo
{
    [Reactive] private double? _maxValue;
    [Reactive] private double? _minValue;

    [Reactive] private string _additiveStep = "1";
    [Reactive] private string _multiplicativeStep = "2";
}

public enum CalibrationStep { Subtract, Add, Divide, Multiply }

public abstract class CalibrateSymbolRuntime : SymbolRuntime<CalibrateSymbolInfo>
{
    protected CalibrateSymbolRuntime(CalibrateSymbolInfo symbol) : base(symbol) { }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            this.RaiseAndSetIfChanged(ref _isBusy, value);
            this.RaisePropertyChanged(nameof(CanStep));
        }
    }
    protected bool NeedsUpload { get; private set; }
    protected bool HasDeviceValue { get; private set; }
    public bool CanStep => !IsBusy && !NeedsUpload && Symbol.DataType != ScalarType.Unknown;
    public bool CanScale => Symbol.DataType is not (ScalarType.Unknown or ScalarType.Boolean);
    public bool IsPending => NeedsUpload || (!string.IsNullOrWhiteSpace(ValueString) && !IsConfirmed());

    public override string ValueString
    {
        get => base.ValueString;
        set
        {
            base.ValueString = value;
            this.RaisePropertyChanged(nameof(IsPending));
        }
    }

    public void ResetDeviceValue()
    {
        HasDeviceValue = false;
        NeedsUpload = false;
        ValueString = "";
        this.RaisePropertyChanged(nameof(CanStep));
    }

    public void MarkWriteUncertain()
    {
        NeedsUpload = true;
        this.RaisePropertyChanged(nameof(IsPending));
        this.RaisePropertyChanged(nameof(CanStep));
    }

    protected void Confirm(string text)
    {
        HasDeviceValue = true;
        NeedsUpload = false;
        ValueString = text;
        this.RaisePropertyChanged(nameof(CanStep));
    }

    protected abstract bool IsConfirmed();
    public abstract bool TryEncodeValue(string text, out byte[] bytes, [NotNullWhen(false)] out string? error);

    public abstract bool MatchesDeviceValue(ReadOnlySpan<byte> encoded);
    public abstract string ValueToStringWithoutUpdate();
    public abstract bool TryCalculateStep(CalibrationStep operation, out string candidate, [NotNullWhen(false)] out string? error);

    public static CalibrateSymbolRuntime CreateSymbolRuntime(CalibrateSymbolInfo symbol)
    {
        return symbol.DataType switch
        {
            ScalarType.Int8 => new CalibrateSymbolRuntime<sbyte>(symbol),
            ScalarType.Uint8 => new CalibrateSymbolRuntime<byte>(symbol),
            ScalarType.Int16 => new CalibrateSymbolRuntime<short>(symbol),
            ScalarType.Uint16 => new CalibrateSymbolRuntime<ushort>(symbol),
            ScalarType.Int32 => new CalibrateSymbolRuntime<int>(symbol),
            ScalarType.Uint32 => new CalibrateSymbolRuntime<uint>(symbol),
            ScalarType.Int64 => new CalibrateSymbolRuntime<long>(symbol),
            ScalarType.Uint64 => new CalibrateSymbolRuntime<ulong>(symbol),
            ScalarType.Float32 => new CalibrateSymbolRuntime<float>(symbol),
            ScalarType.Float64 => new CalibrateSymbolRuntime<double>(symbol),
            ScalarType.Boolean => new CalibrateSymbolRuntime<bool>(symbol),
            _ => new CalibrateSymbolRuntime<byte>(symbol),//Unknown
        };
    }
}

public sealed class CalibrateSymbolRuntime<T>(CalibrateSymbolInfo symbol) : CalibrateSymbolRuntime(symbol) where T : struct, IParsable<T>
{
    public T Value { get; private set; }

    protected override bool IsConfirmed() =>
        HasDeviceValue && TryParseValue(ValueString, out var value, out _) && Value.Equals(value);

    public override bool UpdateValueFromBytes(ReadOnlySpan<byte> data, bool isLittleEndian)
    {
        Value = Decode<T>(data, isLittleEndian);
        Confirm(FormatValue(Value));
        return true;
    }

    public override string ValueToStringWithoutUpdate() => HasDeviceValue ? Value.ToString() ?? "" : "";

    public override bool TryCalculateStep(CalibrationStep operation, out string candidate, [NotNullWhen(false)] out string? error)
    {
        candidate = "";
        if (!CanStep)
        {
            error = Strings.StepUnavailable;
            return false;
        }
        if (!TryParseValue(ValueString, out var current, out error)) return false;
        bool scale = operation is CalibrationStep.Multiply or CalibrationStep.Divide;
        if (typeof(T) == typeof(bool))
        {
            if (scale)
            {
                error = Strings.StepUnavailable;
                return false;
            }
            candidate = operation == CalibrationStep.Add ? "1" : "0";
            return true;
        }

        var culture = CultureInfo.CurrentCulture;
        string input = scale ? Symbol.MultiplicativeStep : Symbol.AdditiveStep;
        if (typeof(T) == typeof(float) || typeof(T) == typeof(double))
        {
            if (!double.TryParse(input, NumberStyles.Float, culture, out double step) ||
                !double.IsFinite(step) || step <= (scale ? 1 : 0))
            {
                error = Strings.InvalidCalibrationStep;
                return false;
            }
            double result = Calculate(Convert.ToDouble(current), step, operation);
            candidate = typeof(T) == typeof(float) ? ((float)result).ToString("R", culture) : result.ToString("R", culture);
            return true;
        }

        if (!decimal.TryParse(input, NumberStyles.Float, culture, out decimal amount) ||
            (scale ? amount <= 1 : amount <= 0 || amount != decimal.Truncate(amount)))
        {
            error = Strings.InvalidCalibrationStep;
            return false;
        }
        decimal integer = Convert.ToDecimal(current);
        // 避免极大步长或倍率使 decimal 中间运算溢出。目标类型范围由下发预检判断。
        if ((!scale && amount > decimal.MaxValue - Math.Abs(integer)) ||
            (operation == CalibrationStep.Multiply && integer != 0 && amount > decimal.MaxValue / Math.Abs(integer)))
        {
            error = Strings.InputOutOfRange;
            return false;
        }
        decimal next = Calculate(integer, amount, operation);
        candidate = decimal.Round(next, 0, MidpointRounding.AwayFromZero).ToString("0", culture);
        return true;
    }

    private static TNumber Calculate<TNumber>(TNumber value, TNumber step, CalibrationStep operation)
        where TNumber : INumber<TNumber> => operation switch
        {
            CalibrationStep.Add => value + step,
            CalibrationStep.Subtract => value - step,
            CalibrationStep.Multiply => value * step,
            CalibrationStep.Divide => value / step,
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };

    private bool TryParseValue(string text, out T value, [NotNullWhen(false)] out string? error)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = Strings.EnterAValue;
            return false;
        }
        text = text.Trim();
        error = null;
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (!Symbol.CanDisplayHex)
            {
                error = Strings.DoesNotSupportHexadecimalInput(Symbol.Name);
                return false;
            }
            if (ulong.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var bits)
                && (ValueSizeInBytes == sizeof(ulong) || bits >> (ValueSizeInBytes * 8) == 0))
            {
                value = FromBits(bits);
                return true;
            }
        }
        else if (typeof(T) == typeof(bool) && text is "0" or "1")
        {
            value = (T)(object)(text == "1");
            return true;
        }
        else if (T.TryParse(text, CultureInfo.CurrentCulture, out value)) return true;

        error = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || double.TryParse(text, out _)
            ? Strings.InputOutOfRange : Strings.InvalidValue(text);
        return false;
    }

    private bool IsInRange(T value)
    {
        if (Symbol.MinValue > Symbol.MaxValue) return false;
        double val = Convert.ToDouble(value);
        return double.IsFinite(val)
            && (Symbol.MaxValue is not { } max || CompareToLimit(value, val, max) <= 0)
            && (Symbol.MinValue is not { } min || CompareToLimit(value, val, min) >= 0);
    }

    public override bool TryEncodeValue(string text, out byte[] bytes, [NotNullWhen(false)] out string? error)
    {
        bytes = [];
        if (!TryParseValue(text, out var value, out error)) return false;
        if (!IsInRange(value))
        {
            error = Strings.InputOutOfRange;
            return false;
        }

        bytes = new byte[ValueSizeInBytes];
        WriteValue(value, bytes);
        return true;
    }

    private static int CompareToLimit(T value, double approximate, double limit) =>
        value switch
        {
            // 限值与设备值按相同精度比较，避免 0.1f 被判定为大于 0.1。
            float single => single.CompareTo((float)limit),
            long signed when approximate == limit => new BigInteger(signed).CompareTo(new BigInteger(limit)),
            ulong unsigned when approximate == limit => new BigInteger(unsigned).CompareTo(new BigInteger(limit)),
            _ => approximate.CompareTo(limit)
        };

    private T FromBits(ulong bits)
    {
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
        if (!HasDeviceValue || NeedsUpload) return false;
        Span<byte> current = stackalloc byte[ValueSizeInBytes];
        WriteValue(Value, current);
        return encoded.SequenceEqual(current);
    }

}
