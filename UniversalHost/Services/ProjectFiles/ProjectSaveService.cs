using CsvHelper;
using Dock.Model.Controls;
using DynamicData;
using ReactiveUI;
using ReactiveUI.Binding;
using ReactiveUI.SourceGenerators;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using UniversalHost.FirmwareSymbols;
using UniversalHost.Models;
using UniversalHost.ProjectConverter;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services.Logging;
using UniversalHost.Services.Mcp;
using UniversalHost.Models.Symbols;

namespace UniversalHost.Services.ProjectFiles;

public partial class GlobalStatus : ReactiveObject
{
    // 静态单例实例
    public static GlobalStatus Instance { get; } = new();

    // 定义您需要绑定到 UI 的全局状态属性
    [Reactive] private bool _isProjectOpened = false;
    [Reactive] private bool _isMonitoring = false;
    [Reactive] private bool _isMonitorBusy;
    [Reactive] private bool _isConnected = false;
    [Reactive] private bool _isXcpSessionActive = false;
    [Reactive] private bool _isIapRunning = false;
    [Reactive] private bool _isSerialIapActive = false;


    private readonly ObservableAsPropertyHelper<bool> _canEditMonitorSymbol;
    public bool CanEditMonitorSymbol => _canEditMonitorSymbol.Value;
    private readonly ObservableAsPropertyHelper<bool> _canEditFirmwareSymbols;
    public bool CanEditFirmwareSymbols => _canEditFirmwareSymbols.Value;

    private readonly ObservableAsPropertyHelper<bool> _canStopMonitor;
    public bool CanStopMonitor => _canStopMonitor.Value;

    private readonly ObservableAsPropertyHelper<bool> _canStartMonitor;
    public bool CanStartMonitor => _canStartMonitor.Value;

    private readonly ObservableAsPropertyHelper<bool> _canConnectDevice;
    public bool CanConnectDevice => _canConnectDevice.Value;
    private readonly ObservableAsPropertyHelper<bool> _canEditCommunicationSettings;
    public bool CanEditCommunicationSettings => _canEditCommunicationSettings.Value;
    private GlobalStatus()
    {
        this.WhenAnyValue(
                x => x.IsProjectOpened,
                x => x.IsConnected,
                x => x.IsXcpSessionActive,
                x => x.IsSerialIapActive,
                (opened, connected, xcpActive, serialIapActive) => opened && !connected && !xcpActive && !serialIapActive)
            .ToProperty(this,
                        x => x.CanConnectDevice,
                        out _canConnectDevice);

        this.WhenAnyValue(
                x => x.IsConnected,
                x => x.IsXcpSessionActive,
                x => x.IsIapRunning,
                (connected, xcpActive, iapRunning) => !connected && !xcpActive && !iapRunning)
            .ToProperty(this,
                        x => x.CanEditCommunicationSettings,
                        out _canEditCommunicationSettings);

        this.WhenAnyValue(
                x => x.IsProjectOpened,
                x => x.IsMonitoring,
                x => x.IsMonitorBusy,
                (opened, monitoring, busy) => opened && !monitoring && !busy)
            .ToProperty(this,
                        x => x.CanEditMonitorSymbol,
                        out _canEditMonitorSymbol);

        this.WhenAnyValue(
                x => x.IsProjectOpened,
                x => x.IsConnected,
                x => x.IsXcpSessionActive,
                x => x.IsMonitoring,
                x => x.IsMonitorBusy,
                (opened, connected, xcpActive, monitoring, busy) => opened && !connected && !xcpActive && !monitoring && !busy)
            .ToProperty(this, x => x.CanEditFirmwareSymbols, out _canEditFirmwareSymbols);

        this.WhenAnyValue(
                x => x.IsConnected,
                x => x.IsMonitoring,
                x => x.IsMonitorBusy,
                (connected, monitoring, busy) => connected && !monitoring && !busy)
            .ToProperty(this,
                        x => x.CanStartMonitor,
                        out _canStartMonitor);
        this.WhenAnyValue(x => x.IsMonitoring, x => x.IsMonitorBusy, (monitoring, busy) => monitoring && !busy)
            .ToProperty(this, x => x.CanStopMonitor, out _canStopMonitor);

    }
}
public class ProjectSaveService : ReactiveObject
{
    private static readonly ProjectSaveService _instance = new ProjectSaveService();
    public static ProjectSaveService Instance => _instance;

