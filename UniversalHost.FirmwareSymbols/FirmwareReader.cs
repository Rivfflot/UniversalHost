using System.IO.Compression;
using System.Text;
using UniversalHost.Localization;

namespace UniversalHost.FirmwareSymbols;

internal sealed class FirmwareReader(byte[] data, CancellationToken token)
{
    internal const int MaxBytes = 256 << 20;
    private readonly RawImage _image = new() { Platform = "Unknown", ABI = "Unknown" };
    private readonly Dictionary<string, ReadOnlyMemory<byte>> _sections = [];
    private readonly List<ReadOnlyMemory<byte>> _types = [];
    private readonly long _start = GC.GetAllocatedBytesForCurrentThread();
    private int _expanded;
    private string? _duplicate;

    private void CheckBudget()
    {
        token.ThrowIfCancellationRequested();
        if (GC.GetAllocatedBytesForCurrentThread() - _start > 768L << 20)
            throw new InvalidDataException(Strings.FirmwareAllocationLimit);
    }

    public RawImage Read()
    {
        if (data.AsSpan().StartsWith("\u007fELF"u8)) ReadElf();
        else ReadCoff();
        if (!_image.Linked) _image.Diagnostics.Add(Strings.UnlinkedFirmwareAddresses);
        if (_image.AddressUnitBits == 0) _image.Diagnostics.Add(Strings.UnknownTargetArchitecture);
        try
        {
            if (_duplicate != null) throw new InvalidDataException(Strings.DuplicateUnlinkedSection(_duplicate));
            if (_sections.GetValueOrDefault(".debug_info").IsEmpty)
                _image.Diagnostics.Add(Strings.NoDwarfVariableTypes);
            else
                new DwarfReader(_image, _sections, CheckBudget).Read(_types);
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException)
        {
            // A damaged debug section must never produce partially verified layouts.
            _image.Nodes = null;
            _image.Diagnostics.Add("DWARF: " + ex.Message);
        }
        CheckBudget();
        return _image;
    }

    private void AddSection(string name, int offset, int size, int compressionHeader = 0)
    {
        var reader = new BinaryCursor(data, _image.LittleEndian);
        reader.Slice(offset, size);
        ReadOnlyMemory<byte> section = data.AsMemory(offset, size);
        if (compressionHeader != 0)
        {
            var header = new BinaryCursor(section.Span, _image.LittleEndian);
            if (header.At(0) != 1 || size < compressionHeader) throw new InvalidDataException(Strings.UnsupportedElfCompression);
            int length = header.Offset(compressionHeader / 3, compressionHeader / 3);
            Reserve(length);
            using var source = new MemoryStream(data, offset + compressionHeader, size - compressionHeader);
            using var zlib = new ZLibStream(source, CompressionMode.Decompress);
            var buffer = new byte[length];
            zlib.ReadExactly(buffer);
            if (zlib.ReadByte() >= 0) throw new InvalidDataException(Strings.ElfLengthMismatch);
            section = buffer;
        }
        else Reserve(size);
        if (name == ".debug_types") _types.Add(section);
        else if (!_sections.TryAdd(name, section)) _duplicate = name;
    }

    private void Reserve(int size)
    {
        if (size > MaxBytes - _expanded) throw new InvalidDataException(Strings.DebugSectionTooLarge);
        _expanded += size;
    }

