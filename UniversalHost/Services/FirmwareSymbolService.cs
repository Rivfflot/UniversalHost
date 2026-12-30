using DynamicData;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UniversalHost.Models.Symbols;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services.ProjectFiles;
using UniversalHost.FirmwareSymbols;

namespace UniversalHost.Services;

public sealed record RemovedAccess(Guid Id, string SourcePath, string Path, string Reason);
public sealed record FirmwareFileUpdate(string SourcePath, int ParsedSymbolCount, int UpdatedCount, int RemovedCount);
public sealed record FirmwareFileFailure(string Path, Exception Error);
public sealed record FirmwareUpdateReport(List<FirmwareFileUpdate> UpdatedFiles, List<RemovedAccess> Removed,
    List<string> Diagnostics, List<FirmwareFileFailure> Failures);

/// <summary>Explicit import/update only. Project loading must never call this service.</summary>
public static class FirmwareSymbolService
{
    public static FirmwareImage? FindImage(FirmwareConfig firmware, UserSymbolInfo symbol) =>
        firmware.FirmwareSnapshots.SingleOrDefault(f => f.SourcePath == symbol.SourceKey);

    internal static TSymbol CreateAccess<TSymbol>(FirmwareImage image, FirmwareSymbol root, AccessResolution? resolution)
        where TSymbol : UserSymbolInfo, new()
    {
        var user = new TSymbol { Name = root.Name };
        if (resolution != null)
            ApplyVerified(user, image, root, resolution);
        else
            UpdateRoot(user, image, root);
        user.RefreshAccessDisplay();
        return user;
    }

    public static void ChangePath(FirmwareConfig firmware, UserSymbolInfo item, string path)
    {
        EnsureSymbolEditable();
        var image = FindImage(firmware, item) ?? throw new InvalidOperationException(Strings.MissingTypeSnapshotUpdateFirmwareSymbols);
        var root = item.Definition ?? throw new InvalidOperationException(Strings.MissingRootSymbolIdentity);
        var access = AccessPathResolver.Resolve(image, root, path);
        if (access.Status != AccessStatus.Verified) throw new InvalidOperationException(access.Reason);
        ApplyVerified(item, image, root, access);
    }

    public static void MakeManual(UserSymbolInfo item)
    {
        EnsureSymbolEditable();
        if (item.Mode == AccessMode.Automatic && item.Access != null)
            item.Offset = checked((uint)item.Access.OffsetUnits);
        item.Mode = AccessMode.Manual;
        item.RefreshAccessDisplay();
    }

    public static void EnsureSymbolEditable()
    {
        if (GlobalStatus.Instance.IsMonitorBusy)
            throw new InvalidOperationException(Strings.WaitForTheCurrentMonitoringOperation);
        if (!GlobalStatus.Instance.CanEditMonitorSymbol)
            throw new InvalidOperationException(Strings.OpenAProjectAndStopMonitoring);
    }

    public static void EnsureLayoutEditable()
    {
        if (!GlobalStatus.Instance.CanEditFirmwareSymbols)
            throw new InvalidOperationException(Strings.FirmwareEditRequiresDisconnect);
    }

    public static void RemoveSnapshot(ProjectData project, string? source = null)
    {
        EnsureLayoutEditable();
        var images = project.Firmware.FirmwareSnapshots;
        var remaining = source == null ? Array.Empty<FirmwareImage>() : images.Where(f => f.SourcePath != source).ToArray();
        if (remaining.Length != images.Length)
            project.Firmware.FirmwareSnapshots = remaining;
    }

