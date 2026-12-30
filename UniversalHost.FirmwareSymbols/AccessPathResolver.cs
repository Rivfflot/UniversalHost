using System.Globalization;
using System.Text.RegularExpressions;
using UniversalHost.Localization;

namespace UniversalHost.FirmwareSymbols;

public static partial class AccessPathResolver
{
    [GeneratedRegex(@"\G(?:\.([\p{L}_][\p{L}\p{N}_]*)|\[(-?\d+)\])", RegexOptions.CultureInvariant)]
    private static partial Regex SegmentPattern();

    public static AccessResolution Resolve(FirmwareImage image, FirmwareSymbol root, string path)
        => ResolveCore(image, root, path, true);

    public static AccessResolution ResolveObject(FirmwareImage image, FirmwareSymbol root, string path)
        => ResolveCore(image, root, path, false);

    public static string GetDefaultElementPath(FirmwareImage image, TypeLayout type, string path)
    {
        HashSet<string> seen = [];
        while (type.Kind == LayoutKind.Array && seen.Add(type.Id))
        {
            path += string.Concat(type.Dimensions.Select(d => $"[{d.LowerBound.ToString(CultureInfo.InvariantCulture)}]"));
            if (!image.Types.TryGetValue(type.ElementTypeId, out type!)) break;
        }
        return path;
    }

    public static IReadOnlyList<ArrayDimension> GetArrayDimensions(FirmwareImage image, FirmwareSymbol root, string path)
    {
        List<ArrayDimension> dimensions = [];
        var access = ResolveCore(image, root, path, false, dimensions);
        if (access.Status != AccessStatus.Verified) throw new InvalidOperationException(access.Reason);
        return dimensions;
    }

    private static AccessResolution ResolveCore(FirmwareImage image, FirmwareSymbol root, string path, bool requireScalar,
        List<ArrayDimension>? dimensions = null)
    {
        AccessResolution Fail(AccessStatus status, string reason) => new() { Status = status, Reason = reason, Path = path };
        if (path.Length > 1024) return Fail(AccessStatus.InvalidPath, Strings.MemberLengthLimit);
        if (root.Status != AccessStatus.Verified) return Fail(root.Status, root.Reason);
        if (!image.Target.Linked || image.Target.AddressUnitBits is not (8 or 16)) return Fail(AccessStatus.Unverified, Strings.MissingAddressModel);
        if (!image.Types.TryGetValue(root.TypeId, out var type)) return Fail(AccessStatus.Unverified, Strings.MissingTypeDefinition);
        try
        {
            ulong offset = 0;
            int pos = 0, dimension = 0, segments = 0;
            // Every aggregate contributes a bound, not only the outer symbol.
            List<(ulong Start, ulong Size)> bounds = [];
            if (root.SizeUnits > 0) bounds.Add((0, root.SizeUnits));
            if (type.SizeUnits.HasValue) bounds.Add((0, type.SizeUnits.Value));
            while (pos < path.Length)
            {
                if (++segments > 64) return Fail(AccessStatus.InvalidPath, Strings.MemberDepthLimit);
                var match = SegmentPattern().Match(path, pos);
                if (!match.Success) return Fail(AccessStatus.InvalidPath, Strings.MemberPathSyntax);
                pos += match.Length;
                if (match.Groups[1].Success)
                {
                    if (type.Kind is not (LayoutKind.Structure or LayoutKind.Union)) return Fail(AccessStatus.Unsupported, Strings.ExpectedAggregateType);
                    MemberLayout? member = null;
                    foreach (var candidate in type.Members)
                    {
                        if (!match.Groups[1].ValueSpan.SequenceEqual(candidate.Name)) continue;
                        if (member != null) return Fail(AccessStatus.Conflict, Strings.AmbiguousMemberName);
                        member = candidate;
                    }
                    if (member == null) return Fail(type.Complete ? AccessStatus.MissingMember : AccessStatus.Unverified,
                        type.Complete ? Strings.MemberNoLongerExists(match.Groups[1].Value) : Strings.IncompleteMemberLayout);
                    if (member.BitField || !member.OffsetUnits.HasValue) return Fail(AccessStatus.Unsupported, member.Reason);
                    offset = checked(offset + member.OffsetUnits.Value);
                    if (!image.Types.TryGetValue(member.TypeId, out type)) return Fail(AccessStatus.Unverified, Strings.MissingMemberType);
                }
                else
                {
                    if (type.Kind != LayoutKind.Array || dimension >= type.Dimensions.Length) return Fail(AccessStatus.Unsupported, Strings.ExpectedCompleteArray);
                    var dim = type.Dimensions[dimension];
                    if (!long.TryParse(match.Groups[2].ValueSpan, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var index))
                        return Fail(AccessStatus.InvalidPath, Strings.ArrayIndexOverflow);
                    if (!dim.Count.HasValue || !dim.StrideUnits.HasValue || !type.Complete) return Fail(AccessStatus.Unverified, Strings.IncompleteArrayLayout);
                    if (index < dim.LowerBound || checked((ulong)(index - dim.LowerBound)) >= dim.Count.Value)
                        return Fail(AccessStatus.OutOfBounds, Strings.ArrayIndexOutsideBounds(index, dim.LowerBound, dim.Count));
                    dimensions?.Add(dim);
                    offset = checked(offset + checked((ulong)(index - dim.LowerBound) * dim.StrideUnits.Value));
                    dimension++;
                    if (dimension < type.Dimensions.Length) continue;
                    dimension = 0;
                    if (!image.Types.TryGetValue(type.ElementTypeId, out type)) return Fail(AccessStatus.Unverified, Strings.MissingArrayElementType);
                }
                if (type.SizeUnits.HasValue) bounds.Add((offset, type.SizeUnits.Value));
            }
            if (dimension != 0) return Fail(AccessStatus.Unsupported, Strings.AllArrayIndicesRequired);
            bool scalar = type.Kind is LayoutKind.Scalar or LayoutKind.Enumeration;
            if (!type.Complete || (requireScalar && (!scalar || type.Scalar == ScalarType.Unknown)))
                return Fail(AccessStatus.Unsupported, type.Reason.Length > 0 ? type.Reason : Strings.ScalarSelectionRequired);
            ulong size = type.SizeUnits ?? 0;
            if (size == 0 || (scalar && type.StorageBits != checked((int)size * image.Target.AddressUnitBits))) return Fail(AccessStatus.Conflict, Strings.StorageUnitMismatch);
            ulong end = checked(offset + size);
            if (bounds.Any(b => offset < b.Start || end > checked(b.Start + b.Size))) return Fail(AccessStatus.Conflict, Strings.StorageBoundsExceeded);
            ulong address = checked(root.Address + offset);
            if (address > uint.MaxValue || checked(address + size - 1) > uint.MaxValue) return Fail(AccessStatus.Conflict, Strings.XcpAddressOutOfRange);
            return new AccessResolution
            {
                Status = AccessStatus.Verified,
                Path = path,
                Address = address,
                OffsetUnits = offset,
                SizeUnits = size,
                Scalar = type.Scalar,
                StorageBits = type.StorageBits,
                TypeId = type.Id
            };
        }
        catch (OverflowException) { return Fail(AccessStatus.Conflict, Strings.AddressOrSizeOverflow); }
    }

}
