using UniversalHost.Localization;

namespace UniversalHost.FirmwareSymbols;

// Numeric values are persisted in project files; keep their existing meanings.
public enum ScalarType
{
    Int8 = 0,
    Uint8 = 1,
    Int16 = 2,
    Uint16 = 3,
    Int32 = 4,
    Uint32 = 5,
    Int64 = 6,
    Uint64 = 7,
    Float32 = 8,
    Float64 = 9,
    Boolean = 10,
    Unknown = 11
}
public enum LayoutKind { Unsupported, Scalar, Enumeration, Array, Structure, Union, Pointer }
public enum AccessStatus { Unverified, Verified, Conflict, Unsupported, MissingMember, OutOfBounds, InvalidPath }
public enum AccessMode { Manual, Automatic }

public sealed record TargetInfo
{
    public string Format { get; init; } = "Unknown";
    public string Platform { get; init; } = "Unknown";
    public string Abi { get; init; } = "Unknown";
    public int AddressUnitBits { get; init; }
    public int AddressBits { get; init; }
    public bool LittleEndian { get; init; }
    public bool Linked { get; init; }
}

public sealed record ArrayDimension(long LowerBound, ulong? Count, ulong? StrideUnits);
public sealed record MemberLayout(string Name, string TypeId, ulong? OffsetUnits, bool BitField, string Reason = "");

// References use IDs rather than nested objects: recursive types remain finite
// and the exact same graph can be persisted without a serializer-specific model.
public sealed record TypeLayout
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public LayoutKind Kind { get; init; }
    public ScalarType Scalar { get; init; } = ScalarType.Unknown;
    public int StorageBits { get; init; }
    public ulong? SizeUnits { get; init; }
    public string ElementTypeId { get; init; } = "";
    public ArrayDimension[] Dimensions { get; init; } = [];
    public MemberLayout[] Members { get; init; } = [];
    public bool Complete { get; init; }
    public string Reason { get; init; } = "";
}

public sealed record FirmwareSymbol
{
    public string Name { get; init; } = "";
    public string LinkageName { get; init; } = "";
    public string TypeId { get; init; } = "";
    public ulong Address { get; init; }
    public ulong SizeUnits { get; init; }
    public AccessStatus Status { get; init; }
    public string Reason { get; init; } = Strings.MissingVariableDebugInfo;
}

public sealed record FirmwareImage
{
    public string SourcePath { get; init; } = "";
    public string Sha256 { get; init; } = "";
    public TargetInfo Target { get; init; } = new();

    // 符号数组发布后只读。with 复制时共享索引，替换数组时重新构建。
    [System.Text.Json.Serialization.JsonIgnore]
    private RootIndex Index { get; init; } = RootIndex.Empty;
    public FirmwareSymbol[] Symbols
    {
        get => Index.Symbols;
        init => Index = new RootIndex(value);
    }

    // Transient parser diagnostics, never selectable or stored in project files.
    [System.Text.Json.Serialization.JsonIgnore]
    public string[] ExcludedSymbolNames { get; init; } = [];
    public Dictionary<string, TypeLayout> Types { get; init; } = [];
    public string[] Diagnostics { get; init; } = [];
    public int[] DwarfVersions { get; init; } = [];
    public bool SymbolsComplete { get; init; }
    public bool TypesComplete { get; init; }

    public (FirmwareSymbol? Symbol, bool Ambiguous) FindRoot(string name, bool linkageOnly) =>
        Index.Find(name, linkageOnly);

    private sealed class RootIndex : IEquatable<RootIndex>
    {
        public static readonly RootIndex Empty = new([]);
        public FirmwareSymbol[] Symbols { get; }
        private readonly Dictionary<string, Matches> _names;

        // 保持 FirmwareImage 原有的数组引用相等语义，索引内容不参与比较。
        public bool Equals(RootIndex? other) => ReferenceEquals(Symbols, other?.Symbols);
        public override bool Equals(object? obj) => obj is RootIndex other && Equals(other);
        public override int GetHashCode() => Symbols.GetHashCode();

        // 有链接名时只查链接名，否则查两者的并集。同一符号的两个名称相同时只计一次。
        private struct Matches
        {
            public FirmwareSymbol? Linkage;
            public FirmwareSymbol? Any;
            public bool MultipleLinkages;
            public bool Multiple;
        }

        public RootIndex(FirmwareSymbol[] symbols)
        {
            Symbols = symbols;
            _names = new(symbols.Length, StringComparer.Ordinal);
            foreach (var symbol in symbols)
            {
                Add(symbol.LinkageName, symbol, true);
                if (symbol.Name != symbol.LinkageName) Add(symbol.Name, symbol, false);
            }
        }

        private void Add(string name, FirmwareSymbol symbol, bool linkage)
        {
            _names.TryGetValue(name, out var matches);
            matches.Multiple |= matches.Any != null;
            matches.Any = symbol;
            if (linkage)
            {
                matches.MultipleLinkages |= matches.Linkage != null;
                matches.Linkage = symbol;
            }
            _names[name] = matches;
        }

        public (FirmwareSymbol? Symbol, bool Ambiguous) Find(string name, bool linkageOnly)
        {
            _names.TryGetValue(name, out var matches);
            if (linkageOnly ? matches.MultipleLinkages : matches.Multiple) return (null, true);
            return (linkageOnly ? matches.Linkage : matches.Any, false);
        }
    }
}

public sealed record AccessResolution
{
    public AccessStatus Status { get; init; }
    public string Reason { get; init; } = "";
    public string Path { get; init; } = "";
    public ulong Address { get; init; }
    public ulong OffsetUnits { get; init; }
    public ulong SizeUnits { get; init; }
    public ScalarType Scalar { get; init; } = ScalarType.Unknown;
    public int StorageBits { get; init; }
    public string TypeId { get; init; } = "";
    public bool IsDefinitivelyInvalid => Status is AccessStatus.MissingMember or AccessStatus.OutOfBounds;
}

public sealed record ParseOptions
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(45);
}