    public static async Task<FirmwareUpdateReport> UpdateAsync(ProjectData project, string projectPath,
        CancellationToken token = default, FirmwareParser? parser = null, Func<bool>? stillCurrent = null)
    {
        EnsureLayoutEditable();
        parser ??= new FirmwareParser();
        List<FirmwareImage> snapshots = [];
        List<FirmwareFileFailure> failures = [];
        List<string> missingFiles = [];
        // Stage every file before mutating any saved configuration.
        foreach (var key in project.General.DeviceConfig.SymbolFilePaths.Items.ToArray())
        {
            token.ThrowIfCancellationRequested();
            var path = key;
            try
            {
                path = ProjectFilePathService.ResolvePath(key, projectPath);
                if (IsFirmwareMissing(path))
                {
                    missingFiles.Add(Strings.OriginalFirmwareMissingFileSkipped(path));
                    continue;
                }
                var image = (await parser.ParseAsync(path, token)) with { SourcePath = key };
                EnsureUsableImage(image);
                snapshots.Add(image);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add(new(path, ex));
            }
        }
        token.ThrowIfCancellationRequested();
        if (stillCurrent != null && !stillCurrent()) throw new OperationCanceledException(Strings.ProjectSwitchedDuringParsing);
        EnsureLayoutEditable();
        var report = ApplySnapshots(project, snapshots);
        report.Diagnostics.AddRange(missingFiles);
        report.Failures.AddRange(failures);
        return report;
    }

    private static bool IsFirmwareMissing(string path)
    {
        // 仅跳过缺失的固件，权限错误仍需报告。
        try { File.GetAttributes(path); return false; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return true; }
    }

    internal static void EnsureUsableImage(FirmwareImage image)
    {
        if (image.SymbolsComplete && image.TypesComplete && image.Target.Linked && image.Target.AddressUnitBits is 8 or 16 &&
            image.Symbols.Any(symbol => AccessPathResolver.ResolveObject(image, symbol, "").Status == AccessStatus.Verified))
            return;

        var reason = Strings.IncompleteFirmwareSymbols;
        if (image.Diagnostics.Length > 0)
            reason += $"：{string.Join(Environment.NewLine, image.Diagnostics)}";
        throw new InvalidDataException(reason);
    }

    internal static FirmwareUpdateReport ApplySnapshots(ProjectData project, IReadOnlyList<FirmwareImage> snapshots) =>
        ApplySnapshots(project, snapshots, null);

    internal static FirmwareUpdateReport ReplaceSnapshot(ProjectData project, string previousPath, FirmwareImage image)
    {
        EnsureLayoutEditable();
        var paths = project.General.DeviceConfig.SymbolFilePaths;
        var index = paths.Items.ToList().IndexOf(previousPath);
        if (index < 0)
            throw new InvalidOperationException(Strings.OriginalFirmwarePathRemovedSelectIt);

        var report = ApplySnapshots(project, [image], previousPath);
        if (previousPath != image.SourcePath)
            paths.Edit(list => list[index] = image.SourcePath);
        return report;
    }

