using System;
using UniversalHost.FirmwareSymbols;

namespace UniversalHost.Models.Symbols;

/// <summary>Symbol-table presentation only; saved identities always refer to Root.</summary>
public sealed record SymbolTableEntry(FirmwareImage Image, FirmwareSymbol Root, string SourceFileName, string Path, string Name, string TypeName,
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

    public static Func<SymbolTableEntry, bool> CreateFilter(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return static _ => true;

        // 同一固件的行连续排列，共用文件名。每次更换搜索词时重新计算匹配结果。
        Tuple<string, bool>? lastFile = null;
        return row =>
        {
            var file = lastFile;
            if (file == null || !ReferenceEquals(file.Item1, row.SourceFileName))
                lastFile = file = Tuple.Create(row.SourceFileName, row.SourceFileName.Contains(text, StringComparison.OrdinalIgnoreCase));
            return file.Item2 || row.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                || row.TypeName.Contains(text, StringComparison.OrdinalIgnoreCase)
                || row.AddressHex.Contains(text, StringComparison.OrdinalIgnoreCase);
        };
    }
}
