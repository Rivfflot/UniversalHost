using DynamicData;
using ReactiveUI;
using ReactiveUI.SourceGenerators;
using System;
using System.Linq;
using System.Threading.Tasks;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services.ProjectFiles;
using UniversalHost.FirmwareSymbols;

namespace UniversalHost.Services;

public sealed partial class FirmwareImportCoordinator : ReactiveObject
{
    public static FirmwareImportCoordinator Instance { get; } = new();
    [Reactive] private bool _isBusy;

    public async Task ReloadAsync()
    {
        try { ShowReport(await ReloadFilesAsync()); }
        catch (Exception ex) { NotificationService.Show(Strings.SymbolUpdateFailed, ex.Message, NotificationType.Error); }
    }

    internal async Task<FirmwareUpdateReport> ReloadFilesAsync()
    {
        if (IsBusy) throw new InvalidOperationException(Strings.ParsingFirmware);
        FirmwareSymbolService.EnsureLayoutEditable();
        IsBusy = true;
        try
        {
            var settings = ProjectSaveService.Instance.Settings;
            var projectPath = ProjectSaveService.Instance.ProjectFilePath;
            var report = await FirmwareSymbolService.UpdateAsync(settings, projectPath,
                stillCurrent: () => ReferenceEquals(settings, ProjectSaveService.Instance.Settings) &&
                    projectPath == ProjectSaveService.Instance.ProjectFilePath);
            return report;
        }
        finally { IsBusy = false; }
    }

    public async Task ImportAsync(string path, string? previousPath = null)
    {
        try { ShowReport(await ImportFileAsync(path, previousPath)); }
        catch (Exception ex) { NotificationService.Show(Strings.FirmwareImportFailed, ex.Message, NotificationType.Error); }
    }

    internal async Task<FirmwareUpdateReport> ImportFileAsync(string path, string? previousPath)
    {
        if (IsBusy) throw new InvalidOperationException(Strings.ParsingFirmware);
        FirmwareSymbolService.EnsureLayoutEditable();
        IsBusy = true;
        try
        {
            var settings = ProjectSaveService.Instance.Settings;
            var projectPath = ProjectSaveService.Instance.ProjectFilePath;
            var paths = settings.DeviceConfig.SymbolFilePaths;
            if (previousPath != null && !paths.Items.Contains(previousPath))
                throw new InvalidOperationException(Strings.OriginalFirmwarePathRemovedSelectIt);
            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            path = ProjectFilePathService.ResolvePath(path, projectPath);
            if (paths.Items.Any(p => p != previousPath && comparer.Equals(ProjectFilePathService.ResolvePath(p, projectPath), path)))
                throw new InvalidOperationException(previousPath == null
                    ? Strings.FileAlreadyListedUseUpdateSymbols
                    : Strings.FileAlreadyListedSelectAnotherFile);
            var storedPath = ProjectFilePathService.ToStoredPath(path, projectPath);
            var image = (await new FirmwareParser().ParseAsync(path)) with { SourcePath = storedPath };
            FirmwareSymbolService.EnsureUsableImage(image);
            FirmwareSymbolService.EnsureLayoutEditable();
            if (!ReferenceEquals(settings, ProjectSaveService.Instance.Settings) || projectPath != ProjectSaveService.Instance.ProjectFilePath)
                throw new OperationCanceledException(Strings.ProjectChangedDuringParsing);
            if (previousPath != null)
                return FirmwareSymbolService.ReplaceSnapshot(settings, previousPath, image);
            else
            {
                paths.Add(storedPath);
                return FirmwareSymbolService.ApplySnapshots(settings, [image]);
            }
        }
        finally { IsBusy = false; }
    }

    private static void ShowReport(FirmwareUpdateReport report)
    {
        var log = LogService.ForModule(LogModule.Symbols);
        foreach (var file in report.UpdatedFiles)
            log.Information("符号表更新完成，文件 {Path}，解析 {ParsedCount} 个根符号，更新 {UpdatedCount} 项变量，删除 {RemovedCount} 项变量",
                file.SourcePath, file.ParsedSymbolCount, file.UpdatedCount, file.RemovedCount);
        if (report.UpdatedFiles.Count > 0)
            NotificationService.Show(Strings.SymbolsUpdated,
                Strings.UpdatedFilesSymbolsIncludingMembersVariables(report.UpdatedFiles.Count, report.SymbolCount, report.Removed.Count),
                NotificationType.Success);
        if (report.Removed.Count > 0)
        {
            foreach (var item in report.Removed)
                log.Warning("符号表更新删除变量 {Variable}，文件 {Path}，原因 {Reason}", item.Path, item.SourcePath, item.Reason);
            var message = string.Join(Environment.NewLine, report.Removed.Select(r => $"{r.SourcePath} · {r.Path}：{r.Reason}"));
            NotificationService.Show(Strings.RemovedInvalidEntries(report.Removed.Count), message, NotificationType.Warning);
        }
        if (report.Diagnostics.Count > 0)
        {
            var message = string.Join(Environment.NewLine, report.Diagnostics);
            log.Warning("固件解析诊断: {Diagnostics}", message);
            NotificationService.Show(Strings.FirmwareDiagnostics, message, NotificationType.Warning);
        }
        if (report.Failures.Count > 0)
        {
            foreach (var failure in report.Failures)
                log.Error(failure.Error, "固件解析失败，已跳过 {Path}", failure.Path);
            var message = string.Join(Environment.NewLine, report.Failures.Select(f => $"{f.Path}：{f.Error.Message}"));
            NotificationService.Show(Strings.FirmwareParsingFailedFileSkipped, message, NotificationType.Error);
        }
    }
}
