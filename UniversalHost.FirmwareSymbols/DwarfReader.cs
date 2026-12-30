using System.Runtime.CompilerServices;
using UniversalHost.Localization;

namespace UniversalHost.FirmwareSymbols;

// Only materialize entries and attributes consumed by DwarfModelBuilder.
// Offsets stay relative to the original section, including the unit length field.
internal sealed class DwarfReader(RawImage image, Dictionary<string, ReadOnlyMemory<byte>> sections, Action checkBudget)
{
    private readonly record struct Field(uint Key, uint Form, ulong Constant)
    {
        // Fields that need neither value validation nor a unit-dependent width.
        public int Skip { get; } = Key is 0x72 or 0x73 ? 0 : Form switch
        {
            0xb or 0xc or 0x11 => 1,
            5 or 0x12 => 2,
            6 or 0x13 => 4,
            7 or 0x20 => 8,
            _ => 0
        };
        public bool Keep { get; } = Key is 3 or 9 or 11 or 12 or 13 or 0x22 or 0x2e or 0x2f or 0x31 or
            0x37 or 0x3c or 0x3e or 0x3f or 0x47 or 0x49 or 0x51 or 0x69 or 0x6b or 0x6e or 0x2001 or 0x2007;
    }

    private sealed record Abbreviation(uint Tag, bool Children, Field[] Fields, int Capacity);
    // Keep a validated location for type records, not a full object graph. The
    // model builder asks for them synchronously while the file is still in memory.
    private sealed record Unit(int Start, int End, int Version, int AddressSize, int OffsetSize, int StringBase);
    private sealed class Deferred(Unit unit, Abbreviation entry, int position)
    {
        public readonly Unit Unit = unit;
        public readonly Abbreviation Entry = entry;
        public readonly int Position = position;
        public List<int>? Children;
        public RawNode? Node;
    }

    private readonly Dictionary<int, Dictionary<ulong, Abbreviation>> _tables = [];
    private readonly Dictionary<int, Deferred> _deferred = [];
    private bool _indexTypes;
    private readonly HashSet<int> _versions = [];
    private readonly List<RawNode> _nodes = [];
    // String offsets are section-wide. IDs are reused only within a unit (prefix may change).
    private readonly Dictionary<int, string> _strings = [];
    private readonly Dictionary<ulong, string> _ids = [];
    private int _remaining = 500000;
    private int _start, _version, _addressSize, _offsetSize, _stringBase, _addressBase;
    private string _prefix = "info";

    private BinaryCursor Section(string name) => new(sections.GetValueOrDefault(name).Span, image.LittleEndian);

    public void Read(List<ReadOnlyMemory<byte>> types)
    {
        // Small sections cost less to decode directly than to index and revisit.
        var info = sections[".debug_info"];
        _indexTypes = info.Length >= 512 * 1024;
        if (_indexTypes) _deferred.EnsureCapacity(Math.Min(100000, info.Length / 16));
        ReadUnits(info, false);
        foreach (var section in types) ReadUnits(section, true);
        image.Nodes = _nodes;
        _ids.Clear();
        if (_deferred.Count != 0) image.Resolve = Resolve;
        image.DwarfVersions = [.. _versions];
        Array.Sort(image.DwarfVersions);
        image.TypesComplete = true;
    }

    private Dictionary<ulong, Abbreviation> Table(int offset)
    {
        if (_tables.TryGetValue(offset, out var table)) return table;
        var input = Section(".debug_abbrev");
        input.Take(offset);
        table = [];
        while (true)
        {
            ulong code = input.Leb();
            if (code == 0) break;
            checkBudget();
            uint tag = checked((uint)input.Leb());
            bool children = input.Byte() != 0;
            List<Field> fields = [];
            int capacity = 0;
            while (true)
            {
                uint key = checked((uint)input.Leb());
                uint form = checked((uint)input.Leb());
                if (key == 0 && form == 0) break;
                if (fields.Count >= 4096) throw new InvalidDataException(Strings.DwarfAttributeLimit);
                var field = new Field(key, form, form == 0x21 ? input.Leb(true) : 0);
                fields.Add(field);
                if (field.Keep) capacity++;
            }
            if (!table.TryAdd(code, new(tag, children, [.. fields], capacity))) throw new InvalidDataException(Strings.DuplicateAbbreviation);
        }
        _tables.Add(offset, table);
        return table;
    }