    private void ReadElf()
    {
        if (data[4] is not (1 or 2) || data[5] is not (1 or 2) || data[6] != 1)
            throw new InvalidDataException(Strings.InvalidElfHeader);
        bool wide = data[4] == 2;
        int width = wide ? 8 : 4;
        _image.Format = "ELF";
        _image.LittleEndian = data[5] == 1;
        _image.AddressBits = width * 8;
        var file = new BinaryCursor(data, _image.LittleEndian);
        _image.Linked = file.Word(16) == 2;
        int machine = file.Word(18);
        (_image.Platform, _image.ABI, _image.AddressUnitBits) = machine switch
        {
            141 => ("TI C28x", "EABI", 16),
            40 => ("ARM", "ARM ELF", 8),
            183 => ("AArch64", "ELF", 8),
            3 => ("EM_386", "ELF", 8),
            62 => ("EM_X86_64", "ELF", 8),
            243 => ("EM_RISCV", "ELF", 8),
            _ => ("Unknown", "Unknown", 0)
        };
        int table = file.Offset(wide ? 40 : 32, width);
        int stride = file.Word(wide ? 58 : 46);
        int count = file.Word(wide ? 60 : 48);
        int names = file.Word(wide ? 62 : 50);
        if (table != 0 && count == 0) count = file.Offset(checked(table + 8 + 3 * width), width);
        if (names == 0xffff) names = file.Offset(checked(table + 8 + 4 * width));
        if (count > 0 && (stride < (wide ? 64 : 40) || names >= count || count > 500000 || table == 0))
            throw new InvalidDataException(Strings.InvalidElfSections);
        file.Slice(table, checked(count * stride));
        int SectionOffset(int index) => table + index * stride;
        int offsetField = 8 + 2 * width, sizeField = offsetField + width;
        var strings = names == 0 ? default : new BinaryCursor(file.Slice(
            file.Offset(SectionOffset(names) + offsetField, width),
            file.Offset(SectionOffset(names) + sizeField, width)), _image.LittleEndian);
        int symbols = 0;
        for (int i = 1; i < count; i++)
        {
            CheckBudget();
            int p = SectionOffset(i);
            if (file.At(p + 4) == 2 && symbols == 0) symbols = p;
            if (names == 0) continue;
            string name = strings.StringAt(file.Offset(p));
            if (name.StartsWith(".zdebug_", StringComparison.Ordinal)) throw new InvalidDataException(Strings.UnsupportedZdebug);
            if (!name.StartsWith(".debug_", StringComparison.Ordinal)) continue;
            bool compressed = (file.At(p + 8, width) & 0x800) != 0;
            AddSection(name, file.Offset(p + offsetField, width), file.Offset(p + sizeField, width), compressed ? width * 3 : 0);
        }
        if (symbols == 0)
        {
            _image.Diagnostics.Add(Strings.MissingFullSymbolTable);
            return;
        }
        int link = file.Offset(symbols + sizeField + width);
        int entrySize = wide ? 24 : 16;
        int size = file.Offset(symbols + sizeField, width);
        if (link >= count || size % entrySize != 0) throw new InvalidDataException(Strings.InvalidElfSymbols);
        var entries = new BinaryCursor(file.Slice(file.Offset(symbols + offsetField, width), size), _image.LittleEndian);
        var labels = new BinaryCursor(file.Slice(file.Offset(SectionOffset(link) + offsetField, width),
            file.Offset(SectionOffset(link) + sizeField, width)), _image.LittleEndian);
        for (int p = entrySize; p < size; p += entrySize)
        {
            CheckBudget();
            int info = (int)entries.At(p + (wide ? 4 : 12), 1);
            int index = entries.Word(p + (wide ? 6 : 14));
            if ((info & 15) > 1 || index == 0 || index >= count || index >= 0xff00 ||
                (file.At(SectionOffset(index) + 8, width) & 6) != 2) continue;
            string name = labels.StringAt(entries.Offset(p));
            if (name.Length == 0 || name[0] == '$') continue;
            if ((info >> 4) is not (1 or 2))
            {
                _image.ExcludedSymbolNames!.Add(name);
                continue;
            }
            ulong length = entries.At(p + width * 2, width);
            // C28x ELF addresses count words, but symbol sizes count octets.
            if (machine == 141 && length % 2 != 0) throw new InvalidDataException(Strings.OddC28xSymbolSize(name));
            _image.Symbols.Add(new(name, entries.At(p + width, width), machine == 141 ? length / 2 : length));
        }
        _image.SymbolsComplete = _image.Linked;
    }

    private void ReadCoff()
    {
        var file = new BinaryCursor(data, true);
        int version = file.Word(0) - 0xc0;
        int flags = file.Word(18);
        if (version is not (1 or 2) || file.Word(20) != 0x9d || (flags & 0x200) != 0)
            throw new InvalidDataException(Strings.UnsupportedFirmwareFormat);
        _image.Format = $"TI COFF v{version}";
        _image.Platform = "TI C28x";
        _image.ABI = "COFF ABI";
        _image.AddressUnitBits = 16;
        _image.AddressBits = 32;
        _image.LittleEndian = true;
        _image.Linked = (flags & 2) != 0 && file.Word(16) == 28;
        int symbols = file.Offset(8), count = file.Offset(12);
        int strings = checked(symbols + count * 18);
        int length = file.Offset(strings);
        if (length < 4) throw new InvalidDataException(Strings.InvalidCoffStrings);
        var labels = new BinaryCursor(file.Slice(strings, length), true);
        int stride = version == 1 ? 40 : 48;
        var code = new bool[file.Word(2) + 1];
        int header = 22 + file.Word(16);
        for (int i = 1; i < code.Length; i++)
        {
            CheckBudget();
            int p = header + (i - 1) * stride;
            string name = CoffName(file, labels, p);
            code[i] = ((version == 1 ? file.Word(p + 36) : (int)file.At(p + 40)) & 0x20) != 0;
            if (name.StartsWith(".debug_", StringComparison.Ordinal))
                AddSection(name, file.Offset(p + 20), file.Offset(p + 16));
        }
        for (int i = 0; i < count;)
        {
            CheckBudget();
            int p = symbols + i * 18;
            i += 1 + data[p + 17];
            if (i > count) throw new InvalidDataException(Strings.InvalidCoffAuxiliary);
            int index = (short)file.Word(p + 12);
            int storage = data[p + 16];
            if (index <= 0 || index >= code.Length || code[index] || storage is not (2 or 3)) continue;
            string name = CoffName(file, labels, p);
            if (name.Length == 0 || name[0] is '.' or '$') continue;
            if (storage == 3) _image.ExcludedSymbolNames!.Add(name);
            else _image.Symbols.Add(new(name, file.At(p + 8), 0));
        }
        _image.SymbolsComplete = _image.Linked && count > 0;
    }

    private static string CoffName(BinaryCursor file, BinaryCursor labels, int p)
    {
        if (file.At(p) == 0)
        {
            int offset = file.Offset(p + 4);
            if (offset < 4) throw new InvalidDataException(Strings.InvalidCoffName);
            return labels.StringAt(offset);
        }
        var bytes = file.Slice(p, 8);
        int end = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]);
    }
}
