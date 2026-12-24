using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.ReactiveUI.Controls;
using ReactiveUI;
using ReactiveUI.Binding;
using ReactiveUI.Primitives;
using ReactiveUI.Primitives.Signals;
using ReactiveUI.SourceGenerators;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reactive.Disposables;
using System.Threading;
using System.Threading.Tasks;
using UniversalHost.Models;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services;
using UniversalHost.Services.Communication;
using UniversalHost.Services.Localization;
using UniversalHost.Services.Logging;
using UniversalHost.Services.Mcp;
using UniversalHost.Services.ProjectFiles;
using UniversalHost.Symbols;
using UniversalHost.ViewModels.Documents;
using UniversalHost.ViewModels.Tools;
using UniversalHost.ViewModels.Windows;
using UniversalHost.Views.Windows;

namespace UniversalHost.ViewModels;

public sealed record WindowMove(IDockable Window, DocumentDock Target);

public partial class MainWindowViewModel : ReactiveObject, IDisposable
{
    public string AppVersion { get; } = AppInfo.Version;

    // CompositeDisposable 字段来管理所有订阅
    private readonly CompositeDisposable _disposables = [];
    //-------------菜单栏：文件 相关指令-------------
    //手动保存文件
    public ReactiveCommand<RxVoid, RxVoid> SaveProjectCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> ReloadSymbolsCommand { get; }
    //设置窗口
    public ReactiveCommand<int, RxVoid> OpenSettingTabCommand { get; }
    private readonly IObservable<bool> _canUseProjectCommands = GlobalStatus.Instance
        .WhenAnyValue(x => x.IsProjectOpened)
        .WitnessOn(RxSchedulers.MainThreadScheduler);
    private readonly IObservable<bool> _canTransferCalibration = GlobalStatus.Instance
        .WhenAnyValue(x => x.IsConnected)
        .WitnessOn(RxSchedulers.MainThreadScheduler);
    private LogViewerWindow? _logViewerWindow;
    public ReactiveCommand<RxVoid, RxVoid> StartMonitorCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> StopMonitorCommand { get; }
    public Interaction<string, string?> ShowRenameDialog { get; } = new Interaction<string, string?>();
    public Interaction<DocumentationTopic, RxVoid> ShowDocumentationWindow { get; } = new();

    [Reactive] private IRootDock _layout;
    [Reactive] private UniversalHost.DockFactory _factory;
    //主题图标
    [Reactive] private string _currentThemeIcon = "";
    public MainWindowViewModel()
    {
        if (Application.Current is { } app)
        {
            CurrentThemeIcon = app.ActualThemeVariant == ThemeVariant.Dark ? "🌙" : "🔆";

        }
        _factory = new DockFactory();

        _layout = _factory.CreateStartLayout();

        _factory.InitLayout(_layout);
        Loc.Changed += RefreshTitles;
        #region 文件选项卡

        SaveProjectCommand = ReactiveCommand.CreateFromTask((async () =>
        {
            try
            {
                if (GlobalStatus.Instance.IsProjectOpened == false)
                {
                    throw new Exception(Strings.NoProjectOpen);
                }
                else if (ProjectSaveService.Instance.ProjectFilePath == "")
                {
                    throw new Exception(Strings.EmptyPath);
                }
                else
                {
                    await ProjectSaveService.SaveProjectAsync(ProjectSaveService.Instance.ProjectFilePath, Layout);
                    OperationContext.Ui("project_save", "ok", LogModule.Project).Information("已保存工程 {ProjectPath}", ProjectSaveService.Instance.ProjectFilePath);
                    NotificationService.Show(Strings.Saved, Strings.SavedTo(ProjectSaveService.Instance.ProjectFilePath), NotificationType.Success);
                }
            }
            catch (Exception ex)
            {
                OperationContext.Ui("project_save", "failed", LogModule.Project).Warning("保存失败 {Reason}", ex.Message);
                NotificationService.Show(Strings.SaveError, $"{ex.Message}", NotificationType.Error);
            }
        }), _canUseProjectCommands);
        ReloadSymbolsCommand = ReactiveCommand.CreateFromTask(FirmwareImportCoordinator.Instance.ReloadAsync,
            GlobalStatus.Instance.WhenAnyValue(x => x.CanEditFirmwareSymbols)
                .WitnessOn(RxSchedulers.MainThreadScheduler));
        #endregion
        OpenSettingTabCommand = ReactiveCommand.Create<int>((Action<int>)(tabIndex =>
        {
            SettingViewModel.Instance.SelectedSettingTab = tabIndex;
            Factory.ShowOrCreateTool(Layout, DockableRegistry.SettingsToolId);
        }), _canUseProjectCommands);
        StartMonitorCommand = ReactiveCommand.CreateFromTask(() => RunMonitorAsync(true));
        StopMonitorCommand = ReactiveCommand.CreateFromTask(() => RunMonitorAsync(false));
    }