    private string _projectFilePath = "";
    public string ProjectFilePath
    {
        get => _projectFilePath;
        set
        {
            this.RaiseAndSetIfChanged(ref _projectFilePath, value);
        }
    }

    private ProjectData _project = new();
    public ProjectData Project
    {
        get => _project;
        private set
        {
            this.RaiseAndSetIfChanged(ref _project, value);
            this.RaisePropertyChanged(nameof(General));
        }
    }

    public GeneralConfig General => Project.General;

    private readonly CompositeDisposable _disposables = [];
    private static readonly Dock.Serializer.SystemTextJson.DockSerializer _dockSerializer = new();
    private static readonly SemaphoreSlim _saveGate = new(1, 1);

    private sealed class PendingChanges
    {
        private int _parts;
        public void Mark(ProjectPart parts) => Interlocked.Or(ref _parts, (int)parts);
        public ProjectPart Take() => (ProjectPart)Interlocked.Exchange(ref _parts, 0);
    }

    private PendingChanges _pending = new();

    public static Task SaveSettingsAsync() =>
        WriteProjectAsync(Instance.ProjectFilePath, Instance.Project, null, Instance._pending);

    public static Task SaveProjectAsync(string path, IRootDock layout)
    {
        var source = Instance.ProjectFilePath;
        if (!string.IsNullOrEmpty(source) && Path.GetFullPath(source) == Path.GetFullPath(path))
            return WriteProjectAsync(path, Instance.Project, layout, Instance._pending);

        return WriteProjectAsync(path, Instance.Project, layout, sourcePath: source);
    }

    internal static Task WriteNewProjectAsync(string path, ProjectData project, IRootDock layout) =>
        WriteProjectAsync(path, project, layout, context: new DockableRegistry.ContextSaveClass());

