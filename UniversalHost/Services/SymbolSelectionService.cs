using DynamicData;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using UniversalHost.Models.Symbols;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services.ProjectFiles;
using UniversalHost.FirmwareSymbols;

namespace UniversalHost.Services;

public static partial class SymbolSelectionService
{
    [GeneratedRegex(@"\[(-?\d+)\]")]
    private static partial Regex Indices();
    [GeneratedRegex(@"(?:^|\.)([^.\[]+)((?:\[-?\d+\])+)")]
    private static partial Regex IndexedMembers();

    private static string TypeCode(FirmwareImage? image, TypeLayout? type) => type?.Kind switch
    {
        LayoutKind.Scalar or LayoutKind.Enumeration => type.Scalar.ToString(),
        LayoutKind.Structure => "Struct",
        LayoutKind.Union => "Union",
        LayoutKind.Array => TypeCode(image, image == null ? null : ElementType(image, type)) + "[]",
        LayoutKind.Pointer => "Pointer",
        _ => "Unknown"
    };

    public static string TypeName(FirmwareImage? image, TypeLayout? type) => DisplayType(TypeCode(image, type));

    internal static string DisplayType(string code) => code switch
    {
        "Struct" => Strings.Struct,
        "Union" => Strings.Union,
        "Pointer" => Strings.Pointer,
        _ when code.EndsWith("[]", StringComparison.Ordinal) => DisplayType(code[..^2]) + Strings.Array,
        _ => code
    };

    public static IReadOnlyList<SymbolTableEntry> BuildRows(FirmwareConfig firmware)
    {
        List<SymbolTableEntry> rows = [];
        foreach (var root in firmware.Symbols.Items)
        {
            var image = FirmwareSymbolService.FindImage(firmware, root);
            TypeLayout? type = null;
            if (root.Definition != null) image?.Types.TryGetValue(root.Definition.TypeId, out type);
            HashSet<string> visiting = [];
            Visit("", type, 0, true);

            void Visit(string path, TypeLayout? current, ulong? offset, bool canAdd)
            {
                var dimensions = ArrayDimensions(image, current);
                string lengths = string.Concat(dimensions.Select(d => $"[{d.Count?.ToString(CultureInfo.InvariantCulture) ?? "?"}]"));
                ulong? address = offset.HasValue && offset <= uint.MaxValue - (ulong)root.Address ? root.Address + offset : null;
                string code = TypeCode(image, current);
                rows.Add(new(root, path, root.Name + path + lengths, DisplayType(code), address,
                    current?.SizeUnits ?? (path.Length == 0 ? root.Size : null), canAdd && offset.HasValue &&
                    !dimensions.Any(d => d.Count == 0)) { TypeCode = code });
                if (current == null || image == null || visiting.Count >= 64 || !visiting.Add(current.Id)) return;
                try
                {
                    if (current.Kind == LayoutKind.Array)
                    {
                        string elementPath = AccessPathResolver.GetDefaultElementPath(image, current, path);
                        var element = ElementType(image, current);
                        if (dimensions.All(d => d.Count is > 0) && element?.Kind is LayoutKind.Structure or LayoutKind.Union)
                            Members(elementPath, element, offset);
                    }
                    else if (current.Kind is LayoutKind.Structure or LayoutKind.Union) Members(path, current, offset);
                }
                finally { visiting.Remove(current.Id); }
            }
            void Members(string path, TypeLayout parent, ulong? offset)
            {
                foreach (var member in parent.Members)
                {
                    if (member.Name.Length == 0) continue;
                    image!.Types.TryGetValue(member.TypeId, out var child);
                    ulong? memberOffset = offset.HasValue && member.OffsetUnits.HasValue && member.OffsetUnits <= ulong.MaxValue - offset
                        ? offset + member.OffsetUnits : null;
                    Visit(path + "." + member.Name, child, memberOffset, !member.BitField);
                }
            }
        }
        return rows;
    }

    private static IReadOnlyList<ArrayDimension> ArrayDimensions(FirmwareImage? image, TypeLayout? type)
    {
        List<ArrayDimension> dimensions = [];
        HashSet<string> seen = [];
        while (type?.Kind == LayoutKind.Array && seen.Add(type.Id))
        {
            dimensions.AddRange(type.Dimensions);
            if (image == null || !image.Types.TryGetValue(type.ElementTypeId, out type)) break;
        }
        return dimensions;
    }

    private static TypeLayout? ElementType(FirmwareImage image, TypeLayout type)
    {
        HashSet<string> seen = [];
        while (type.Kind == LayoutKind.Array)
            if (!seen.Add(type.Id) || !image.Types.TryGetValue(type.ElementTypeId, out type!)) return null;
        return type;
    }