    private void ReadUnits(ReadOnlyMemory<byte> section, bool types)
    {
        var input = new BinaryCursor(section.Span, image.LittleEndian);
        while (input.Remaining > 0)
        {
            checkBudget();
            _ids.Clear();
            _start = input.Position;
            ulong length = input.Read(4);
            _offsetSize = length == uint.MaxValue ? 8 : 4;
            if (_offsetSize == 8) length = input.Read(8);
            int body = input.Position;
            var unit = new BinaryCursor(input.Take(checked((int)length)), image.LittleEndian);
            _version = (int)unit.Read(2);
            if (_version is < 2 or > 5) throw new InvalidDataException(Strings.DwarfVersion(_version));
            if (!types) _versions.Add(_version);
            int kind = _version == 5 ? unit.Byte() : types ? 2 : 1;
            if (_version == 5) _addressSize = unit.Byte();
            var table = Table(checked((int)unit.Read(_offsetSize)));
            if (_version < 5) _addressSize = unit.Byte();
            if (_addressSize is not (1 or 2 or 4 or 8)) throw new InvalidDataException(Strings.InvalidDwarfAddressSize);
            _stringBase = _addressBase = 0;
            _prefix = "info";
            if (kind is 2 or 6)
            {
                var signature = unit.Read(8).ToString("x");
                if (types) _prefix = "type:" + signature;
                image.Signatures[signature] = Id(checked((ulong)_start + unit.Read(_offsetSize)));
            }
            else if (kind is 4 or 5) unit.Take(8);
            else if (kind is not (1 or 3)) throw new InvalidDataException(Strings.UnknownDwarfUnit);
            ReadEntries(ref unit, body, table);
        }
    }

    private RawNode? Resolve(string id)
    {
        if (!id.StartsWith("info:", StringComparison.Ordinal) ||
            !int.TryParse(id.AsSpan(5), System.Globalization.NumberStyles.HexNumber, null, out var offset)) return null;
        return Materialize(offset);
    }

    // Only follow the nesting tree here (depth checked during scanning). Type
    // references, including cycles, are resolved by DwarfModelBuilder as before.
    private RawNode? Materialize(int offset)
    {
        if (!_deferred.TryGetValue(offset, out var record)) return null;
        if (record.Node != null) return record.Node;
        checkBudget();
        _prefix = "info";
        _start = record.Unit.Start;
        _version = record.Unit.Version;
        _addressSize = record.Unit.AddressSize;
        _offsetSize = record.Unit.OffsetSize;
        _stringBase = record.Unit.StringBase;
        var cursor = new BinaryCursor(sections[".debug_info"].Span[record.Position..record.Unit.End], image.LittleEndian);
        var node = new RawNode(record.Entry.Capacity) { ID = Id((ulong)offset), Tag = record.Entry.Tag, Version = _version };
        foreach (ref readonly var field in record.Entry.Fields.AsSpan())
        {
            ReadField(ref cursor, field, node);
            if (record.Entry.Fields.Length > 64) checkBudget();
        }
        record.Node = node;
        if (record.Children != null)
        {
            node.Children = new(record.Children.Count);
            foreach (int child in record.Children) node.Children.Add(Materialize(child)!);
        }
        return node;
    }

    private string Id(ulong offset)
    {
        if (_ids.TryGetValue(offset, out var id)) return id;
        return _ids[offset] = $"{_prefix}:{offset:x}";
    }

    private string DebugString(int offset)
    {
        if (_strings.TryGetValue(offset, out var text)) return text;
        return _strings[offset] = Section(".debug_str").StringAt(offset);
    }

