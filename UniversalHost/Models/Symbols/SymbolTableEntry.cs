namespace UniversalHost.Models.Symbols;

/// <summary>Symbol-table presentation only; saved identities always refer to Root.</summary>
public sealed record SymbolTableEntry(SymbolInfo Root, string Path, string Name, string TypeName,
    ulong? Address, ulong? Size, bool CanAdd = true)
{
    private readonly string _addressHex = Address.HasValue ? $"0x{Address:X8}" : string.Empty;

    public ulong? Address
    {
        get;
        init
        {
            field = value;
            _addressHex = value.HasValue ? $"0x{value:X8}" : string.Empty;
        }
    } = Address;

    internal string TypeCode { get; init; } = TypeName;
    public string AddressHex => _addressHex;
    public string SourceFileName => Root.SourceFileName;
}
