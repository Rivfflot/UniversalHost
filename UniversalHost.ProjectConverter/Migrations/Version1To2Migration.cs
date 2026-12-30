using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using UniversalHost.Models;
using UniversalHost.Services.ProjectFiles;
using UniversalHost.FirmwareSymbols;
using UniversalHost.Localization;

namespace UniversalHost.ProjectConverter.Migrations;

internal sealed class Version1To2Migration : IProjectMigration
{
    public int FromVersion => 1;
    public int ToVersion => 2;

    public async Task<IReadOnlyList<ProjectConversionRemoval>> ApplyAsync(ZipArchive archive, string projectPath, CancellationToken token)
    {
        var settings = await ProjectJson.ReadAsync(archive, "settings.json", token);
        var device = settings["DeviceConfig"] as JsonObject
            ?? throw new InvalidDataException(Strings.MissingDeviceSettings);
        List<FirmwareImage> images = [];
        var parser = new FirmwareParser();
        if (device["SymbolFilePaths"] is not null and not JsonArray)
            throw new InvalidDataException(Strings.InvalidFirmwarePathList);
        var paths = device["SymbolFilePaths"] as JsonArray ?? [];
        if (paths.Count == 0 && (device["Symbols"] is JsonArray { Count: > 0 } ||
                                device["FirmwareSnapshots"] is JsonArray { Count: > 0 }))
            throw new InvalidDataException(Strings.MissingSnapshotSource);
        var resolvedPaths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var item in paths)
        {
            token.ThrowIfCancellationRequested();
            var key = item?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(key)) throw new InvalidDataException(Strings.EmptyFirmwarePath);
            var fullPath = ProjectFilePathService.ResolvePath(key, projectPath);
            if (!resolvedPaths.Add(fullPath)) throw new InvalidDataException(Strings.DuplicateFirmwarePath(key));
            if (!File.Exists(fullPath))
                throw new FileNotFoundException(Strings.OriginalFirmwareRequired(fullPath), fullPath);
            try
            {
                images.Add((await parser.ParseAsync(fullPath, token)) with { SourcePath = key });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new InvalidDataException(Strings.FirmwareConversionFailed(key, ex.Message), ex);
            }
        }

        // 1 曾同时用于旧符号表和类型快照结构。按行识别，避免破坏过渡版本的自动访问。
        List<ProjectConversionRemoval> removed = [];
        HashSet<Guid> removedMonitorIds = [];
        HashSet<Guid> removedCalibrateIds = [];
        foreach (var (configName, rowsName, group, removedIds) in new[]
        {
            ("MonitorConfig", "MonitoredSymbols", Strings.Monitoring, removedMonitorIds),
            ("CalibrateConfig", "CalibratedSymbols", Strings.Calibration, removedCalibrateIds)
        })
        {
            var savedRows = settings[configName]?[rowsName];
            if (savedRows == null) continue;
            var rows = savedRows as JsonArray ?? throw new InvalidDataException(Strings.InvalidVariableList(rowsName));
            foreach (var node in rows.ToArray())
            {
                token.ThrowIfCancellationRequested();
                var row = node as JsonObject ?? throw new InvalidDataException(Strings.InvalidVariableInList(rowsName));
                var reason = ConvertAccess(row, images, projectPath);
                if (reason == null) continue;
                var id = row["Id"]!.GetValue<Guid>();
                var source = row["SourceKey"]?.GetValue<string>();
                if (string.IsNullOrEmpty(source)) source = row["SourceFileName"]?.GetValue<string>() ?? "";
                removed.Add(new(id, group, row["Name"]?.GetValue<string>() ?? "",
                    source, reason));
                removedIds.Add(id);
                rows.Remove(row);
            }
        }
        device.Remove("Symbols");
        device["FirmwareSnapshots"] = JsonSerializer.SerializeToNode(images);
        await ProjectJson.WriteAsync(archive, "settings.json", settings, token);
        await RemoveContextReferencesAsync(archive, removedMonitorIds, removedCalibrateIds, token);
        return removed;
    }

    private static string? ConvertAccess(JsonObject row, List<FirmwareImage> images, string projectPath)
    {
        var name = row["Name"]?.GetValue<string>() ?? "";
        if (!Guid.TryParse(row["Id"]?.GetValue<string>(), out var id) || id == Guid.Empty)
            throw new InvalidDataException(Strings.VariableIdRequired(name));
        var key = row["SourceKey"]?.GetValue<string>() ?? "";
        var sourceName = row["SourceFileName"]?.GetValue<string>() ?? "";
        var oldDefinition = row["Definition"]?.Deserialize<FirmwareSymbol>();
        var linkage = oldDefinition?.LinkageName ?? "";
        var rootName = oldDefinition?.Name ?? name;
        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var sources = images.Where(image => key.Length > 0
            ? pathComparer.Equals(ProjectFilePathService.ResolvePath(image.SourcePath, projectPath),
                ProjectFilePathService.ResolvePath(key, projectPath))
            : sourceName.Length == 0 || pathComparer.Equals(Path.GetFileName(image.SourcePath), sourceName));
        var matches = sources.SelectMany(image => image.Symbols
            .Where(symbol => linkage.Length > 0 ? symbol.LinkageName == linkage : symbol.Name == rootName)
            .Select(symbol => (Image: image, Symbol: symbol))).ToArray();
        if (matches.Length == 0) return Strings.FirmwareRootNotFound;
        if (matches.Length > 1) return Strings.AmbiguousSymbolSource;
        var (image, root) = matches[0];
        if (root.Address > uint.MaxValue || root.SizeUnits > uint.MaxValue)
            throw new InvalidDataException(Strings.VariableOutside32BitRange(name));
        var memberPath = row["MemberPath"]?.GetValue<string>() ?? "";
        var objectAccess = AccessPathResolver.ResolveObject(image, root, memberPath);
        if (memberPath.Length > 0 && (objectAccess.IsDefinitivelyInvalid || objectAccess.Status is AccessStatus.InvalidPath or AccessStatus.Conflict))
            throw new InvalidDataException(Strings.VariablePathRevalidationFailed(name, objectAccess.Reason));
        // 与新添加监控/标定变量相同：数组默认展开到各维起始下标，再解析最终标量。
        if (image.Types.TryGetValue(objectAccess.TypeId, out var type))
            memberPath = AccessPathResolver.GetDefaultElementPath(image, type, memberPath);
        var access = AccessPathResolver.Resolve(image, root, memberPath);
        bool automatic = access.Status == AccessStatus.Verified;
        int inputKind = memberPath.Contains('[') ? 1 : 0;
        row["SourceKey"] = image.SourcePath;
        row["SourceFileName"] = Path.GetFileName(image.SourcePath);
        row["Definition"] = JsonSerializer.SerializeToNode(root);
        row["Target"] = JsonSerializer.SerializeToNode(image.Target);
        row["Address"] = (uint)root.Address;
        row["Size"] = (uint)root.SizeUnits;
        row["Mode"] = automatic ? (int)AccessMode.Automatic : (int)AccessMode.Manual;
        row["Name"] = root.Name + memberPath;
        row["MemberPath"] = memberPath;
        row["InputKind"] = inputKind;
        // 不读取旧的手动类型；无法解析时也不能把旧类型冒充为自动解析结果。
        row["DataType"] = automatic ? (int)access.Scalar : (int)ScalarType.Unknown;
        row["Offset"] = 0;
        row["Access"] = automatic ? JsonSerializer.SerializeToNode(access) : null;
        if (!automatic)
        {
            uint offset = 0;
            if (inputKind == 1)
            {
                var element = AccessPathResolver.ResolveObject(image, root, memberPath);
                if (element.Status != AccessStatus.Verified)
                    throw new InvalidDataException(Strings.ArrayPathRevalidationFailed(name, element.Reason));
                row["Access"] = JsonSerializer.SerializeToNode(element);
                offset = checked((uint)element.OffsetUnits);
            }
            else if (objectAccess.Status == AccessStatus.Verified)
                offset = checked((uint)objectAccess.OffsetUnits);
            _ = checked((uint)root.Address + offset);
            row["Offset"] = offset;
        }
        return null;
    }

    private static async Task RemoveContextReferencesAsync(ZipArchive archive, HashSet<Guid> monitorIds,
        HashSet<Guid> calibrateIds, CancellationToken token)
    {
        if ((monitorIds.Count == 0 && calibrateIds.Count == 0) || archive.GetEntry(ProjectEntryNames.Context) == null) return;
        var context = await ProjectJson.ReadAsync(archive, ProjectEntryNames.Context, token);
        bool changed = false;
        foreach (var (mapName, listName, objectItems, removedIds) in new[]
        {
            ("GridMonitorIdLayoutPairs", "DisplaySymbols", false, monitorIds),
            // 曲线列表的历史 JSON 字段名同样为 BitsMonitorSymbols。
            ("CurveMonitorIdLayoutPairs", "BitsMonitorSymbols", true, monitorIds),
            ("BitsMonitorIdLayoutPairs", "BitsMonitorSymbols", true, monitorIds),
            ("GridCalibrateIdLayoutPairs", "DisplaySymbols", false, calibrateIds)
        })
        {
            if (removedIds.Count == 0 || context[mapName] is not JsonObject layouts) continue;
            foreach (var (_, node) in layouts)
            {
                token.ThrowIfCancellationRequested();
                if (node is not JsonObject layout) continue;
                if (layout[listName] is JsonArray items)
                    for (int index = items.Count - 1; index >= 0; index--)
                    {
                        var savedId = objectItems ? items[index]?["Id"] : items[index];
                        if (Guid.TryParse(savedId?.GetValue<string>(), out var id) && removedIds.Contains(id))
                        {
                            items.RemoveAt(index);
                            changed = true;
                        }
                    }
                if (mapName == "CurveMonitorIdLayoutPairs" &&
                    Guid.TryParse(layout["SelectedCurveId"]?.GetValue<string>(), out var selectedId) && monitorIds.Contains(selectedId))
                {
                    layout["SelectedCurveId"] = null;
                    changed = true;
                }
            }
        }
        if (changed) await ProjectJson.WriteAsync(archive, ProjectEntryNames.Context, context, token);
    }
}
