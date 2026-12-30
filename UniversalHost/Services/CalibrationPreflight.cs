using System;
using System.Collections.Generic;
using System.Linq;
using UniversalHost.Models.Symbols;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services.Logging;

namespace UniversalHost.Services;

public sealed record PreparedCalibration(CalibrateSymbolRuntime Runtime, uint Address, byte[] Bytes,
    string OldValue, string NewValue, bool HasChanged);

/// <summary>Pure preflight: no transport calls and no changes to pending values.</summary>
public static class CalibrationPreflight
{
    internal static string? Prepare(FirmwareConfig firmware, CalibrationDownloadRequest request,
        int granularityBytes, bool littleEndian, out IReadOnlyList<PreparedCalibration> batch)
    {
        batch = [];
        List<PreparedCalibration> prepared = [];
        List<(ulong Start, ulong End, string Name)> intervals = [];
        foreach (var runtime in request.Symbols)
        {
            var symbol = runtime.Symbol;
            if (request.Source == OperationSource.Mcp && (symbol.MinValue is not double min ||
                symbol.MaxValue is not double max || !double.IsFinite(min) || !double.IsFinite(max) || min > max))
                return Strings.MissingValidLimits(symbol.Name);

            string text = request.Values == null ? runtime.ValueString : request.Values[symbol.Id];
            if (!runtime.TryEncodeValue(text, out var bytes, out var error))
                return request.Symbols.Count == 1 ? error : $"{symbol.Name}: {error}";

            SymbolAccessValidator.ValidateAccess(firmware, runtime, granularityBytes, littleEndian);
            bool hasChanged = !runtime.MatchesDeviceValue(bytes);
            if (bytes.Length < granularityBytes) Array.Resize(ref bytes, granularityBytes);
            ulong start = runtime.Symbol.ActualAddress;
            ulong end = checked(start + (ulong)Math.Max(1, (bytes.Length + granularityBytes - 1) / granularityBytes));
            if (intervals.Any(i => start < i.End && i.Start < end))
                throw new InvalidOperationException(Strings.OverlappingCalibrationRangesInThisBatch(runtime.Symbol.Name));
            intervals.Add((start, end, runtime.Symbol.Name));
            prepared.Add(new(runtime, (uint)start, bytes, runtime.ValueToStringWithoutUpdate(), text, hasChanged));
        }
        batch = prepared;
        return null;
    }
}