    internal static UserSymbolInfo AddConfiguredSymbol(SymbolTableEntry row, bool calibrate)
    {
        if (FirmwareImportCoordinator.Instance.IsBusy) throw new InvalidOperationException(Strings.WaitForFirmware);
        var project = ProjectSaveService.Instance.Project;
        if (!project.Firmware.Symbols.Items.Contains(row.Root)) throw new InvalidOperationException(Strings.SymbolSnapshotChangedSelectTheVariable);
        UserSymbolInfo access = calibrate
            ? CreateAccess<CalibrateSymbolInfo>(project.Firmware, row)
            : CreateAccess<MonitorSymbolInfo>(project.Firmware, row);
        IEnumerable<UserSymbolInfo> otherSymbols = calibrate
            ? project.Monitoring.MonitoredSymbols
            : project.Calibration.CalibratedSymbols.Items;
        // 按来源、根符号和访问位置判断同一变量，不受别名、数据类型或监控勾选状态影响。
        if (otherSymbols.Any(symbol => symbol.SourceKey == access.SourceKey
            && (symbol.Definition?.LinkageName ?? symbol.RootName) == (access.Definition?.LinkageName ?? access.RootName)
            && symbol.Address == access.Address
            && symbol.MemberPath == access.MemberPath
            && (symbol.Mode == AccessMode.Automatic ? symbol.Access?.OffsetUnits : symbol.Offset)
                == (access.Mode == AccessMode.Automatic ? access.Access?.OffsetUnits : access.Offset)))
        {
            string existingList = calibrate ? Strings.Monitoring : Strings.Calibration;
            string targetList = calibrate ? Strings.Calibration : Strings.Monitoring;
            throw new InvalidOperationException(Strings.VariableListConflict(access.SourceFileName, access.Name, existingList, targetList, existingList));
        }
        if (access is MonitorSymbolInfo monitor) MonitoringConfiguration.AddVariable(monitor);
        else project.Calibration.CalibratedSymbols.AddOrUpdate((CalibrateSymbolInfo)access);
        return access;
    }

    private static TSymbol CreateAccess<TSymbol>(FirmwareConfig firmware, SymbolTableEntry row)
        where TSymbol : UserSymbolInfo, new()
    {
        // 只创建独立访问项，不修改已有变量或设备采集布局；调用方负责列表修改限制。
        if (!row.CanAdd) throw new InvalidOperationException(Strings.UnsupportedMember);
        var image = FirmwareSymbolService.FindImage(firmware, row.Root);
        var definition = row.Root.Definition;
        string path = row.Path;
        if (image != null && definition != null)
        {
            var objectAccess = AccessPathResolver.ResolveObject(image, definition, path);
            if (image.Types.TryGetValue(objectAccess.TypeId, out var type)) path = AccessPathResolver.GetDefaultElementPath(image, type, path);
            var scalar = AccessPathResolver.Resolve(image, definition, path);
            if (scalar.Status == AccessStatus.Verified)
            {
                var automatic = FirmwareSymbolService.CreateAccess<TSymbol>(firmware, row.Root, path, false);
                automatic.InputKind = Indices().IsMatch(path) ? SymbolInputKind.ArrayIndex : SymbolInputKind.Offset;
                return automatic;
            }
        }
        var manual = FirmwareSymbolService.CreateAccess<TSymbol>(firmware, row.Root, "", true);
        manual.MemberPath = path;
        manual.Name = row.Root.Name + path;
        manual.Offset = checked((uint)((row.Address ?? row.Root.Address) - row.Root.Address));
        manual.InputKind = Indices().IsMatch(path) ? SymbolInputKind.ArrayIndex : SymbolInputKind.Offset;
        if (manual.InputKind == SymbolInputKind.ArrayIndex && image != null && definition != null)
        {
            var element = AccessPathResolver.ResolveObject(image, definition, path);
            if (element.Status != AccessStatus.Verified) throw new InvalidOperationException(element.Reason);
            manual.Access = element;
        }
        return manual;
    }

    public static bool CanEditInput(FirmwareConfig firmware, UserSymbolInfo symbol)
    {
        var image = FirmwareSymbolService.FindImage(firmware, symbol);
        if (symbol.Definition != null && image != null && image.Types.TryGetValue(symbol.Definition.TypeId, out var root)
            && root.Kind is LayoutKind.Scalar or LayoutKind.Enumeration) return false;
        return symbol.Mode != AccessMode.Automatic || Indices().IsMatch(symbol.MemberPath);
    }

    public readonly record struct InputLabel(string? Member, int Index)
    {
        public string Text => Member switch
        {
            null => Index == 0 ? Strings.InputOffset : Strings.IndexNumber(Index),
            _ => Index == 0 ? Strings.NamedIndex(Member) : Strings.DimensionIndex(Member, Index)
        };
    }