    // 同一工程的自动和手动保存共用待写入标记。新建和另存为独立写入全部配置。
    private static async Task WriteProjectAsync(string path, ProjectData project, IRootDock? layout,
        PendingChanges? pending = null, string? sourcePath = null, DockableRegistry.ContextSaveClass? context = null)
    {
        await _saveGate.WaitAsync();
        var parts = pending?.Take() ?? ProjectPart.All;
        try
        {
            if (parts == 0 && layout == null) return;
            var create = pending == null || (layout != null && !File.Exists(path));
            var snapshot = CreateSettingsSnapshot(project, create ? ProjectPart.All : parts, sourcePath ?? path, path);
            await SaveArchiveAsync(path, create ? ZipArchiveMode.Create : ZipArchiveMode.Update,
                archive => WriteEntriesAsync(archive, snapshot, layout, context));
        }
        catch
        {
            // 保留失败的分区，同时不覆盖保存期间新产生的修改。
            pending?.Mark(parts);
            throw;
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private static async Task WriteEntriesAsync(ZipArchive archive, Dictionary<string, byte[]> snapshot,
        IRootDock? layout, DockableRegistry.ContextSaveClass? context)
    {
        bool update = archive.Mode == ZipArchiveMode.Update;
        if (!update || ProjectMetadataService.Read(archive).AppVersion != AppInfo.Version)
            await ProjectMetadataService.SaveAsync(archive);
        foreach (var (name, data) in snapshot)
        {
            if (update) archive.GetEntry(name)?.Delete();
            await using var output = await archive.CreateEntry(name, CompressionLevel.Optimal).OpenAsync();
            await output.WriteAsync(data);
        }

        if (layout == null) return;
        if (update)
        {
            archive.GetEntry(ProjectEntryNames.Layout)?.Delete();
            archive.GetEntry(ProjectEntryNames.Context)?.Delete();
        }
        var layoutEntry = archive.CreateEntry(ProjectEntryNames.Layout, CompressionLevel.Optimal);
        await using (var stream = await layoutEntry.OpenAsync())
        await using (var writer = new StreamWriter(stream))
            await writer.WriteAsync(_dockSerializer.Serialize(layout));

        if (context == null)
        {
            DockableRegistry.UpdateContextSave();
            context = DockableRegistry.ContextSave;
        }
        await using var streamContext = await archive.CreateEntry(ProjectEntryNames.Context, CompressionLevel.Optimal).OpenAsync();
        await JsonSerializer.SerializeAsync(streamContext, context);
    }

    private static async Task SaveArchiveAsync(string path, ZipArchiveMode mode, Func<ZipArchive, Task> writeEntries)
    {
        path = Path.GetFullPath(path);
        var temporaryPath = Path.Combine(Path.GetDirectoryName(path)!, $".uhprj-{Guid.NewGuid():N}.tmp");
        bool temporaryCreated = false;
        try
        {
            await using (var temporary = new FileStream(temporaryPath, FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None, 65536, useAsync: true))
            {
                temporaryCreated = true;
                if (mode == ZipArchiveMode.Update)
                {
                    await using var original = new FileStream(path, FileMode.Open,
                        FileAccess.Read, FileShare.Read, 65536, useAsync: true);
                    await original.CopyToAsync(temporary);
                    temporary.Position = 0;
                }

                await using (var archive = await ZipArchive.CreateAsync(temporary, mode, leaveOpen: true, entryNameEncoding: null))
                    await writeEntries(archive);

                await Task.Run(() => temporary.Flush(flushToDisk: true));
            }

            if (mode == ZipArchiveMode.Update || File.Exists(path))
                File.Replace(temporaryPath, path, destinationBackupFileName: null);
            else
                File.Move(temporaryPath, path);
            temporaryCreated = false;
        }
        finally
        {
            if (temporaryCreated)
                TemporaryFile.TryDelete(temporaryPath, LogModule.Project, Strings.LogProjectTempCleanupFailed);
        }
    }

    private static Dictionary<string, byte[]> CreateSettingsSnapshot(ProjectData project, ProjectPart parts,
        string sourcePath, string targetPath)
    {
        var entries = new Dictionary<string, byte[]>();
        bool rebase = sourcePath != targetPath &&
            Path.GetDirectoryName(Path.GetFullPath(sourcePath)) != Path.GetDirectoryName(Path.GetFullPath(targetPath));
        string Rebase(string path) => ProjectFilePathService.RebasePath(path, sourcePath, targetPath);
        lock (project.Monitoring.SyncRoot)
        {
            if (parts.HasFlag(ProjectPart.General))
                entries[ProjectEntryNames.General] = JsonSerializer.SerializeToUtf8Bytes(project.General);
            if (parts.HasFlag(ProjectPart.Firmware))
            {
                var images = project.Firmware.FirmwareSnapshots;
                entries[ProjectEntryNames.Firmware] = JsonSerializer.SerializeToUtf8Bytes(rebase
                    ? images.Select(image => image with { SourcePath = Rebase(image.SourcePath) })
                    : images);
            }
            if (parts.HasFlag(ProjectPart.Monitoring))
                entries[ProjectEntryNames.Monitoring] = JsonSerializer.SerializeToUtf8Bytes(project.Monitoring);
            if (parts.HasFlag(ProjectPart.Calibration))
                entries[ProjectEntryNames.Calibration] = JsonSerializer.SerializeToUtf8Bytes(project.Calibration.CalibratedSymbols.Items);
        }

        // 只有跨目录另存为需要重定位路径，不修改当前工程的符号身份。
        if (rebase)
        {
            var config = JsonNode.Parse(entries[ProjectEntryNames.General])!;
            var iap = config[nameof(GeneralConfig.IapConfig)]!;
            iap[nameof(IapConfig.IapFilePath)] = Rebase(iap[nameof(IapConfig.IapFilePath)]!.GetValue<string>());
            var paths = config[nameof(GeneralConfig.DeviceConfig)]!["SymbolFilePaths"]!.AsArray();
            for (int i = 0; i < paths.Count; i++)
                paths[i] = Rebase(paths[i]!.GetValue<string>());
            entries[ProjectEntryNames.General] = JsonSerializer.SerializeToUtf8Bytes(config);
            RebaseRows(ProjectEntryNames.Monitoring, nameof(MonitoringConfig.MonitoredSymbols));
            RebaseRows(ProjectEntryNames.Calibration);

            void RebaseRows(string name, string? list = null)
            {
                const string property = nameof(UserSymbolInfo.SourceKey);
                var data = JsonNode.Parse(entries[name])!;
                var rows = (list == null ? data : data[list]!).AsArray();
                foreach (var row in rows)
                    if (row?[property]?.GetValue<string>() is { Length: > 0 } key)
                        row[property] = Rebase(key);
                entries[name] = JsonSerializer.SerializeToUtf8Bytes(data);
            }
        }
        return entries;
    }

    internal sealed record LoadedProject(ProjectData Data, DockableRegistry.ContextSaveClass? Context, IRootDock? Layout,
        int ResetChannelCount = 0);

    internal static Task<(LoadedProject Project, ProjectConversionResult? Conversion)> ReadProjectAsync(string path) =>
        Task.Run<(LoadedProject, ProjectConversionResult?)>(async () =>
        {
            int formatVersion;
            using (var stream = OpenProjectFile(path))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                formatVersion = ProjectMetadataService.Read(archive, allowOlderVersion: true).FormatVersion;
                if (formatVersion == ProjectMetadata.CurrentFormatVersion)
                    return (ReadProjectEntries(archive), null);
            }

            var conversion = await ProjectConversionService.ConvertAsync(path, formatVersion);
            using var convertedStream = OpenProjectFile(path);
            using var convertedArchive = new ZipArchive(convertedStream, ZipArchiveMode.Read);
            ProjectMetadataService.Read(convertedArchive);
            return (ReadProjectEntries(convertedArchive), conversion);
        });

    private static FileStream OpenProjectFile(string path)
    {
        try
        {
            return new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new FileNotFoundException(Strings.ProjectFileNotFound(path), path, ex);
        }
    }

    private static LoadedProject ReadProjectEntries(ZipArchive archive)
    {
        var project = new ProjectData
        {
            General = ReadRequired<GeneralConfig>(ProjectEntryNames.General),
            Monitoring = ReadRequired<MonitoringConfig>(ProjectEntryNames.Monitoring)
        };
        project.Firmware.FirmwareSnapshots = ReadRequired<FirmwareImage[]>(ProjectEntryNames.Firmware);
        project.Calibration.CalibratedSymbols.AddOrUpdate(
            ReadRequired<List<CalibrateSymbolInfo>>(ProjectEntryNames.Calibration));
        var resetChannelCount = project.Monitoring.ResetMissingChannelAssignments();
        var context = ReadJsonEntry<DockableRegistry.ContextSaveClass>(archive.GetEntry(ProjectEntryNames.Context));

        IRootDock? layout = null;
        if (context != null && archive.GetEntry(ProjectEntryNames.Layout) is { } layoutEntry)
        {
            using var reader = new StreamReader(layoutEntry.Open());
            layout = _dockSerializer.Deserialize<IRootDock>(reader.ReadToEnd());
        }

        return new LoadedProject(project, context, layout, resetChannelCount);

        T ReadRequired<T>(string name) where T : class =>
            ReadJsonEntry<T>(archive.GetEntry(name)) ?? throw new InvalidDataException($"{Strings.CannotReadSettings} ({name})");
    }

    private static T? ReadJsonEntry<T>(ZipArchiveEntry? entry) where T : class
    {
        if (entry == null)
            return null;

        using var stream = entry.Open();
        return JsonSerializer.Deserialize<T>(stream);
    }

    internal static void ApplyProject(string path, LoadedProject project)
    {
        // 数据已完整读取，再切换当前工程并恢复引用新运行时的窗口。
        DockableRegistry.ClearAllDocuments();
        Update(path, project.Data);
        DockableRegistry.RebuildViewModels(project.Context ?? new DockableRegistry.ContextSaveClass());
    }

    public static void Update(string path, ProjectData? project = null)
    {
        Instance._disposables.Clear();
        Instance.ProjectFilePath = path;
        if (project != null)
            Instance.Project = project;
        var current = Instance.Project;
        var currentSettings = current.General;
        // 自动保存设置
        var pending = Instance._pending = new PendingChanges();
        current.SubscribeToAllChanges(pending.Mark, async () =>
        {
            // 捕获所属工程，避免旧工程的延迟回调保存到新工程路径。
            try
            {
                await WriteProjectAsync(path, current, null, pending);
            }
            catch (Exception ex)
            {
                LogService.ForModule(LogModule.Project).Error(ex, Strings.LogAutoSaveFailed, path);
            }
        }).DisposeWith(Instance._disposables);
        //日志初始化
        LogService.LogServiceConfig(System.IO.Path.GetDirectoryName(Instance.ProjectFilePath)!,
                     Instance.General.LogConfig.LogWriteToFileEnabled, Instance._disposables);
        currentSettings.McpPermissions.Changed.Subscribe(change =>
            DesktopAccess.Audit(OperationSource.Ui, "project_permission", "ok")
                .Information(Strings.LogProjectPermissionChanged, change.PropertyName, path))
            .DisposeWith(Instance._disposables);
        //订阅日志设置更新
        var isInitialLogConfiguration = true;
        currentSettings.LogConfig.WhenAnyValue(
            x => x.LogEnabled,
            x => x.LogEventLevelSetting,
            x => x.LogWriteToFileEnabled,
            (enabled, level, writeToFile) => (Enabled: enabled, Level: level, WriteToFile: writeToFile))
        .Subscribe(values =>
        {
            var effectiveLevel = values.Enabled
                ? values.Level
                : Serilog.Events.LogEventLevel.Fatal + 1;
            // WhenAnyValue 首次推送的是已保存配置，并非用户修改。
            LogService.SetLogLevel(effectiveLevel, logChange: !isInitialLogConfiguration);
            isInitialLogConfiguration = false;
            LogService.IsWriteToFileEnabled = values.WriteToFile;
        }).DisposeWith(Instance._disposables);
        //重建变量集合
        SymbolRuntimeService.RebuildSymbolRuntimes();
    }
}

file static class TemporaryFile
{
    public static void TryDelete(string path, LogModule module, string messageTemplate)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogService.ForModule(module).Warning(ex, messageTemplate, path);
        }
    }
}

