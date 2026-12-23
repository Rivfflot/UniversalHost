using CsvHelper;
using Dock.Model.Controls;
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
using UniversalHost.Models;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services.Logging;
using UniversalHost.Services.Mcp;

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

    ProjectSettings _settings = new ProjectSettings();

    public ProjectSettings Settings
    {
        get => _settings;
        set
        {
            this.RaiseAndSetIfChanged(ref _settings, value);
        }
    }

    private readonly CompositeDisposable _disposables = [];
    private static readonly Dock.Serializer.SystemTextJson.DockSerializer _dockSerializer = new();
    private static readonly SemaphoreSlim _saveGate = new(1, 1);
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true
    };
    private const string SettingsEntryName = "settings.json";//设置项
    private const string LayoutEntryName = "layout.json";//布局
    private const string ContextEntryName = "context.json";//窗口上下文

    public static Task SaveSettingsAsync() => SaveSettingsAsync(Instance.ProjectFilePath, Instance.Settings);

    private static async Task SaveSettingsAsync(string path, ProjectSettings settings)
    {
        var settingsSnapshot = CreateSettingsSnapshot(settings, path, path);
        await SaveArchiveAsync(path, ZipArchiveMode.Update, async archive =>
        {
            // 更新前检查格式版本，避免覆盖当前程序无法读取的工程。
            ProjectMetadataService.Read(archive);
            archive.GetEntry(SettingsEntryName)?.Delete();
            await WriteJsonEntryAsync(archive, SettingsEntryName, settingsSnapshot);
            await ProjectMetadataService.SaveAsync(archive);
        });
    }

    public static async Task SaveProjectAsync(string path, IRootDock layout)
    {
        var settingsSnapshot = CreateSettingsSnapshot(Instance.Settings, Instance.ProjectFilePath, path);
        await WriteProjectAsync(path, settingsSnapshot, layout);
    }

    internal static Task WriteNewProjectAsync(string path, ProjectSettings settings, IRootDock layout) =>
        WriteProjectAsync(path, CreateSettingsSnapshot(settings, path, path), layout, new DockableRegistry.ContextSaveClass());

    private static Task WriteProjectAsync(string path, JsonNode settingsSnapshot, IRootDock layout,
        DockableRegistry.ContextSaveClass? newProjectContext = null) =>
        SaveArchiveAsync(path, ZipArchiveMode.Create, async archive =>
        {
            await ProjectMetadataService.SaveAsync(archive);
            await WriteJsonEntryAsync(archive, SettingsEntryName, settingsSnapshot);

            var layoutEntry = archive.CreateEntry(LayoutEntryName, CompressionLevel.Optimal);
            await using (var stream = await layoutEntry.OpenAsync())
            await using (var writer = new StreamWriter(stream))
                await writer.WriteAsync(_dockSerializer.Serialize(layout));

            var context = newProjectContext;
            if (context == null)
            {
                DockableRegistry.UpdateContextSave();
                context = DockableRegistry.ContextSave;
            }
            await WriteJsonEntryAsync(archive, ContextEntryName, context);
        });

    private static async Task SaveArchiveAsync(string path, ZipArchiveMode mode, Func<ZipArchive, Task> writeEntries)
    {
        path = Path.GetFullPath(path);
        var temporaryPath = Path.Combine(Path.GetDirectoryName(path)!, $".uhprj-{Guid.NewGuid():N}.tmp");
        bool temporaryCreated = false;
        // 自动保存和手动保存依次进行，设置更新始终基于上次提交的归档。
        await _saveGate.WaitAsync();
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
            _saveGate.Release();
            if (temporaryCreated)
                TemporaryFile.TryDelete(temporaryPath, LogModule.Project, "清理工程临时文件失败: {TemporaryPath}");
        }
    }

    private static async Task WriteJsonEntryAsync<T>(ZipArchive archive, string name, T value)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        await using var stream = await entry.OpenAsync();
        await JsonSerializer.SerializeAsync(stream, value, _jsonOptions);
    }


    // 仅调整保存快照：另存为到其他目录时继续指向原文件，不修改当前工程设置。
    private static JsonNode CreateSettingsSnapshot(ProjectSettings settings, string sourcePath, string targetPath)
    {
        JsonNode snapshot;
        lock (settings.MonitorConfig.SyncRoot)
            snapshot = JsonSerializer.SerializeToNode(settings, _jsonOptions)!;
        snapshot[nameof(ProjectSettings.IapConfig)]![nameof(IapConfig.IapFilePath)] =
            ProjectFilePathService.RebasePath(settings.IapConfig.IapFilePath, sourcePath, targetPath);
        var symbolPaths = new JsonArray();
        foreach (var filePath in settings.DeviceConfig.SymbolFilePaths.Items)
            symbolPaths.Add(ProjectFilePathService.RebasePath(filePath, sourcePath, targetPath));
        snapshot[nameof(ProjectSettings.DeviceConfig)]!["SymbolFilePaths"] = symbolPaths;
        // Snapshot identities must follow the same rebasing as their source list.
        // This changes only the serialized copy, never the loaded access layout.
        foreach (var row in snapshot[nameof(ProjectSettings.DeviceConfig)]!["FirmwareSnapshots"]!.AsArray())
            row!["SourcePath"] = ProjectFilePathService.RebasePath(row["SourcePath"]!.GetValue<string>(), sourcePath, targetPath);
        foreach (var row in snapshot[nameof(ProjectSettings.CalibrateConfig)]!["CalibratedSymbols"]!.AsArray())
            row!.AsObject().Remove(nameof(UserSymbolInfo.ChannelId));
        foreach (var rows in new[]
        {
            snapshot[nameof(ProjectSettings.MonitorConfig)]!["MonitoredSymbols"]!.AsArray(),
            snapshot[nameof(ProjectSettings.CalibrateConfig)]!["CalibratedSymbols"]!.AsArray()
        })
            foreach (var row in rows)
                if (row?[nameof(SymbolInfo.SourceKey)]?.GetValue<string>() is { Length: > 0 } key)
                    row[nameof(SymbolInfo.SourceKey)] = ProjectFilePathService.RebasePath(key, sourcePath, targetPath);
        return snapshot;
    }

    internal sealed record LoadedProject(ProjectSettings Settings, DockableRegistry.ContextSaveClass? Context, IRootDock? Layout);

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
        var settings = ReadJsonEntry<ProjectSettings>(archive.GetEntry(SettingsEntryName))
            ?? throw new InvalidDataException(Strings.CannotReadSettings);
        if (settings.MonitorConfig == null)
            throw new InvalidDataException(Strings.MonitoringSettingsMissing);
        settings.MonitorConfig.ValidateChannels();
        var context = ReadJsonEntry<DockableRegistry.ContextSaveClass>(archive.GetEntry(ContextEntryName));

        IRootDock? layout = null;
        if (context != null && archive.GetEntry(LayoutEntryName) is { } layoutEntry)
        {
            using var reader = new StreamReader(layoutEntry.Open());
            layout = _dockSerializer.Deserialize<IRootDock>(reader.ReadToEnd());
        }

        return new LoadedProject(settings, context, layout);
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
        Update(path, project.Settings);
        DockableRegistry.RebuildViewModels(project.Context ?? new DockableRegistry.ContextSaveClass());
    }

    public static void Update(string path, ProjectSettings? settings = null)
    {
        Instance._disposables.Clear();
        Instance.ProjectFilePath = path;
        if (settings != null)
        {
            Instance.Settings = settings;
        }
        var currentSettings = Instance.Settings;
        // 自动保存设置
        currentSettings.SubscribeToAllChanges(async () =>
        {
            // 捕获所属工程，避免旧工程的延迟回调保存到新工程路径。
            try
            {
                await SaveSettingsAsync(path, currentSettings);
            }
            catch (Exception ex)
            {
                LogService.ForModule(LogModule.Project).Error(ex, "自动保存设置失败: {ProjectPath}", path);
            }
        }).DisposeWith(Instance._disposables);
        //日志初始化
        LogService.LogServiceConfig(System.IO.Path.GetDirectoryName(Instance.ProjectFilePath)!,
                     Instance.Settings.LogConfig.LogWriteToFileEnabled, Instance._disposables);
        currentSettings.McpPermissions.Changed.Subscribe(change =>
            DesktopAccess.Audit(OperationSource.Ui, "project_permission", "ok")
                .Information("工程权限变更 {Permission} {Project}", change.PropertyName, path))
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
    public static string SaveToCsv(IReadOnlyList<SymbolRuntime> runtimes, string fileName)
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
                TemporaryFile.TryDelete(temporary, LogModule.Monitoring, "清理监控 CSV 临时文件失败 {Path}");
            }
        }
        if (files.Count == 0 && failures.Count == 0) throw new InvalidOperationException(Strings.NoSamplesAvailable);
        return new(files.ToArray(), failures.ToArray());
    }

    private static void WriteCsv(IReadOnlyList<SymbolRuntime> runtimes, string savePath)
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