    private static async Task RunMonitorAsync(bool start)
    {
        try
        {
            await DesktopOperations.SetMonitoringAsync(start, OperationSource.Ui);
            if (start) NotificationService.Show(Strings.MonitoringStarted, "", NotificationType.Info);
        }
        catch (Exception ex) { NotificationService.Show(Strings.Monitoring, ex.Message, NotificationType.Warning); }
    }

    [ReactiveCommand(CanExecute = nameof(_canUseProjectCommands))]
    private void ToggleAllCurveYAxisAutoScale()
    {
        var curveWindows = DockableRegistry.CurveMonitorDocuments.Values;
        if (curveWindows.Count == 0) return;

        // 仅在全部开启时统一关闭；状态不一致时统一开启。
        var enableAutoScale = !curveWindows.All(window => window.CurvesLayout.IsYAxisAutoScaleEnabled);
        foreach (var window in curveWindows)
        {
            window.CurvesLayout.IsYAxisAutoScaleEnabled = enableAutoScale;
        }
    }
    #region 文件指令
    [ReactiveCommand]
    private void OpenLogViewer()
    {
        if (_logViewerWindow != null)
        {
            if (_logViewerWindow.WindowState == WindowState.Minimized)
                _logViewerWindow.WindowState = WindowState.Normal;
            _logViewerWindow.Show();
            _logViewerWindow.Activate();
            return;
        }

        string? folder = GlobalStatus.Instance.IsProjectOpened &&
            !string.IsNullOrWhiteSpace(ProjectSaveService.Instance.ProjectFilePath)
                ? Path.GetDirectoryName(Path.GetFullPath(ProjectSaveService.Instance.ProjectFilePath)) : null;
        var viewModel = new LogViewerWindowViewModel();
        var window = new LogViewerWindow(viewModel);
        WindowScreenSizing.FitAndCenter(window,
            (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow);
        _logViewerWindow = window;
        window.Closed += (_, _) => _logViewerWindow = null;
        // 使用独立窗口，让主窗口和日志窗口随焦点正常切换前后层级。
        window.Show();
        viewModel.Initialize(folder);
    }

    [ReactiveCommand]
    private async Task NewProjectFileAsync(Window window)
    {
        try
        {
            var result = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Strings.NewProject,
                SuggestedFileName = "NewProject",
                FileTypeChoices =
                    [
                        new(Strings.ProjectFiles) { Patterns = ["*.uhprj"] },
                        new(Strings.AllFiles) { Patterns = ["*"] }
                    ]
            });
            if (result != null)
            {
                await CreateProjectAsync(result.Path.LocalPath);
                OperationContext.Ui("project_new", "ok", LogModule.Project).Information("新建工程成功，路径: {ProjectPath}", result.Path.LocalPath);
                NotificationService.Show(Strings.ProjectCreated, Strings.Path(result.Path.AbsolutePath), NotificationType.Success);
            }
        }
        catch (Exception ex)
        {
            OperationContext.Ui("project_new", "failed", LogModule.Project).Error(ex, "新建错误，{Reason}", ex.Message);
            NotificationService.Show(Strings.CannotCreateProject, ex.Message, NotificationType.Error);
        }
    }
    [ReactiveCommand]
    private async Task OpenProjectFileAsync(Window window)
    {
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.ChooseProjectFile,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new(Strings.ProjectFiles) { Patterns = ["*.uhprj"] },
                new(Strings.AllFiles) { Patterns = ["*"] }
            ]
        });

        if (files is { Count: > 0 })
            await OpenProjectAsync(files[0].Path.LocalPath);
    }

    [ReactiveCommand]
    public async Task OpenProjectAsync(string projectPath)
    {
        try
        {
            await LoadProjectAsync(projectPath);
            OperationContext.Ui("project_open", "ok", LogModule.Project).Information("已加载文件 {ProjectPath}", projectPath);
        }
        catch (Exception ex)
        {
            OperationContext.Ui("project_open", "failed", LogModule.Project).Error(ex, "读取错误，{Reason}", ex.Message);
            NotificationService.Show(Strings.ReadError, ex.Message, NotificationType.Error);
        }
    }

    private bool _changingProject;
    internal async Task LoadProjectAsync(string projectPath)
    {
        if (_changingProject) throw new InvalidOperationException(Strings.SwitchingProjects);
        _changingProject = true;
        try { await LoadWorkspaceAsync(projectPath); }
        finally { _changingProject = false; }
    }

    private async Task LoadWorkspaceAsync(string projectPath)
    {
        var path = Path.GetFullPath(projectPath);
        var (project, conversion) = await ProjectSaveService.ReadProjectAsync(path);
        if (conversion is { RemovedSymbols.Count: > 0 })
            NotificationService.Show(Strings.ConversionCompleteRemovedUnmatchedVariables(conversion.RemovedSymbols.Count),
                string.Join(Environment.NewLine, conversion.RemovedSymbols.Select(
                    item => $"{item.Group}: {item.Name} ({item.Source})，{item.Reason}")), NotificationType.Warning);
        if (!GlobalStatus.Instance.CanEditCommunicationSettings) throw new InvalidOperationException(Strings.DisconnectOrFinishUpdatingFirst);
        ProjectSaveService.ApplyProject(path, project);
        var layout = project.Layout;
        if (layout?.HiddenDockables is { } hiddenDockables)
        {
            for (var i = hiddenDockables.Count - 1; i >= 0; i--)
            {
                if (hiddenDockables[i] is Document)
                    hiddenDockables.RemoveAt(i);
            }
        }
        _disposables.Clear();
        if (layout == null)
        {
            layout = Factory.CreateLayout();
            NotificationService.Show(Strings.CannotLoadLayout, Strings.DefaultLayoutCreated, NotificationType.Warning);
        }
        Layout = layout;
        Factory.InitLayout(Layout);

        GlobalStatus.Instance.IsProjectOpened = true;
        await Factory.StartPage.RecordAsync(path);
        NotificationService.Show(Strings.Loaded, conversion?.BackupPath == null
            ? Strings.LoadedFile(path)
            : Strings.ConvertedProjectLoaded(path, conversion.BackupPath), NotificationType.Success);
    }

    internal async Task CreateProjectAsync(string path)
    {
        if (_changingProject || !GlobalStatus.Instance.CanEditCommunicationSettings) throw new InvalidOperationException(Strings.ProjectOrDeviceBusy);
        _changingProject = true;
        try
        {
            var settings = new ProjectSettings();
            var layout = Factory.CreateLayout();
            await ProjectSaveService.WriteNewProjectAsync(path, settings, layout);
            if (!GlobalStatus.Instance.CanEditCommunicationSettings) throw new InvalidOperationException(Strings.ProjectCreatedDisconnectBeforeOpeningIt);
            _disposables.Clear();
            ProjectSaveService.ApplyProject(path, new(settings, null, layout));
            Layout = layout;
            Factory.InitLayout(Layout);
            GlobalStatus.Instance.IsProjectOpened = true;
            await Factory.StartPage.RecordAsync(path);
        }
        finally { _changingProject = false; }
    }

    [ReactiveCommand]
    private async Task SaveAsProjectFileAsync(Window window)
    {
        try
        {
            var result = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Strings.SaveProjectAs,
                SuggestedFileName = "SaveAsProject",
                FileTypeChoices =
                    [
                        new(Strings.ProjectFiles) { Patterns = ["*.uhprj"] },
                        new(Strings.AllFiles) { Patterns = ["*"] }
                    ]
            });
            if (result != null)
            {
                await ProjectSaveService.SaveProjectAsync(result.Path.LocalPath, Layout);

                OperationContext.Ui("project_save_as", "ok", LogModule.Project).Information("成功另存为至 {ProjectPath}", result.Path.LocalPath);
                NotificationService.Show(Strings.ProjectSavedAs, Strings.Path(result.Path.AbsolutePath), NotificationType.Success);
            }
            else
            {
                return;
            }
        }
        catch (Exception ex)
        {
            OperationContext.Ui("project_save_as", "failed", LogModule.Project).Error(ex, "另存为错误, {Reason}", ex.Message);
            NotificationService.Show(Strings.SaveAsFailed, ex.Message, NotificationType.Error);
        }
    }
    #endregion
    #region 设备
    [ReactiveCommand]
    private async Task ConnectDevice()
    {
        try
        {
            await DesktopOperations.ConnectDeviceAsync();
            OperationContext.Ui("device_connect", "ok", LogModule.Xcp).Information("设备连接成功");
            NotificationService.Show(Strings.DeviceConnected, "", NotificationType.Success);
        }
        catch (Exception ex) when (ex is TimeoutException || ex is TaskCanceledException)
        {
            OperationContext.Ui("device_connect", "failed", LogModule.Xcp).Error(ex, "设备连接超时");
            NotificationService.Show(Strings.ConnectionError, Strings.ConnectionTimedOut, NotificationType.Error);
        }
        catch (Exception ex)
        {
            OperationContext.Ui("device_connect", "failed", LogModule.Xcp).Error(ex, "设备连接错误，{Reason}", ex.Message);
            NotificationService.Show(Strings.ConnectionError, ex.Message, NotificationType.Error);
        }
    }
    [ReactiveCommand]
    private async Task DisconnectDevice()
    {
        if (XcpService.Client == null)
        {
            return;
        }
        try
        {
            await XcpService.DisconnectAsync();
            NotificationService.Show(Strings.DisconnectedFromDevice, "", NotificationType.Success);
            OperationContext.Ui("device_disconnect", "ok", LogModule.Xcp).Information("设备已断开");
        }
        catch (Exception ex)
        {
            OperationContext.Ui("device_disconnect", "failed", LogModule.Xcp).Error(ex, "设备断开连接错误，{Reason}", ex.Message);
            NotificationService.Show(Strings.DisconnectedNotice, ex.Message, NotificationType.Error);
        }
    }

    [ReactiveCommand]
    private void ShowDeviceInformation()
    {
        if (XcpService.Client == null) return;

        List<string> info = [];

        string endian = XcpService.Client.DeviceStatus.ConnectRes.IsLittleEndian ? Strings.ByteOrderLittleEndian : Strings.ByteOrderBigEndian;
        info.Add(endian);
        info.Add(XcpService.Client.DeviceStatus.ConnectRes.Granularity.ToString());

        NotificationService.Show(Strings.DeviceInfo, String.Join(Environment.NewLine, info));
    }

    #endregion
    [ReactiveCommand]
    private async Task SaveMonitorData()
    {
        try
        {
            var result = await DataSaveService.ExportMonitorAsync();
            var details = result.Files.Select(file => Strings.ChannelFile(file.ChannelId, file.Path))
                .Concat(result.Failures.Select(failure => Strings.ChannelFailure(failure.ChannelId, failure.Reason)));
            var message = string.Join(Environment.NewLine, details);
            NotificationService.Show(result.Outcome switch
            {
                DataSaveService.ExportOutcome.Success => Strings.Saved,
                DataSaveService.ExportOutcome.Partial => Strings.SomeChannelsCouldNotBeSaved,
                _ => Strings.SaveFailed
            }, message, result.Outcome == DataSaveService.ExportOutcome.Success ? NotificationType.Success : NotificationType.Warning);
            OperationContext.Ui("monitor_export", result.Status, LogModule.Monitoring).Information("监控数据导出 {Result}", message);
        }
        catch (Exception ex)
        {
            NotificationService.Show(Strings.SaveFailed, ex.Message, NotificationType.Warning);
        }
    }

    [ReactiveCommand]
    private Task OpenShortcutsAsync() => OpenDocumentationAsync(DocumentationTopic.Shortcuts);

    [ReactiveCommand]
    private Task OpenUserManualAsync() => OpenDocumentationAsync(DocumentationTopic.UserGuide);

    [ReactiveCommand]
    private async Task OpenProjectDirectoryAsync(Window window)
    {
        var projectPath = ProjectSaveService.Instance.ProjectFilePath;
        if (!GlobalStatus.Instance.IsProjectOpened || string.IsNullOrWhiteSpace(projectPath)) return;

        try
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(projectPath));
            if (folder is null || !Directory.Exists(folder))
            {
                NotificationService.Show(Strings.CannotOpenProjectFolder, Strings.FolderMissingOrInaccessible(folder), NotificationType.Warning);
                return;
            }

            if (!await window.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder)))
                NotificationService.Show(Strings.CannotOpenProjectFolder, Strings.CannotOpenFolder(folder), NotificationType.Warning);
        }
        catch (Exception ex)
        {
            NotificationService.Show(Strings.CannotOpenProjectFolder, ex.Message, NotificationType.Warning);
        }
    }

    [ReactiveCommand]
    private void OpenGitHubRepository()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "https://github.com/Rivfflot/UniversalHost",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            NotificationService.Show(Strings.CannotOpenGitHub, ex.Message, NotificationType.Warning);
        }
    }

    private async Task OpenDocumentationAsync(DocumentationTopic topic)
    {
        try
        {
            await ShowDocumentationWindow.Handle(topic);
        }
        catch (Exception ex)
        {
            LogService.ForModule(LogModule.Application).Error(ex, "打开{Title}文档失败", topic);
            NotificationService.Show(Strings.CannotOpen(topic == DocumentationTopic.Shortcuts ? Strings.Shortcuts : Strings.UserGuide), ex.Message, NotificationType.Error);
        }
    }

    [ReactiveCommand]
    internal void ResetDockLayout()
    {
        DockableRegistry.ClearAllDocuments();
        Layout = Factory.CreateLayout();
        Factory.InitLayout(Layout!);
    }
    #region 新建各种窗口
    internal void AddPanelToTab(IDockable panel, Point? position = null, DocumentDock? workspaceTab = null)
    {
        var tab = workspaceTab ?? Factory.ActivateWorkspaceTab(Layout);
        if (tab == null) return;
        if (workspaceTab is not null)
            Factory.SetActiveDockable(workspaceTab);
        DockFactory.SetMdiPosition(panel, position);
        Factory.AddDockable(tab, panel);
        Factory.SetActiveDockable(panel);
    }
    [ReactiveCommand]
    private void AddGridMonitorPanel(Point? position)
    {
        var panel = Factory.GetOrCreateGridMonitorDocument(Guid.NewGuid().ToString());
        AddPanelToTab(panel, position);
    }

    [ReactiveCommand]
    private void AddCurveMonitorPanel(Point? position)
    {
        var panel = Factory.GetOrCreateCurveMonitorDocument(Guid.NewGuid().ToString());
        AddPanelToTab(panel, position);
    }
    [ReactiveCommand]
    private void AddBitsMonitorPanel(Point? position)
    {
        var panel = Factory.GetOrCreateBitsMonitorDocument(Guid.NewGuid().ToString());
        AddPanelToTab(panel, position);
    }
    [ReactiveCommand]
    private void AddGridCalibratePanel(Point? position)
    {
        var panel = Factory.GetOrCreateGridCalibrateDocument(Guid.NewGuid().ToString());
        AddPanelToTab(panel, position);
    }
    [ReactiveCommand]
    private void AddCommandPanel()
    {
        var panel = Factory.GetOrCreateUserCommandDocument(Guid.NewGuid().ToString());
        AddPanelToTab(panel);
    }

    [ReactiveCommand]
    private void CreateNewTab()
    {
        Factory.CreateNewTab(Layout);
    }
    [ReactiveCommand]
    private void CloseWindow(IDockable window)
    {
        if (window is { CanClose: true }) Factory.CloseDockable(window);
    }

    [ReactiveCommand]
    private void MoveWindowToTab(WindowMove? move)
    {
        if (move is not (var window, var target)) return;
        if (window.Owner is not DocumentDock source || source == target ||
            Layout.DefaultDockable is not DocumentDock { VisibleDockables: { } tabs } ||
            !tabs.Contains(source) || !tabs.Contains(target)) return;

        Factory.MoveDockable(source, target, window, null);
        Factory.SetActiveDockable(target);
        Factory.SetActiveDockable(window);
    }

    internal static bool CanRename(IDockable item) =>
        DockFactory.FixedTitle(item.Id) == null &&
        (item is DocumentDock || item.Context is GridCalibrateViewModel or GridMonitorViewModel
            or CurveMonitorViewModel or BitsMonitorViewModel);

    [ReactiveCommand]
    private async Task RenameDockable(IDockable item)
    {
        if (!CanRename(item)) return;

        string? newName = await ShowRenameDialog.Handle(item.Title);

        if (!string.IsNullOrWhiteSpace(newName))
        {
            item.Title = newName;
        }
    }
    #endregion
    #region CAL command
    [ReactiveCommand(CanExecute = nameof(_canTransferCalibration))]
    private async Task DownloadValuesAsync()
    {
        var items = SymbolRuntimeService.CalibrateSymbolRuntimesSource.Items
                      .Where(item => !string.IsNullOrEmpty(item.ValueString));
        if (!items.Any())
        {
            NotificationService.Show(Strings.CalibrationDownloadFailed, Strings.NoVariablesToDownload, NotificationType.Warning);
            return;
        }
        try
        {
            await XcpService.Client!.DownloadSymbols(items);
            NotificationService.Show(Strings.CalibrationComplete, Strings.DownloadedVariables(items.Count()), NotificationType.Success);
        }
        catch (Exception ex)
        {
            NotificationService.Show(Strings.CalibrationError, ex.Message, NotificationType.Error);
        }

    }
    [ReactiveCommand(CanExecute = nameof(_canTransferCalibration))]
    private async Task UploadValuesAsync()
    {
        var unknownItems = SymbolRuntimeService.CalibrateSymbolRuntimesSource.Items.Where(item =>
                                                item.Symbol.DataType == ScalarType.Unknown).ToList();

        if (unknownItems.Count > 0)
        {
            var errorDetails = string.Join(", ", unknownItems.Select(i => $"{i.Symbol.Name}({i.Symbol.Alias})"));
            NotificationService.Show(Strings.CalibrationUploadFailed, Strings.VariablesWithUnknownType(unknownItems.Count, errorDetails), NotificationType.Warning);
            return;
        }
        try
        {
            foreach (var item in SymbolRuntimeService.CalibrateSymbolRuntimesSource.Items)
            {
                await XcpService.Client!.UploadSymbol(item);
            }
            NotificationService.Show(Strings.CalibrationUploadComplete, Strings.UploadedAllVariables(SymbolRuntimeService.CalibrateSymbolRuntimesSource.Count), NotificationType.Success);
        }
        catch (Exception ex)
        {
            NotificationService.Show(Strings.CalibrationUploadFailed, ex.Message, NotificationType.Error);
        }
    }

    [ReactiveCommand]
    private async Task SaveCalibrateParameters()
    {
        try
        {
            string path = await CalibrateParametersSaveService.SaveAsync();
            NotificationService.Show(Strings.ParametersSaved, path, NotificationType.Success);
            OperationContext.Ui("calibration_export", "ok", LogModule.Calibration).Information("参数已保存, {Path}", path);
        }
        catch (Exception ex)
        {
            NotificationService.Show(Strings.CannotSaveParameters, ex.Message, NotificationType.Warning);
        }
    }
    [ReactiveCommand]
    private async Task LoadCalibrateParameters(Window window)
    {
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.ChooseParameterFile,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new(Strings.ParameterFiles) { Patterns = ["*.json"] },
                new(Strings.AllFiles) { Patterns = ["*"] }
            ]
        });

        if (files is { Count: > 0 })
        {
            var path = files[0].Path.LocalPath;
            try
            {
                var result = await CalibrateParametersSaveService.LoadAsync(path);
                string summary = Strings.LoadedCalibrationValuesSkippedParameters(result.LoadedCount, result.SkippedCount);
                if (result.Messages.Count > 0)
                    summary += "\n" + string.Join("\n", result.Messages.Take(5))
                        + (result.Messages.Count > 5 ? Strings.NSeeTheLogForOtherReasons : "");
                NotificationService.Show(Strings.ParameterLoadResults, summary,
                    result.SkippedCount > 0 ? NotificationType.Warning : NotificationType.Success);
                var logger = OperationContext.Ui("calibration_import", result.SkippedCount == 0 ? "ok" : "partial", LogModule.Calibration);
                logger.Information("标定参数读取, {Path}, 已填入 {LoadedCount} 个变量, 跳过 {SkippedCount} 项参数",
                    path, result.LoadedCount, result.SkippedCount);
                foreach (var message in result.Messages) logger.Warning("标定参数跳过: {Reason}", message);
            }
            catch (Exception ex)
            {
                NotificationService.Show(Strings.ParameterLoadFailed, ex.Message, NotificationType.Warning);
            }
        }
    }
    #endregion
    [ReactiveCommand]
    private void OpenIapWindow(Point? position)
    {
        Factory.ShowOrCreateTool(Layout, DockableRegistry.IapToolId, position);
    }

    [ReactiveCommand]
    private void OpenFaultRecordTool(Point? position)
    {
        Factory.ShowOrCreateTool(Layout, DockableRegistry.FaultRecordToolId, position);
    }

