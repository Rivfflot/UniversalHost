using System.Runtime.CompilerServices;
using UniversalHost.Localization;

namespace UniversalHost.FirmwareSymbols;

internal sealed class DwarfModelBuilder(RawImage raw, CancellationToken token = default)
{
    private readonly RawImage _raw = raw;
    private readonly Dictionary<string, RawNode> _nodes = (raw.Nodes ?? []).ToDictionary(n => n.ID);
    private readonly Dictionary<string, TypeLayout> _types = [];
    private readonly HashSet<string> _building = [];
    private readonly HashSet<string> _invalidCycles = [];
    private readonly CancellationToken _token = token;
    private const uint Name = 3, Size = 11, Type = 73, Encoding = 62;

    public FirmwareImage Build(string path)
    {
        var variables = CollectVariables(out var names);
        var symbols = MatchSymbols(variables, names);
        var excluded = IncludeDebugVariables(variables, symbols);
        excluded.Remove("");
        return new FirmwareImage
        {
            SourcePath = path,
            Sha256 = _raw.Sha256,
            Target = new TargetInfo
            {
                Format = _raw.Format,
                Platform = _raw.Platform,
                Abi = _raw.ABI,
                AddressBits = _raw.AddressBits,
                AddressUnitBits = _raw.AddressUnitBits,
                Linked = _raw.Linked,
                LittleEndian = _raw.LittleEndian
            },
            Symbols = symbols.ToArray(),
            ExcludedSymbolNames = [.. excluded],
            Types = _types,
            Diagnostics = _raw.Diagnostics.ToArray(),
            SymbolsComplete = _raw.SymbolsComplete,
            TypesComplete = _raw.TypesComplete && variables.Count > 0,
            DwarfVersions = _raw.DwarfVersions
        };
    }

    // Keep the full node scan separate from symbol matching and layout construction.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private List<RawNode> CollectVariables(out HashSet<string> names)
    {
        List<RawNode> variables = [];
        names = [];
        foreach (var variable in _raw.Nodes ?? [])
        {
            if (variable.Tag != 0x34) continue;
            _token.ThrowIfCancellationRequested();
            variable.Location = InheritedLocation(variable);
            if (variable.Location.HasValue) variables.Add(variable);
            names.Add(LinkName(variable));
        }
        return variables;
    }

    private List<FirmwareSymbol> MatchSymbols(List<RawNode> variables, HashSet<string> names)
    {
        var byAddress = variables.ToLookup(n => n.Location!.Value);
        List<FirmwareSymbol> symbols = new(_raw.Symbols.Count);
        foreach (var s in _raw.Symbols)
        {
            _token.ThrowIfCancellationRequested();
            RawNode? candidate = null;
            bool conflictingDefinitions = false;
            foreach (var n in byAddress[s.Address])
            {
                if (LinkName(n) != s.Name && Text(n, Name) != s.Name) continue;
                if (candidate == null)
                    candidate = n;
                else if (Text(candidate, Name) != Text(n, Name) ||
                    !HaveEquivalentLayouts(Reference(candidate, Type), Reference(n, Type)))
                {
                    conflictingDefinitions = true;
                    break;
                }
            }
            var symbol = new FirmwareSymbol
            {
                Name = s.Name,
                LinkageName = s.Name,
                Address = s.Address,
                SizeUnits = s.Size
            };
            if (conflictingDefinitions)
                symbol = symbol with { Status = AccessStatus.Conflict, Reason = Strings.AmbiguousDwarfDefinition };
            else if (candidate == null && names.Contains(s.Name))
                symbol = symbol with { Reason = Strings.DwarfLocationMismatch };
            else if (candidate != null)
            {
                var n = candidate;
                var typeId = Reference(n, Type);
                var t = BuildType(typeId);
                bool conflict = s.Size != 0 && t.SizeUnits.HasValue && s.Size != t.SizeUnits;
                symbol = symbol with
                {
                    Name = Text(n, Name).Length > 0 ? Text(n, Name) : s.Name,
                    TypeId = typeId,
                    SizeUnits = s.Size != 0 ? s.Size : t.SizeUnits ?? 0,
                    Status = conflict ? AccessStatus.Conflict : AccessStatus.Verified,
                    Reason = conflict ? Strings.DwarfWidthMismatch : ""
                };
            }
            if (!_raw.Linked || _raw.AddressUnitBits == 0)
                symbol = symbol with { Status = AccessStatus.Unverified, Reason = !_raw.Linked ? Strings.UnlinkedDeviceAddress : Strings.UnknownAddressUnit };
            symbols.Add(symbol);
        }
        return symbols;
    }

