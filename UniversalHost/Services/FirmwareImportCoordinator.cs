using DynamicData;
using ReactiveUI;
using ReactiveUI.SourceGenerators;
using System;
using System.Linq;
using System.Threading.Tasks;
using UniversalHost.Models.Symbols;
using UniversalHost.Services.ProjectFiles;
using UniversalHost.FirmwareSymbols;

namespace UniversalHost.Services;

public sealed partial class FirmwareImportCoordinator : ReactiveObject
{
    public static FirmwareImportCoordinator Instance { get; } = new();
    [Reactive] private bool _isBusy;

    public async Task ReloadAsync(IObservableList<SymbolTableEntry> rows)
    {
        try { ShowReport(await ReloadFilesAsync(), rows.Count); }
        catch (Exception ex) { NotificationService.Show(Strings.SymbolUpdateFailed, ex.Message, NotificationType.Error); }
    }

    public async Task ImportAsync(IObservableList<SymbolTableEntry> rows, string path, string? previousPath = null)
    {
        try { ShowReport(await ImportFileAsync(path, previousPath), rows.Count); }
        catch (Exception ex) { NotificationService.Show(Strings.FirmwareImportFailed, ex.Message, NotificationType.Error); }
    }

    internal async Task<FirmwareUpdateReport> ReloadFilesAsync()
    {
        if (IsBusy) throw new InvalidOperationException(Strings.ParsingFirmware);
        FirmwareSymbolService.EnsureLayoutEditable();
        IsBusy = true;
        try
        {
            var project = ProjectSaveService.Instance.Project;
            var projectPath = ProjectSaveService.Instance.ProjectFilePath;
            var report = await FirmwareSymbolService.UpdateAsync(project, projectPath,
                stillCurrent: () => ReferenceEquals(project, ProjectSaveService.Instance.Project) &&
                    projectPath == ProjectSaveService.Instance.ProjectFilePath);
            return report;
        }
        finally { IsBusy = false; }
    }

    internal async Task<FirmwareUpdateReport> ImportFileAsync(string path, string? previousPath)
    {
        if (IsBusy) throw new InvalidOperationException(Strings.ParsingFirmware);
        FirmwareSymbolService.EnsureLayoutEditable();
        IsBusy = true;
        try
        {
            var project = ProjectSaveService.Instance.Project;
            var projectPath = ProjectSaveService.Instance.ProjectFilePath;
            var paths = project.General.DeviceConfig.SymbolFilePaths;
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
            if (!ReferenceEquals(project, ProjectSaveService.Instance.Project) || projectPath != ProjectSaveService.Instance.ProjectFilePath)
                throw new OperationCanceledException(Strings.ProjectChangedDuringParsing);
            if (previousPath != null)
                return FirmwareSymbolService.ReplaceSnapshot(project, previousPath, image);
            else
            {
                paths.Add(storedPath);
                return FirmwareSymbolService.ApplySnapshots(project, [image]);
            }
        }
        finally { IsBusy = false; }
    }

    private static void ShowReport(FirmwareUpdateReport report, int symbolCount)
    {
        var log = LogService.ForModule(LogModule.Symbols);
        foreach (var file in report.UpdatedFiles)
            log.Information(Strings.LogSymbolsUpdated,
                file.SourcePath, file.ParsedSymbolCount, file.UpdatedCount, file.RemovedCount);
        if (report.UpdatedFiles.Count > 0)
            NotificationService.Show(Strings.SymbolsUpdated,
                Strings.UpdatedFilesSymbolsVariables(report.UpdatedFiles.Count, symbolCount, report.Removed.Count),
                NotificationType.Success);
        if (report.Removed.Count > 0)
        {
            foreach (var item in report.Removed)
                log.Warning(Strings.LogSymbolRemoved, item.Path, item.SourcePath, item.Reason);
            var message = string.Join(Environment.NewLine, report.Removed.Select(r => $"{r.SourcePath} · {r.Path}：{r.Reason}"));
            NotificationService.Show(Strings.RemovedInvalidEntries(report.Removed.Count), message, NotificationType.Warning);
        }
        if (report.Diagnostics.Count > 0)
        {
            var message = string.Join(Environment.NewLine, report.Diagnostics);
            log.Warning(Strings.LogFirmwareDiagnostics, message);
            NotificationService.Show(Strings.FirmwareDiagnostics, message, NotificationType.Warning);
        }
        if (report.Failures.Count > 0)
        {
            foreach (var failure in report.Failures)
                log.Error(failure.Error, Strings.LogFirmwareSkipped, failure.Path);
            var message = string.Join(Environment.NewLine, report.Failures.Select(f => $"{f.Path}：{f.Error.Message}"));
            NotificationService.Show(Strings.FirmwareParsingFailedFileSkipped, message, NotificationType.Error);
        }
    }
}
