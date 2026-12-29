using ReactiveUI;
using ReactiveUI.SourceGenerators;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using UniversalHost.FirmwareSymbols;

namespace UniversalHost.Models.Symbols;

public enum SymbolInputKind { Offset, ArrayIndex }

/// <summary>
/// 从固件文件读取的根符号信息；具体成员访问由 UserSymbolInfo 保存。
/// </summary>
public partial class SymbolInfo : ReactiveObject
{
    // 保存的固件路径，关联类型快照并区分不同目录中的同名文件。
    [Reactive] private string _sourceKey = string.Empty;
    // 根定义保留链接名称和类型 ID；成员路径不替代根符号身份。
    [Reactive] private FirmwareSymbol? _definition;
    [Reactive] private string _sourceFileName = string.Empty;
    [Reactive] private string _name = string.Empty;

    private uint _address;
    private string _addressHex = "0x00000000";
    public uint Address
    {
        get => _address;
        set
        {
            if (_address != value)
            {
                this.RaisePropertyChanging(nameof(Address));
                _address = value;
                _addressHex = $"0x{value:X8}";
                this.RaisePropertyChanged(nameof(Address));
            }
            this.RaisePropertyChanged(nameof(AddressHex));
        }
    }
    [Reactive] private uint _size = 0;
    [JsonIgnore] public string AddressHex => _addressHex;
    public static Func<SymbolInfo, bool> CreateSymbolInfoSearchFilter(string? searchText)
    {
        if (string.IsNullOrWhiteSpace(searchText))
        {
            return _ => true; // 显示所有项
        }

        return symbol =>
            symbol.Name?.Contains(searchText, StringComparison.OrdinalIgnoreCase) == true ||
            symbol.AddressHex.Contains(searchText, StringComparison.OrdinalIgnoreCase) ||
            symbol.SourceFileName?.Contains(searchText, StringComparison.OrdinalIgnoreCase) == true;
    }
}

/// <summary>
/// 在SymbolInfo的基础上增加了用户可自定义的信息
/// </summary>
public abstract partial class UserSymbolInfo : SymbolInfo
{
    internal static bool AffectsLayout(string? propertyName) => propertyName is
        nameof(DataType) or nameof(Address) or nameof(Offset) or nameof(Mode) or nameof(Access) or
        nameof(MemberPath) or nameof(Definition) or nameof(Target);

    public Guid Id { get; init; } = Guid.NewGuid();
    private uint _offset;
    public uint Offset
    {
        get => _offset;
        set
        {
            this.RaiseAndSetIfChanged(ref _offset, value);
            this.RaisePropertyChanged(nameof(ActualAddressHex));
        }
    }
    [JsonIgnore]
    public uint ActualAddress => Mode == AccessMode.Automatic
        ? checked((uint)(Access?.Address ?? throw new InvalidOperationException(Strings.NoResolvedAddressSavedForThis)))
        : checked(Address + Offset);
    [Reactive] private AccessMode _mode = AccessMode.Manual;
    [Reactive] private string _memberPath = string.Empty;
    private TargetInfo _target = new();
    public TargetInfo Target
    {
        get => _target;
        set
        {
            if (_target == value) return;
            this.RaiseAndSetIfChanged(ref _target, value);
            NotifyWidthChanged();
        }
    }

    [Reactive] private SymbolInputKind _inputKind;
    // One snapshot holds resolved address, bounds, scalar type and storage width.
    private AccessResolution? _access;
    public AccessResolution? Access
    {
        get => _access;
        set
        {
            if (_access == value) return;
            this.RaiseAndSetIfChanged(ref _access, value);
            NotifyWidthChanged();
        }
    }

    [JsonIgnore]
    public int StorageBits => Access is { StorageBits: 8 or 16 or 32 or 64 } access && access.Scalar == DataType
        ? access.StorageBits : DataType switch
        {
            ScalarType.Int16 or ScalarType.Uint16 => 16,
            ScalarType.Int32 or ScalarType.Uint32 or ScalarType.Float32 => 32,
            ScalarType.Int64 or ScalarType.Uint64 or ScalarType.Float64 => 64,
            ScalarType.Boolean => Math.Max(8, Target.AddressUnitBits),
            _ => 8
        };
    [JsonIgnore] public string RootName => Definition?.Name ?? Name;
    [JsonIgnore] public bool CanEditType => Mode == AccessMode.Manual;
    [JsonIgnore]
    public string ActualAddressHex
    {
        get
        {
            try { return $"0x{ActualAddress:X8}"; }
            catch (OverflowException) { return Strings.AddressOverflow; }
            catch (InvalidOperationException) { return Strings.MissingResolvedAddress; }
        }
    }

    public void RefreshAccessDisplay()
    {
        this.RaisePropertyChanged(nameof(CanEditType));
        this.RaisePropertyChanged(nameof(ActualAddressHex));
    }