    private HashSet<string> IncludeDebugVariables(List<RawNode> variables, List<FirmwareSymbol> symbols)
    {
        // A fixed DW_OP_addr definition may survive after .symtab stripping.
        // Import it, but never infer deletion from an incomplete symbol table.
        HashSet<(ulong Address, string Name)> imported = [];
        foreach (var symbol in symbols)
        {
            imported.Add((symbol.Address, symbol.LinkageName));
            imported.Add((symbol.Address, symbol.Name));
        }
        var excluded = new HashSet<string>(_raw.ExcludedSymbolNames ?? []);
        foreach (var n in variables)
        {
            _token.ThrowIfCancellationRequested();
            // A stripped symbol table must not let private DWARF variables
            // bypass the container reader's global-symbol filter.
            if (Number(n, 0x3f) != 1)
            {
                if (!imported.Contains((n.Location!.Value, LinkName(n))) && !imported.Contains((n.Location.Value, Text(n, Name))))
                {
                    excluded.Add(LinkName(n));
                    excluded.Add(Text(n, Name));
                }
                continue;
            }
            if (imported.Contains((n.Location!.Value, LinkName(n))) || imported.Contains((n.Location.Value, Text(n, Name)))) continue;
            string typeId = Reference(n, Type);
            var type = BuildType(typeId);
            symbols.Add(new FirmwareSymbol
            {
                Name = Text(n, Name),
                LinkageName = LinkName(n),
                Address = n.Location!.Value,
                TypeId = typeId,
                SizeUnits = type.SizeUnits ?? 0,
                Status = _raw.Linked && _raw.AddressUnitBits != 0 ? AccessStatus.Verified : AccessStatus.Unverified,
                Reason = _raw.Linked ? "" : Strings.UnlinkedDeviceAddress
            });
        }
        return excluded;
    }

    private bool Find(string id, out RawNode node)
    {
        if (_nodes.TryGetValue(id, out node!)) return true;
        if (_raw.Resolve?.Invoke(id) is not { } resolved) return false;
        node = resolved;
        _nodes.Add(id, resolved);
        return true;
    }

    private ulong? InheritedLocation(RawNode n, HashSet<string>? seen = null)
    {
        if (seen != null && (!seen.Add(n.ID) || seen.Count > 128)) return null;
        if (n.Location.HasValue || n.HasLocation) return n.Location;
        ReadOnlySpan<uint> references = [0x47, 0x31];
        foreach (uint attr in references)
            if (n.TryGetAttribute(attr, out var reference) && Find(reference.Ref, out var target))
            {
                seen ??= [n.ID];
                var location = InheritedLocation(target, seen);
                if (location.HasValue) return location;
            }
        return null;
    }
    private string LinkName(RawNode n)
    {
        ReadOnlySpan<uint> attributes = [0x6e, 0x2001, 0x2007, Name];
        foreach (uint attribute in attributes)
        {
            string name = Text(n, attribute);
            if (name.Length > 0) return name;
        }
        return "";
    }

    private RawAttribute? Attribute(RawNode n, uint attr, HashSet<string>? seen = null)
    {
        if (seen != null && (!seen.Add(n.ID) || seen.Count > 128)) return null;
        if (n.TryGetAttribute(attr, out var value)) return value;
        ReadOnlySpan<uint> references = [0x47, 0x31];
        foreach (uint reference in references)
            if (n.TryGetAttribute(reference, out var origin) && Find(origin.Ref, out var target))
            {
                seen ??= [n.ID];
                var inherited = Attribute(target, attr, seen);
                if (inherited.HasValue) return inherited;
            }
        return null;
    }
    private string Text(RawNode n, uint attr) => Attribute(n, attr)?.Text ?? "";
    private long? Number(RawNode n, uint attr) => Attribute(n, attr)?.Number;
    private string Reference(RawNode n, uint attr)
    {
        var reference = Attribute(n, attr)?.Ref ?? "";
        return reference.StartsWith("sig:") ? _raw.Signatures.GetValueOrDefault(reference[4..], reference) : reference;
    }
    private static ulong? NonNegative(long? value) => value is >= 0 ? (ulong)value.Value : null;