    private static FirmwareUpdateReport ApplySnapshots(ProjectData project, IReadOnlyList<FirmwareImage> snapshots,
        string? previousPath)
    {
        EnsureLayoutEditable();
        List<FirmwareFileUpdate> updatedFiles = [];
        List<RemovedAccess> removed = [];
        List<string> diagnostics = [];
        if (snapshots.Count == 0) return new(updatedFiles, removed, diagnostics, []);
        project.Monitoring.Edit(() =>
        {
            // 变量属性变化时编辑器会读取快照，先一次性发布整批固件。
            var images = project.Firmware.FirmwareSnapshots.ToList();
            foreach (var image in snapshots)
            {
                images.RemoveAll(f => f.SourcePath == (previousPath ?? image.SourcePath));
                images.Add(image);
            }
            project.Firmware.FirmwareSnapshots = images.ToArray();

            var bySource = project.Monitoring.MonitoredSymbols.Concat<UserSymbolInfo>(project.Calibration.CalibratedSymbols.Items)
                .ToLookup(item => item.SourceKey);
            foreach (var image in snapshots)
            {
                var items = bySource[previousPath ?? image.SourcePath];
                int removedBefore = removed.Count;
                diagnostics.AddRange(image.Diagnostics.Select(d => $"{image.SourcePath}: {d}"));
                foreach (var item in items)
                {
                    var (root, ambiguous) = MatchRoot(image, item);
                    if (root == null)
                    {
                        removed.Add(new(item.Id, image.SourcePath, item.Name, ambiguous ? Strings.AmbiguousRootName : Strings.RootSymbolNoLongerExists));
                        continue;
                    }
                    string path = item.MemberPath;
                    if (item.Mode == AccessMode.Manual)
                    {
                        if (item.InputKind == SymbolInputKind.ArrayIndex)
                        {
                            var element = AccessPathResolver.ResolveObject(image, root, path);
                            if (element.Status == AccessStatus.Verified)
                            {
                                UpdateRoot(item, image, root);
                                item.Offset = checked((uint)element.OffsetUnits);
                                item.Access = element;
                                item.RefreshAccessDisplay();
                            }
                            else removed.Add(new(item.Id, image.SourcePath, item.Name, element.Reason));
                            continue;
                        }
                        ulong size = image.Types.TryGetValue(root.TypeId, out var type) && type.Complete && type.SizeUnits.HasValue
                            ? type.SizeUnits.Value : root.SizeUnits;
                        if (size == 0 || item.Offset >= size || root.Address > uint.MaxValue || root.Address + item.Offset > uint.MaxValue)
                        {
                            string reason = size == 0 ? Strings.RootSizeMissingCannotDetermineOffset : Strings.OffsetOrAddressOutOfRange;
                            removed.Add(new(item.Id, image.SourcePath, item.Name, reason));
                            continue;
                        }
                        UpdateRoot(item, image, root);
                        item.RefreshAccessDisplay();
                        continue;
                    }
                    var access = AccessPathResolver.Resolve(image, root, path);
                    if (access.Status == AccessStatus.Verified)
                        ApplyVerified(item, image, root, access);
                    else
                        removed.Add(new(item.Id, image.SourcePath, item.Name, access.Reason));
                }
                int removedCount = removed.Count - removedBefore;
                updatedFiles.Add(new(image.SourcePath, image.Symbols.Length,
                    items.Count() - removedCount, removedCount));
            }
            foreach (var item in removed)
            {
                project.Monitoring.SymbolCache.RemoveKey(item.Id);
                project.Calibration.CalibratedSymbols.RemoveKey(item.Id);
            }
        });
        return new(updatedFiles, removed, diagnostics, []);
    }

    internal static (FirmwareSymbol? Symbol, bool Ambiguous) MatchRoot(FirmwareImage image, UserSymbolInfo item)
    {
        var old = item.Definition;
        return old?.LinkageName is { Length: > 0 } linkage
            ? image.FindRoot(linkage, linkageOnly: true)
            : image.FindRoot(old?.Name ?? item.Name, linkageOnly: false);
    }

    private static void UpdateRoot(UserSymbolInfo item, FirmwareImage image, FirmwareSymbol root)
    {
        if (root.Address > uint.MaxValue) return;
        item.SourceKey = image.SourcePath;
        item.SourceFileName = Path.GetFileName(image.SourcePath);
        item.Definition = root;
        item.Target = image.Target;
        item.Address = (uint)root.Address;
        item.Size = checked((uint)Math.Min(root.SizeUnits, uint.MaxValue));
    }

    private static void ApplyVerified(UserSymbolInfo item, FirmwareImage image, FirmwareSymbol root, AccessResolution access)
    {
        UpdateRoot(item, image, root);
        item.Name = root.Name + access.Path;
        item.MemberPath = access.Path;
        item.Mode = AccessMode.Automatic;
        item.Offset = 0;
        item.DataType = access.Scalar;
        item.Access = access;
        item.InputKind = access.Path.Contains('[') ? SymbolInputKind.ArrayIndex : SymbolInputKind.Offset;
        item.RefreshAccessDisplay();
    }
}