public static class DataSaveService
{
    private static string GetCsvVariableName(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (char character in name)
        {
            builder.Append(character is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_'
                ? character
                : '_');
        }
        return builder.ToString();
    }
    public static string SaveToCsv(IReadOnlyList<MonitorSymbolRuntime> runtimes, string fileName)
    {
        string savePath = Path.Combine(Path.GetDirectoryName(ProjectSaveService.Instance.ProjectFilePath)!,
                                                      $"{fileName}_{DateTime.Now:yyyyMMdd_HHmmss}.csv");

        WriteCsv(runtimes, savePath);
        return savePath;
    }

    internal sealed record ChannelFile([property: JsonPropertyName("channelId")] ushort ChannelId,
        [property: JsonPropertyName("path")] string Path);
    internal sealed record ChannelFailure([property: JsonPropertyName("channelId")] ushort ChannelId,
        [property: JsonPropertyName("reason")] string Reason);
    internal enum ExportOutcome { Success, Partial, Failed }
    internal sealed record ExportResult([property: JsonPropertyName("files")] ChannelFile[] Files,
        [property: JsonPropertyName("failures")] ChannelFailure[] Failures)
    {
        [JsonIgnore]
        public ExportOutcome Outcome => Failures.Length == 0 ? ExportOutcome.Success
            : Files.Length == 0 ? ExportOutcome.Failed : ExportOutcome.Partial;

        [JsonPropertyName("status")]
        public string Status => Outcome switch
        {
            ExportOutcome.Success => "ok",
            ExportOutcome.Partial => "partial",
            _ => "failed"
        };

        [JsonPropertyName("path"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Path => Files.Length == 1 ? Files[0].Path : null;
    }

    internal static async Task<ExportResult> ExportMonitorAsync()
    {
        MonitoringConfiguration.EnsureEditable();
        using var operation = MonitoringConfiguration.BeginOperation();
        var directory = Path.GetDirectoryName(ProjectSaveService.Instance.ProjectFilePath)!;
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", System.Globalization.CultureInfo.InvariantCulture);
        return await Task.Run(() => SaveMonitorChannels(directory, stamp));
    }

    private static ExportResult SaveMonitorChannels(string directory, string stamp)
    {
        var channels = SymbolRuntimeService.MonitorSymbolRuntimesSource.Items
            .GroupBy(runtime => runtime.Symbol.ChannelId)
            .Where(channel => channel.Any(runtime => runtime.SampleHistory.Count != 0))
            .OrderBy(channel => channel.Key);

        List<ChannelFile> files = [];
        List<ChannelFailure> failures = [];
        foreach (var channel in channels)
        {
            ushort channelId = channel.Key;
            string path = Path.Combine(directory, $"data_{stamp}_ch{channelId}.csv");
            string temporary = Path.Combine(directory, $".{Guid.NewGuid():N}.csv.tmp");
            try
            {
                WriteCsv(channel.ToList(), temporary);
                File.Move(temporary, path);
                files.Add(new(channelId, path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add(new(channelId, ex.Message));
                TemporaryFile.TryDelete(temporary, LogModule.Monitoring, Strings.LogMonitorTempCleanupFailed);
            }
        }
        if (files.Count == 0 && failures.Count == 0) throw new InvalidOperationException(Strings.NoSamplesAvailable);
        return new(files.ToArray(), failures.ToArray());
    }

    private static void WriteCsv(IReadOnlyList<MonitorSymbolRuntime> runtimes, string savePath)
    {
        int maxLen = runtimes.Count == 0 ? 0 : runtimes.Max(runtime => runtime.SampleHistory.Count);
        if (maxLen == 0) throw new InvalidOperationException(Strings.NoSamplesAvailable);
        var columns = runtimes.Select(runtime => CreateCsvColumn(runtime.SampleHistory)).ToArray();
        using var writer = CsvWriter.ToFile(savePath);
        foreach (var runtime in runtimes)
            writer.WriteField(GetCsvVariableName(runtime.Symbol.Name));
        writer.EndRecord();

        writer.ParallelWrite(Enumerable.Range(0, maxLen), (csv, row) =>
        {
            foreach (var writeField in columns)
                writeField(csv, row);
            csv.EndRecord();
        }, Math.Min(12, Environment.ProcessorCount));
    }

    // 每列只匹配一次类型，保留原始整数精度，避免逐个采样装箱。
    private static Action<CsvWriter, int> CreateCsvColumn(SampleHistoryBuffer history)
    {
        return history switch
        {
            SampleHistoryBuffer<sbyte> values => Numeric(values),
            SampleHistoryBuffer<byte> values => Numeric(values),
            SampleHistoryBuffer<short> values => Numeric(values),
            SampleHistoryBuffer<ushort> values => Numeric(values),
            SampleHistoryBuffer<int> values => Numeric(values),
            SampleHistoryBuffer<uint> values => Numeric(values),
            SampleHistoryBuffer<long> values => Numeric(values),
            SampleHistoryBuffer<ulong> values => Numeric(values),
            SampleHistoryBuffer<float> values => Numeric(values),
            SampleHistoryBuffer<double> values => Numeric(values),
            SampleHistoryBuffer<bool> values => (csv, row) =>
            {
                if (row < values.Count) csv.WriteField(values.GetChronologicalValue(row) ? 1 : 0);
                else csv.WriteField(string.Empty);
            },
            _ => throw new NotSupportedException(history.GetType().Name)
        };

        static Action<CsvWriter, int> Numeric<T>(SampleHistoryBuffer<T> values) where T : struct, IUtf8SpanFormattable =>
            (csv, row) =>
            {
                if (row < values.Count) csv.WriteField(values.GetChronologicalValue(row));
                else csv.WriteField(string.Empty);
            };
    }
}