#if DEBUG
    private CancellationTokenSource? randomCts;

    [ReactiveCommand]
    private void ToggleRandomData()
    {
        if (randomCts is null || randomCts.IsCancellationRequested)
        {
            randomCts?.Dispose();
            randomCts = new CancellationTokenSource();
            var token = randomCts.Token;
            var runtimes = SymbolRuntimeService.MonitorSymbolRuntimesSource.Items.ToArray();
            GlobalStatus.Instance.IsConnected = true;
            GlobalStatus.Instance.IsMonitoring = true;
            Task.Run(() =>
            {
                long intervalTicks = Stopwatch.Frequency / 10000L;
                long nextTriggerTick = Stopwatch.GetTimestamp();

                Thread.CurrentThread.Priority = ThreadPriority.Highest;

                while (!token.IsCancellationRequested)
                {
                    long currentTick = Stopwatch.GetTimestamp();

                    if (currentTick < nextTriggerTick)
                    {
                        Thread.SpinWait(10);
                        continue;
                    }
                    nextTriggerTick += intervalTicks;

                    // 生成随机数用来测试。
                    foreach (var runtime in runtimes)
                        runtime.AddRandomData();
                }
            }, token);
        }
        else
        {
            randomCts.Cancel();
            GlobalStatus.Instance.IsConnected = false;
            GlobalStatus.Instance.IsMonitoring = false;
        }
    }
#endif

    [ReactiveCommand]
    private void ToggleTheme()
    {
        if (Application.Current is { } app)
        {
            if (app.ActualThemeVariant == ThemeVariant.Dark)
            {
                CurrentThemeIcon = "🔆";//🔆🌙
                app.RequestedThemeVariant = ThemeVariant.Light;
            }
            else
            {
                CurrentThemeIcon = "🌙";
                app.RequestedThemeVariant = ThemeVariant.Dark;
            }
        }
    }



    private void RefreshTitles() => Factory.RefreshTitles(Layout);

    public void Dispose()
    {
        Loc.Changed -= RefreshTitles;
#if DEBUG
        randomCts?.Cancel();
        randomCts?.Dispose();
#endif
        _disposables.Dispose();
    }
}