    public static IReadOnlyList<(long Value, long Minimum, long Maximum, InputLabel Label)> GetInputValues(
        FirmwareConfig firmware, UserSymbolInfo symbol, SymbolInputKind kind)
    {
        if (kind == SymbolInputKind.Offset)
        {
            var value = symbol.Mode == AccessMode.Automatic ? symbol.Access?.OffsetUnits ?? symbol.Offset : symbol.Offset;
            long maximum = Math.Min(uint.MaxValue - symbol.Address, symbol.Size > 0 ? symbol.Size - 1 : uint.MaxValue);
            return [(checked((long)value), 0, maximum, new InputLabel(null, 0))];
        }
        var (image, root, template) = ArrayInputContext(firmware, symbol);
        var dimensions = AccessPathResolver.GetArrayDimensions(image, root, template);
        var matches = Indices().Matches(template);
        var labels = IndexedMembers().Matches(root.Name + template).SelectMany(member =>
        {
            string name = member.Groups[1].Value;
            int count = Indices().Matches(member.Groups[2].Value).Count;
            return Enumerable.Range(1, count).Select(dimension =>
                new InputLabel(name, count == 1 ? 0 : dimension));
        }).ToArray();
        return dimensions.Select((dimension, index) => (
            long.Parse(matches[index].Groups[1].Value, CultureInfo.InvariantCulture),
            dimension.LowerBound,
            (long)Math.Min(long.MaxValue, (decimal)dimension.LowerBound + dimension.Count!.Value - 1),
            labels.Length == dimensions.Count ? labels[index] : new InputLabel(null, index + 1))).ToArray();
    }

    public static void ApplyInput(FirmwareConfig firmware, UserSymbolInfo symbol, SymbolInputKind kind, IReadOnlyList<long> values)
    {
        if (MonitoringConfiguration.Current.SymbolCache.Lookup(symbol.Id).HasValue)
            MonitoringConfiguration.Edit(() => ApplyInputCore(firmware, symbol, kind, values));
        else
            ApplyInputCore(firmware, symbol, kind, values);
    }

    private static void ApplyInputCore(FirmwareConfig firmware, UserSymbolInfo symbol, SymbolInputKind kind, IReadOnlyList<long> values)
    {
        FirmwareSymbolService.EnsureSymbolEditable();
        if (!CanEditInput(firmware, symbol)) throw new InvalidOperationException(Strings.PrimitiveVariablesDoNotSupportOffset);
        if (kind == SymbolInputKind.Offset)
        {
            if (values.Count != 1 || values[0] < 0 || values[0] > uint.MaxValue)
                throw new InvalidOperationException(Strings.OffsetExceedsTheTargetAddressRange);
            uint offset = (uint)values[0];
            if ((ulong)symbol.Address + offset > uint.MaxValue || (symbol.Size > 0 && offset >= symbol.Size))
                throw new InvalidOperationException(Strings.OffsetExceedsTheRootVariableRange);
            // Initial binding does not call ApplyInput. An explicit offset edit
            // is the user's request for manual access, including an equal value.
            FirmwareSymbolService.MakeManual(symbol);
            symbol.Offset = offset;
            symbol.InputKind = kind;
            return;
        }
        var (image, root, template) = ArrayInputContext(firmware, symbol);
        int count = Indices().Matches(template).Count;
        if (values.Count != count) throw new InvalidOperationException(Strings.EnterIndicesForAllDimensions(count));
        int i = 0;
        string path = Indices().Replace(template, _ => "[" + values[i++].ToString(CultureInfo.InvariantCulture) + "]");
        var access = AccessPathResolver.ResolveObject(image, root, path);
        if (access.Status != AccessStatus.Verified) throw new InvalidOperationException(access.Reason);
        if (access.Scalar != ScalarType.Unknown) FirmwareSymbolService.ChangePath(firmware, symbol, path);
        else
        {
            FirmwareSymbolService.MakeManual(symbol);
            symbol.MemberPath = path;
            symbol.Name = root.Name + path;
            symbol.Offset = checked((uint)access.OffsetUnits);
            symbol.Access = access;
        }
        symbol.InputKind = kind;
        symbol.RefreshAccessDisplay();
    }

    private static (FirmwareImage Image, FirmwareSymbol Root, string Template) ArrayInputContext(FirmwareConfig firmware, UserSymbolInfo symbol)
    {
        var image = FirmwareSymbolService.FindImage(firmware, symbol) ?? throw new InvalidOperationException(Strings.ArrayTypeMissingUpdateSymbols);
        var root = symbol.Definition ?? throw new InvalidOperationException(Strings.MissingRootVariableInformation);
        string template = symbol.MemberPath;
        if (!Indices().IsMatch(template) && image.Types.TryGetValue(root.TypeId, out var type))
            template = AccessPathResolver.GetDefaultElementPath(image, type, template);
        if (!Indices().IsMatch(template)) throw new InvalidOperationException(Strings.NoEditableIndexUseAnOffset);
        return (image, root, template);
    }
}