    // A single import visits tens of thousands of entries. Compile both hot loops
    // once instead of triggering tier transitions during the first file.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void ReadEntries(ref BinaryCursor unit, int body, Dictionary<ulong, Abbreviation> table)
    {
        var parents = new Stack<(RawNode? Node, Deferred? Lazy)>();
        // Type sections and DWARF 5 units keep their signature and base handling.
        bool deferTypes = _indexTypes && _prefix == "info" && _version < 5;
        int end = body + unit.Position + unit.Remaining;
        Unit? context = null;
        while (unit.Remaining > 0)
        {
            checkBudget();
            if (--_remaining < 0) throw new InvalidDataException(Strings.DieCountExceeded);
            int offset = body + unit.Position;
            ulong code = unit.Leb();
            if (code == 0)
            {
                parents.TryPop(out _);
                continue;
            }
            if (!table.TryGetValue(code, out var entry)) throw new InvalidDataException(Strings.UnknownAbbreviation(code));
            RawNode? node = null;
            Deferred? lazy = null;
            // Skip scopes, functions and line information, but still visit their children.
            if (entry.Tag is 1 or 2 or 4 or 0xd or 0xf or 0x10 or 0x13 or 0x16 or 0x17 or 0x1c or
                0x21 or 0x24 or 0x26 or 0x34 or 0x35 or 0x37 or 0x42 or 0x47 or 0x4080)
            {
                parents.TryPeek(out var parent);
                if (deferTypes && entry.Tag != 0x34)
                {
                    if (context == null || context.StringBase != _stringBase)
                        context = new Unit(_start, end, _version, _addressSize, _offsetSize, _stringBase);
                    lazy = new(context, entry, body + unit.Position);
                    _deferred.Add(offset, lazy);
                    if (parent.Lazy != null) (parent.Lazy.Children ??= []).Add(offset);
                }
                else
                {
                    node = new(entry.Capacity) { ID = Id((ulong)offset), Tag = entry.Tag, Version = _version };
                    _nodes.Add(node);
                    if (parent.Node != null) (parent.Node.Children ??= []).Add(node);
                }
            }
            foreach (ref readonly var field in entry.Fields.AsSpan())
            {
                if (node == null && field.Skip != 0) unit.Take(field.Skip);
                else ReadField(ref unit, field, node, lazy?.Entry.Tag ?? 0);
                if (entry.Fields.Length > 64) checkBudget();
            }
            if (!entry.Children) continue;
            if (parents.Count >= 128) throw new InvalidDataException(Strings.DieDepthExceeded);
            parents.Push((node, lazy));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void ReadField(ref BinaryCursor input, in Field field, RawNode? node, uint deferredTag = 0)
    {
        uint key = field.Key;
        uint form = field.Form == 0x16 ? checked((uint)input.Leb()) : field.Form;
        bool keep = node != null && field.Keep;
        if (node != null && key == 2) node.HasLocation = true;
        if (node?.Tag == 0xd && key == 0x38) node.HasMemberLocation = true;

        // Block forms and exprloc. Unknown expressions must remain present.
        if (form is 3 or 4 or 9 or 10 or 0x18)
        {
            ulong size = form switch { 3 => input.Read(2), 4 => input.Read(4), 10 => input.Read(1), _ => input.Leb() };
            var bytes = input.Take(checked((int)size));
            if (node?.Tag == 0x34 && key == 2) node.Location = Expression(bytes, false);
            if (deferredTag == 0xd && key == 0x38) Expression(bytes, true);
            if (node?.Tag == 0xd && key == 0x38) node.MemberOffset = Expression(bytes, true);
            if (keep) node!.AddAttribute(key, default);
            return;
        }
        if (form == 8)
        {
            string text = input.ReadString(keep);
            if (keep) node!.AddAttribute(key, new(AttributeKind.Text, text));
            return;
        }
        if (form == 0x1e)
        {
            input.Take(16);
            if (keep) node!.AddAttribute(key, default);
            return;
        }

        ulong value = form switch
        {
            1 => input.Read(_addressSize),
            5 or 0x12 or 0x26 or 0x2a => input.Read(2),
            6 or 0x13 or 0x1c or 0x28 or 0x2c => input.Read(4),
            7 or 0x14 or 0x20 or 0x24 => input.Read(8),
            0xb or 0xc or 0x11 or 0x25 or 0x29 => input.Read(1),
            0xd => input.Leb(true),
            0xe or 0x17 or 0x1d or 0x1f => input.Read(_offsetSize),
            // DW_FORM_GNU_ref_alt / DW_FORM_GNU_strp_alt point outside this file.
            // Preserve the offset as a number without resolving it against local sections.
            0x1f20 or 0x1f21 => input.Read(_offsetSize),
            0xf or 0x15 or 0x1a or 0x1b or 0x22 or 0x23 => input.Leb(),
            0x10 => input.Read(_version == 2 ? _addressSize : _offsetSize),
            0x19 => 1,
            0x21 => field.Constant,
            0x27 or 0x2b => input.Read(3),
            _ => throw new InvalidDataException(Strings.UnsupportedDwarfForm(form))
        };
        if (key == 0x72) _stringBase = checked((int)value);
        if (key == 0x73) _addressBase = checked((int)value);
        if (key == 0x38 && node?.Tag == 0xd && form is 5 or 6 or 7 or 0xb or 0xd or 0xf or 0x21 && value <= long.MaxValue)
            node.MemberOffset = value;
        // Check indirect strings and reference overflow even for unused types.
        if (!keep && (deferredTag == 0 || !field.Keep ||
            form is not (0xe or 0x14 or 0x15 or 0x1a or 0x1f or >= 0x25 and <= 0x28))) return;
        RawAttribute attribute = form switch
        {
            0x10 => new(AttributeKind.Reference, Id(value)),
            >= 0x11 and <= 0x15 => new(AttributeKind.Reference, Id(checked((ulong)_start + value))),
            0x20 => new(AttributeKind.Reference, $"sig:{value:x}"),
            0xe => new(AttributeKind.Text, DebugString(checked((int)value))),
            0x1f => new(AttributeKind.Text, Section(".debug_line_str").StringAt(checked((int)value))),
            0x1a or >= 0x25 and <= 0x28 => new(AttributeKind.Text, IndexedString(value)),
            0x1c or 0x1d or 0x24 => new(),
            _ => new(AttributeKind.Number, null, unchecked((long)value))
        };
        node?.AddAttribute(key, attribute);
    }

    private string IndexedString(ulong index)
    {
        int offset = checked(_stringBase + (int)index * _offsetSize);
        return DebugString(Section(".debug_str_offsets").Offset(offset, _offsetSize));
    }

    // Only accept absolute addresses and constant additions, never runtime registers.
    private ulong? Expression(ReadOnlySpan<byte> bytes, bool member)
    {
        if (bytes.IsEmpty) return null;
        var expr = new BinaryCursor(bytes, image.LittleEndian);
        int op = expr.Byte();
        if (member)
        {
            if (op == 0x23)
            {
                ulong delta = expr.Leb();
                return expr.Remaining == 0 ? delta : null;
            }
            if (op != 0x10 && op is < 0x30 or > 0x4f) return null;
            ulong offset = op == 0x10 ? expr.Leb() : (ulong)(op - 0x30);
            return expr.Remaining == 1 && expr.Byte() == 0x22 ? offset : null;
        }
        ulong address;
        if (op == 3) address = expr.Read(_addressSize);
        else if (op == 0xa1)
            address = Section(".debug_addr").At(checked(_addressBase + (int)expr.Leb() * _addressSize), _addressSize);
        else return null;
        if (expr.Remaining == 0) return address;
        if (expr.Byte() != 0x23) return null;
        ulong addition = expr.Leb();
        return expr.Remaining == 0 && addition <= ulong.MaxValue - address ? address + addition : null;
    }
}
