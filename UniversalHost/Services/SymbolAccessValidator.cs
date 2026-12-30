using System;
using UniversalHost.Models.Symbols;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.FirmwareSymbols;

namespace UniversalHost.Services;

public static class SymbolAccessValidator
{
    public static void ValidateAccess<TSymbol>(FirmwareConfig firmware, SymbolRuntime<TSymbol> runtime,
        int granularityBytes, bool littleEndian) where TSymbol : UserSymbolInfo
    {
        var s = runtime.Symbol;
        if (!runtime.LayoutMatches) throw new InvalidOperationException(Strings.RuntimeLayoutIsOutOfDate(s.Name));
        if (s.DataType == ScalarType.Unknown) throw new InvalidOperationException(Strings.UnknownType(s.Name));
        if (granularityBytes is not (1 or 2 or 4)) throw new InvalidOperationException(Strings.UnknownXCPAddressGranularity);
        if (s.Mode == AccessMode.Automatic)
        {
            if (s.Definition == null || s.Access == null)
                throw new InvalidOperationException(Strings.MissingResolvedAutomaticVariable(s.Name));
            var image = FirmwareSymbolService.FindImage(firmware, s) ?? throw new InvalidOperationException(Strings.MissingSavedTypeSnapshot(s.Name));
            var (root, ambiguous) = FirmwareSymbolService.MatchRoot(image, s);
            if (ambiguous) throw new InvalidOperationException(Strings.AmbiguousRootSymbol(s.Name));
            if (root == null || root != s.Definition) throw new InvalidOperationException(Strings.RootIdentityExpired(s.Name));
            var actual = AccessPathResolver.Resolve(image, root, s.MemberPath);
            if (actual.Status != AccessStatus.Verified) throw new InvalidOperationException($"{s.Name}: {actual.Reason}");
            if (actual != s.Access ||
                actual.StorageBits != s.StorageBits ||
                actual.Scalar != s.DataType || s.Offset != 0 || s.Address != s.Definition.Address || s.Target != image.Target ||
                runtime.ValueSizeInBytes * 8 != actual.StorageBits)
                throw new InvalidOperationException(Strings.TypeBitWidthOrAddressDiffers(s.Name));
            if (s.Target.AddressUnitBits != granularityBytes * 8 || s.Target.LittleEndian != littleEndian)
                throw new InvalidOperationException(Strings.FirmwareAddressUnitOrByteOrder(s.Name));
        }
        else if (s.Target.AddressUnitBits != 0 && s.Target.AddressUnitBits != granularityBytes * 8)
            throw new InvalidOperationException(Strings.OffsetUnitMismatch(s.Name));

        ulong address = s.ActualAddress;
        // The existing XCP encoder pads sub-granularity values. Validate the
        // complete write interval including padding before any request is sent.
        ulong units = (ulong)Math.Max(1, (runtime.ValueSizeInBytes + granularityBytes - 1) / granularityBytes);
        if (s.Mode == AccessMode.Manual && s.InputKind == SymbolInputKind.ArrayIndex)
        {
            var image = FirmwareSymbolService.FindImage(firmware, s);
            var element = image != null && s.Definition != null && image.Symbols.Contains(s.Definition)
                ? AccessPathResolver.ResolveObject(image, s.Definition, s.MemberPath) : null;
            if (element?.Status != AccessStatus.Verified || element.Address != address || units > element.SizeUnits ||
                element != s.Access)
                throw new InvalidOperationException(Strings.ArrayElementAddressOrBoundsMismatch(s.Name));
        }
        if (checked(address + units - 1) > uint.MaxValue) throw new InvalidOperationException(Strings.SymbolAddressOverflow(s.Name));
        if (s.Size > 0 && (address < s.Address || checked(address + units) > (ulong)s.Address + s.Size))
            throw new InvalidOperationException(Strings.AccessExceedsRootSymbolBounds(s.Name));
        if (s.Mode == AccessMode.Automatic && units != s.Access!.SizeUnits)
            throw new InvalidOperationException(Strings.XCPAlignmentPaddingExceedsMemberBounds(s.Name));
    }
}
