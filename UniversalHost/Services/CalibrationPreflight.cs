using System;
using System.Collections.Generic;
using System.Linq;
using UniversalHost.Models;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Symbols;

namespace UniversalHost.Services;

public sealed record PreparedCalibration(SymbolRuntime Runtime, uint Address, byte[] Bytes,
    string OldValue, string NewValue, bool HasChanged);

/// <summary>Pure preflight: no transport calls and no changes to pending values.</summary>
public static class CalibrationPreflight
{
    public static void ValidateAccess(DeviceConfig device, SymbolRuntime runtime, int granularityBytes, bool littleEndian)
    {
        var s = runtime.Symbol;
        if (!runtime.LayoutMatches) throw new InvalidOperationException(Strings.RuntimeLayoutIsOutOfDate(s.Name));
        if (s.DataType == ScalarType.Unknown) throw new InvalidOperationException(Strings.UnknownType(s.Name));
        if (granularityBytes is not (1 or 2 or 4)) throw new InvalidOperationException(Strings.UnknownXCPAddressGranularity);
        if (s.Mode == AccessMode.Automatic)
        {
            if (s.Definition == null || s.Access == null)
                throw new InvalidOperationException(Strings.MissingResolvedAutomaticVariable(s.Name));
            var image = FirmwareSymbolService.FindImage(device, s) ?? throw new InvalidOperationException(Strings.MissingSavedTypeSnapshot(s.Name));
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
            var image = FirmwareSymbolService.FindImage(device, s);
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

    public static IReadOnlyList<PreparedCalibration> Prepare(DeviceConfig device, IEnumerable<SymbolRuntime> runtimes,
        int granularityBytes, bool littleEndian, IReadOnlyDictionary<Guid, string>? requestedValues = null)
    {
        List<PreparedCalibration> prepared = [];
        List<(ulong Start, ulong End, string Name)> intervals = [];
        foreach (var runtime in runtimes)
        {
            ValidateAccess(device, runtime, granularityBytes, littleEndian);
            if (requestedValues != null && (runtime.Symbol.MinValue is not double min ||
                runtime.Symbol.MaxValue is not double max || !double.IsFinite(min) || !double.IsFinite(max) || min > max))
                throw new InvalidOperationException(Strings.MissingValidLimits(runtime.Symbol.Name));
            string text = requestedValues == null ? runtime.ValueString : requestedValues[runtime.Symbol.Id];
            byte[] bytes;
            try { bytes = runtime.EncodeValue(text); }
            catch (Exception ex) when (requestedValues != null && ex is ArgumentException or OverflowException or FormatException)
            {
                throw new ArgumentException($"{runtime.Symbol.Name}: {ex.Message}", ex);
            }
            bool hasChanged = !runtime.MatchesDeviceValue(bytes);
            if (bytes.Length < granularityBytes) Array.Resize(ref bytes, granularityBytes);
            ulong start = runtime.Symbol.ActualAddress;
            ulong end = checked(start + (ulong)Math.Max(1, (bytes.Length + granularityBytes - 1) / granularityBytes));
            if (intervals.Any(i => start < i.End && i.Start < end))
                throw new InvalidOperationException(Strings.OverlappingCalibrationRangesInThisBatch(runtime.Symbol.Name));
            intervals.Add((start, end, runtime.Symbol.Name));
            prepared.Add(new(runtime, (uint)start, bytes, runtime.ValueToStringWithoutUpdate(), text, hasChanged));
        }
        return prepared;
    }
}
