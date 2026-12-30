using System.Security.Cryptography;
using UniversalHost.Localization;

namespace UniversalHost.FirmwareSymbols;

public sealed class FirmwareParser(ParseOptions? options = null)
{
    private readonly ParseOptions _options = options ?? new();

    public async Task<FirmwareImage> ParseAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_options.Timeout, TimeSpan.Zero);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.Timeout);
        try
        {
            return await Task.Run(() => Parse(Path.GetFullPath(path), timeout.Token), timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(Strings.FirmwareParseTimeout(_options.Timeout.TotalSeconds));
        }
    }

    private static FirmwareImage Parse(string path, CancellationToken token)
    {
        using var file = File.OpenRead(path);
        long length = file.Length;
        if (length is < 22 or > FirmwareReader.MaxBytes)
            throw new InvalidDataException(Strings.InvalidFirmwareSize);
        byte[] data = GC.AllocateUninitializedArray<byte>((int)length);
        for (int offset = 0; offset < data.Length; offset += 65536)
        {
            token.ThrowIfCancellationRequested();
            file.ReadExactly(data.AsSpan(offset, Math.Min(65536, data.Length - offset)));
        }
        token.ThrowIfCancellationRequested();
        var raw = new FirmwareReader(data, token).Read();
        raw.Sha256 = Convert.ToHexStringLower(SHA256.HashData(data));
        var image = new DwarfModelBuilder(raw, token).Build(path);
        token.ThrowIfCancellationRequested();
        return image;
    }
}

internal sealed class RawImage
{
    public string Format { get; set; } = "";
    public string Platform { get; set; } = "";
    public string ABI { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public int AddressUnitBits { get; set; }
    public int AddressBits { get; set; }
    public bool LittleEndian { get; set; }
    public bool Linked { get; set; }
    public bool SymbolsComplete { get; set; }
    public bool TypesComplete { get; set; }
    public List<RawSymbol> Symbols { get; set; } = [];
    public List<string>? ExcludedSymbolNames { get; set; } = [];
    public Func<string, RawNode?>? Resolve { get; set; }
    public List<RawNode>? Nodes { get; set; }
    public Dictionary<string, string> Signatures { get; set; } = [];
    public List<string> Diagnostics { get; set; } = [];
    public int[] DwarfVersions { get; set; } = [];
}
internal sealed record RawSymbol(string Name, ulong Address, ulong Size);
internal sealed class RawNode(int capacity)
{
    // Most entries carry only a name, a type and one or two constants.
    private readonly RawAttribute[] _attributes = capacity == 0 ? [] : new RawAttribute[capacity];
    private int _count;

    public void AddAttribute(uint key, RawAttribute value) => _attributes[_count++] = value with { Key = key };

    public bool TryGetAttribute(uint key, out RawAttribute value)
    {
        // Last occurrence wins, as with dictionary assignment.
        for (int i = _count - 1; i >= 0; i--)
        {
            if (_attributes[i].Key != key) continue;
            value = _attributes[i];
            return true;
        }
        value = default;
        return false;
    }

    public string ID { get; set; } = "";
    public uint Tag { get; set; }
    public int Version { get; set; }
    public bool HasMemberLocation { get; set; }
    public List<RawNode>? Children { get; set; }
    public ulong? Location { get; set; }
    public bool HasLocation { get; set; }
    public ulong? MemberOffset { get; set; }
}
internal enum AttributeKind : byte { Unknown, Text, Reference, Number }

internal readonly record struct RawAttribute(AttributeKind Kind, string? Value, long Integer = 0, uint Key = 0)
{
    public string? Text => Kind == AttributeKind.Text ? Value : null;
    public string Ref => Kind == AttributeKind.Reference ? Value! : "";
    public long? Number => Kind == AttributeKind.Number ? Integer : null;
}