    private void NotifyWidthChanged()
    {
        this.RaisePropertyChanged(nameof(StorageBits));
        this.RaisePropertyChanged(nameof(ValueWidth));
    }
    [JsonIgnore]
    public byte ValueWidth => DataType switch
    {
        ScalarType.Boolean => (byte)(StorageBits / 8),
        ScalarType.Int16 or ScalarType.Uint16 => 2,
        ScalarType.Int32 or ScalarType.Uint32 or ScalarType.Float32 => 4,
        ScalarType.Int64 or ScalarType.Uint64 or ScalarType.Float64 => 8,
        _ => 1
    };

    [Reactive] private string _alias = string.Empty;
    [Reactive] private string _unit = string.Empty;
    [Reactive] private string _description = string.Empty;
    private ScalarType _dataType = ScalarType.Unknown;
    public ScalarType DataType
    {
        get => _dataType;
        set
        {
            if (_dataType == value) return;
            this.RaiseAndSetIfChanged(ref _dataType, value);
            NotifyWidthChanged();
            this.RaisePropertyChanged(nameof(CanDisplayHex));
            this.RaisePropertyChanged(nameof(IsDisplayingHex));
        }
    }

    private bool _displayInHex;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DisplayInHex
    {
        get => _displayInHex;
        set
        {
            this.RaiseAndSetIfChanged(ref _displayInHex, value);
            this.RaisePropertyChanged(nameof(IsDisplayingHex));
        }
    }

    [JsonIgnore] public bool CanDisplayHex => DataType is ScalarType.Int8 or ScalarType.Uint8
        or ScalarType.Int16 or ScalarType.Uint16 or ScalarType.Int32 or ScalarType.Uint32
        or ScalarType.Int64 or ScalarType.Uint64;
    [JsonIgnore]
    public bool IsDisplayingHex
    {
        get => CanDisplayHex && DisplayInHex;
        set
        {
            if (CanDisplayHex) DisplayInHex = value;
        }
    }

    private readonly Dictionary<int, SymbolBitAlias> _bitAliases = [];
    private readonly Lock _bitAliasesGate = new();

    [JsonIgnore]
    public bool HasBitAliases
    {
        get
        {
            lock (_bitAliasesGate)
                return _bitAliases.Values.Any(bitAlias => !string.IsNullOrWhiteSpace(bitAlias.Alias));
        }
    }

    // 只保存非空别名；没有位别名的变量不输出此属性。
    [JsonPropertyName("BitAliases")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<int, string>? BitAliasesStorage
    {
        get
        {
            // 自动保存在线程池读取快照，窗口可能同时按需创建位别名。
            lock (_bitAliasesGate)
            {
                Dictionary<int, string>? aliases = null;
                foreach (var (index, bitAlias) in _bitAliases)
                {
                    var alias = bitAlias.Alias;
                    if (string.IsNullOrWhiteSpace(alias)) continue;
                    (aliases ??= [])[index] = alias;
                }
                return aliases;
            }
        }
        set
        {
            lock (_bitAliasesGate)
            {
                foreach (var bitAlias in _bitAliases.Values.ToArray())
                    bitAlias.Alias = string.Empty;

                if (value == null) return;
                foreach (var (index, alias) in value)
                {
                    if (index >= 0 && index < 64 && !string.IsNullOrWhiteSpace(alias))
                        GetBitAlias(index).Alias = alias;
                }
            }
        }
    }

    public SymbolBitAlias GetBitAlias(int index)
    {
        if (index < 0 || index >= 64)
            throw new ArgumentOutOfRangeException(nameof(index));

        lock (_bitAliasesGate)
        {
            if (!_bitAliases.TryGetValue(index, out var bitAlias))
            {
                bitAlias = new SymbolBitAlias(index, () =>
                {
                    this.RaisePropertyChanged(nameof(BitAliasesStorage));
                    this.RaisePropertyChanged(nameof(HasBitAliases));
                });
                _bitAliases.Add(index, bitAlias);
            }
            return bitAlias;
        }
    }

    public static Func<UserSymbolInfo, bool> CreateUserSymbolInfoSearchFilter(string? searchText)
    {
        if (string.IsNullOrWhiteSpace(searchText))
        {
            return _ => true; // 显示所有项
        }

        return symbol =>
            symbol.Name?.Contains(searchText, StringComparison.OrdinalIgnoreCase) == true ||
            symbol.AddressHex.Contains(searchText, StringComparison.OrdinalIgnoreCase) ||
            symbol.SourceFileName?.Contains(searchText, StringComparison.OrdinalIgnoreCase) == true ||
            symbol.Alias?.Contains(searchText, StringComparison.OrdinalIgnoreCase) == true ||
            symbol.Description?.Contains(searchText, StringComparison.OrdinalIgnoreCase) == true;
    }
}

/// <summary>
/// 由变量持有，各位监控窗口共享的位别名。
/// </summary>
public sealed class SymbolBitAlias : ReactiveObject
{
    private readonly Action _onAliasChanged;
    private string _alias = string.Empty;

    public int Index { get; }
    public string Alias
    {
        get => _alias;
        set
        {
            value ??= string.Empty;
            if (_alias == value) return;

            this.RaiseAndSetIfChanged(ref _alias, value);
            _onAliasChanged();
        }
    }

    internal SymbolBitAlias(int index, Action onAliasChanged)
    {
        Index = index;
        _onAliasChanged = onAliasChanged;
    }
}