    // Linkers can merge tentative definitions while retaining a separate type graph per compilation unit.
    private bool HaveEquivalentLayouts(string firstId, string secondId)
    {
        BuildType(firstId);
        BuildType(secondId);
        HashSet<(string First, string Second)> matches = [];
        return Compare(firstId, secondId, 0);

        bool Compare(string leftId, string rightId, int depth)
        {
            _token.ThrowIfCancellationRequested();
            if (matches.Contains((leftId, rightId))) return true;
            if (depth >= 128 ||
                !_types.TryGetValue(leftId, out var left) || !_types.TryGetValue(rightId, out var right) ||
                left.SizeUnits == null ||
                left.Kind != right.Kind || left.SizeUnits != right.SizeUnits)
                return false;

            // Pointers occupy a known slot even though automatic access is forbidden.
            // Compare storage only, without following the pointee or marking it complete.
            if (left.Kind == LayoutKind.Pointer) return left.SizeUnits > 0;
            if (!left.Complete || !right.Complete) return false;

            bool equal = left.Kind switch
            {
                LayoutKind.Scalar or LayoutKind.Enumeration =>
                    left.Scalar == right.Scalar && left.StorageBits == right.StorageBits,
                LayoutKind.Array => left.Dimensions.SequenceEqual(right.Dimensions) &&
                    Compare(left.ElementTypeId, right.ElementTypeId, depth + 1),
                LayoutKind.Structure or LayoutKind.Union => CompareMembers(left.Members, right.Members, depth),
                _ => false
            };
            if (equal) matches.Add((leftId, rightId));
            return equal;
        }

        bool CompareMembers(MemberLayout[] left, MemberLayout[] right, int depth)
        {
            if (left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++)
            {
                var first = left[i];
                var second = right[i];
                if (first.Name != second.Name || first.OffsetUnits == null ||
                    first.OffsetUnits != second.OffsetUnits || first.BitField || second.BitField ||
                    !Compare(first.TypeId, second.TypeId, depth + 1))
                    return false;
            }
            return true;
        }
    }

    private TypeLayout BuildType(string id)
    {
        _token.ThrowIfCancellationRequested();
        if (_types.TryGetValue(id, out var cached)) return cached;
        var invalid = new TypeLayout { Id = id, Reason = Strings.InvalidTypeReference };
        if (!Find(id, out var n)) return invalid;
        if (_building.Count >= 128 || !_building.Add(id))
        {
            _invalidCycles.UnionWith(_building);
            return invalid;
        }
        TypeLayout result;
        try { result = BuildTypeCore(n); }
        catch (OverflowException) { result = invalid with { Reason = Strings.TypeStrideOverflow }; }
        finally { _building.Remove(id); }
        if (_invalidCycles.Contains(id)) result = invalid;
        _types[id] = result;
        return result;
    }

    private TypeLayout BuildTypeCore(RawNode n)
    {
        string name = Text(n, Name);
        ulong? size = NonNegative(Number(n, Size));
        var type = new TypeLayout { Id = n.ID, Name = name, SizeUnits = size };
        if (n.Tag is 0x16 or 0x26 or 0x35 or 0x37 or 0x47 or 0x4080) // typedef / cv / restrict / atomic / TI_far_type
        {
            var target = BuildType(Reference(n, Type));
            return target with { Id = n.ID, Name = name.Length > 0 ? name : target.Name };
        }
        if (n.Tag is 0x0f or 0x10 or 0x42)
            return type with { Kind = LayoutKind.Pointer, Reason = Strings.PointerAccessUnsupported };
        if (n.Tag is 0x24 or 0x04)
        {
            long? encoding = Number(n, Encoding);
            TypeLayout? underlying = null;
            if (n.Tag == 0x04 && Reference(n, Type).Length > 0)
            {
                underlying = BuildType(Reference(n, Type));
                size ??= underlying.SizeUnits;
            }
            int bits = checked((int)(size ?? 0) * _raw.AddressUnitBits);
            ScalarType scalar = encoding.HasValue ? MapScalar(encoding.Value, bits) :
                underlying?.StorageBits == bits ? underlying.Scalar : ScalarType.Unknown;
            bool supported = scalar != ScalarType.Unknown && bits is 8 or 16 or 32 or 64;
            return type with
            {
                Kind = n.Tag == 0x04 ? LayoutKind.Enumeration : LayoutKind.Scalar,
                Scalar = scalar,
                StorageBits = bits,
                SizeUnits = size,
                Complete = supported,
                Reason = supported ? "" : Strings.MissingScalarEncoding
            };
        }
        if (n.Tag is 0x13 or 0x17 or 0x02)
        {
            var children = n.Children ?? [];
            var members = new MemberLayout[children.Count(static child => child.Tag == 0x0d)];
            int memberIndex = 0;
            bool complete = Number(n, 0x3c) != 1 && size.HasValue;
            foreach (var child in children)
            {
                if (child.Tag == 0x1c) { complete = false; continue; } // C++ inheritance requires more layout semantics
                if (child.Tag != 0x0d) continue;
                var memberName = Text(child, Name);
                string memberType = Reference(child, Type);
                bool bitfield = Number(child, 0x0d).HasValue || Number(child, 0x6b).HasValue || Number(child, 0x0c).HasValue;
                // DWARF 4 section 5.5.6 permits both location attributes to be
                // absent for a member at the beginning of its containing object.
                // An existing but unsupported expression is never treated as zero.
                ulong? offset = child.MemberOffset ?? (!child.HasMemberLocation && !bitfield &&
                    Number(child, 0x3c) != 1 && (child.Version >= 4 || n.Tag == 0x17) ? 0UL : null);
                if (memberName.Length == 0 || (!offset.HasValue && !bitfield)) complete = false;
                members[memberIndex++] = new(memberName, memberType, offset, bitfield,
                    bitfield ? Strings.UnsupportedBitField : offset.HasValue ? "" : Strings.UnsupportedMemberLocation);
                // Populate referenced layouts. Recursion through pointers is not followed.
                if (BuildType(memberType).Kind == LayoutKind.Unsupported) complete = false;
            }
            return type with
            {
                Kind = n.Tag == 0x17 ? LayoutKind.Union : LayoutKind.Structure,
                Members = members,
                Complete = complete,
                Reason = complete ? "" : Strings.IncompleteAggregate
            };
        }
        if (n.Tag == 0x01)
        {
            var elementId = Reference(n, Type);
            var element = BuildType(elementId);
            var children = n.Children ?? [];
            var dimensions = new ArrayDimension[children.Count(static child => child.Tag == 0x21)];
            int dimensionIndex = 0;
            bool supportedOrder = Number(n, 0x09) is null or 0;
            if (Attribute(n, 0x51) != null && !Number(n, 0x51).HasValue) supportedOrder = false;
            foreach (var child in children)
            {
                if (child.Tag != 0x21) continue;
                long lower = Number(child, 0x22) ?? 0;
                if (Attribute(child, 0x22) != null && !Number(child, 0x22).HasValue) supportedOrder = false;
                var count = NonNegative(Number(child, 0x37));
                if (Attribute(child, 0x37) != null && !count.HasValue) supportedOrder = false;
                if (!count.HasValue && Number(child, 0x2f) is long upper && upper >= lower)
                    count = checked((ulong)(upper - lower) + 1);
                ulong? stride = NonNegative(Number(child, 0x51));
                if (Attribute(child, 0x51) != null && !stride.HasValue) supportedOrder = false;
                if (Number(child, 0x2e) is long bitStride)
                {
                    stride = _raw.AddressUnitBits > 0 && bitStride % _raw.AddressUnitBits == 0 ? NonNegative(bitStride / _raw.AddressUnitBits) : null;
                    if (!stride.HasValue) supportedOrder = false;
                }
                dimensions[dimensionIndex++] = new(lower, count, stride);
            }
            ulong? running = NonNegative(Number(n, 0x51)) ?? element.SizeUnits;
            if (Number(n, 0x2e).HasValue) supportedOrder = false; // packed bit arrays are not addressable scalars
            for (int i = dimensions.Length - 1; i >= 0; --i)
            {
                var dim = dimensions[i];
                ulong? stride = dim.StrideUnits ?? running;
                dimensions[i] = dim with { StrideUnits = stride };
                running = stride.HasValue && dim.Count.HasValue ? checked(stride.Value * dim.Count.Value) : null;
            }
            size ??= running;
            bool complete = supportedOrder && size.HasValue && dimensions.Length > 0 && dimensions.All(d => d.Count.HasValue && d.StrideUnits.HasValue);
            return type with
            {
                Kind = LayoutKind.Array,
                ElementTypeId = elementId,
                Dimensions = dimensions,
                SizeUnits = size,
                Complete = complete,
                Reason = complete ? "" : Strings.UnsupportedArrayLayout
            };
        }
        return type with { Reason = Strings.UnsupportedDwarfTypeTag(n.Tag) };
    }

    private static ScalarType MapScalar(long encoding, int bits) => (encoding, bits) switch
    {
        (2, 8 or 16 or 32 or 64) => ScalarType.Boolean,
        (4, 32) => ScalarType.Float32,
        (4, 64) => ScalarType.Float64,
        (5 or 6, 8) => ScalarType.Int8,
        (5 or 6, 16) => ScalarType.Int16,
        (5 or 6, 32) => ScalarType.Int32,
        (5 or 6, 64) => ScalarType.Int64,
        (7 or 8, 8) => ScalarType.Uint8,
        (7 or 8, 16) => ScalarType.Uint16,
        (7 or 8, 32) => ScalarType.Uint32,
        (7 or 8, 64) => ScalarType.Uint64,
        _ => ScalarType.Unknown
    };
}
