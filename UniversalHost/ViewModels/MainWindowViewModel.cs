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
using UniversalHost.Services;
using UniversalHost.Services.Communication;
using UniversalHost.Symbols;
using UniversalHost.ViewModels.Tools;
using UniversalHost.ViewModels.Windows;
using UniversalHost.Views.Windows;

namespace UniversalHost.ViewModels;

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
    public Interaction<Documentation, RxVoid> ShowDocumentationWindow { get; } = new();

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
        #region 文件选项卡

        SaveProjectCommand = ReactiveCommand.CreateFromTask((async () =>
        {
            try
            {
                if (GlobalStatus.Instance.IsProjectOpened == false)
                {
                    throw new Exception("未打开工程");
                }
                else if (ProjectSaveService.Instance.ProjectFilePath == "")
                {
                    throw new Exception("路径为空");
                }
                else
                {
                    await ProjectSaveService.SaveProjectAsync(ProjectSaveService.Instance.ProjectFilePath, Layout);
                    OperationContext.Ui("project_save", "ok", LogModule.Project).Information("已保存工程 {ProjectPath}", ProjectSaveService.Instance.ProjectFilePath);
                    NotificationService.Show("保存成功", $"保存至: {ProjectSaveService.Instance.ProjectFilePath}", NotificationType.Success);
                }
            }
            catch (Exception ex)
            {
                OperationContext.Ui("project_save", "failed", LogModule.Project).Warning("保存失败 {Reason}", ex.Message);
                NotificationService.Show("保存错误", $"{ex.Message}", NotificationType.Error);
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
            if (start) NotificationService.Show("监控开始", "", NotificationType.Info);
        }
        catch (Exception ex) { NotificationService.Show("监控", ex.Message, NotificationType.Warning); }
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
                Title = "新建工程",
                SuggestedFileName = "NewProject",
                FileTypeChoices =
                    [
                        new("工程文件") { Patterns = ["*.uhprj"] },
                        new("所有文件") { Patterns = ["*"] }
                    ]
            });
            if (result != null)
            {
                await CreateProjectAsync(result.Path.LocalPath);
                OperationContext.Ui("project_new", "ok", LogModule.Project).Information("新建工程成功，路径: {ProjectPath}", result.Path.LocalPath);
                NotificationService.Show("新建工程成功", $"路径: {result.Path.AbsolutePath}", NotificationType.Success);
            }
        }
        catch (Exception ex)
        {
            OperationContext.Ui("project_new", "failed", LogModule.Project).Error(ex, "新建错误，{Reason}", ex.Message);
            NotificationService.Show("新建错误", ex.Message, NotificationType.Error);
        }
    }
    [ReactiveCommand]
    private async Task OpenProjectFileAsync(Window window)
    {
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择工程文件",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new("工程文件") { Patterns = ["*.uhprj"] },
                new("所有文件") { Patterns = ["*"] }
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
            NotificationService.Show("读取错误", ex.Message, NotificationType.Error);
        }
    }

    private bool _changingProject;
    internal async Task LoadProjectAsync(string projectPath)
    {
        if (_changingProject) throw new InvalidOperationException("工程正在切换");
        _changingProject = true;
        try { await LoadWorkspaceAsync(projectPath); }
        finally { _changingProject = false; }
    }

    private async Task LoadWorkspaceAsync(string projectPath)
    {
        var path = Path.GetFullPath(projectPath);
        var (project, conversion) = await ProjectSaveService.ReadProjectAsync(path);
        if (conversion is { RemovedSymbols.Count: > 0 })
            NotificationService.Show($"工程转换完成：已删除 {conversion.RemovedSymbols.Count} 个无法匹配的变量",
                string.Join(Environment.NewLine, conversion.RemovedSymbols.Select(
                    item => $"{item.Group}: {item.Name} ({item.Source})，{item.Reason}")), NotificationType.Warning);
        if (!GlobalStatus.Instance.CanEditCommunicationSettings) throw new InvalidOperationException("请先断开设备或结束升级");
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
            NotificationService.Show("布局读取错误", "已创建默认布局", NotificationType.Warning);
        }
        Layout = layout;
        Factory.InitLayout(Layout);

        GlobalStatus.Instance.IsProjectOpened = true;
        await Factory.StartPage.RecordAsync(path);
        NotificationService.Show("读取成功", conversion?.BackupPath == null
            ? $"已加载文件: {path}"
            : $"已转换并加载文件: {path}\n原工程备份: {conversion.BackupPath}", NotificationType.Success);
    }

    internal async Task CreateProjectAsync(string path)
    {
        if (_changingProject || !GlobalStatus.Instance.CanEditCommunicationSettings) throw new InvalidOperationException("工程或设备正忙");
        _changingProject = true;
        try
        {
            var settings = new ProjectSettings();
            var layout = Factory.CreateLayout();
            await ProjectSaveService.WriteNewProjectAsync(path, settings, layout);
            if (!GlobalStatus.Instance.CanEditCommunicationSettings) throw new InvalidOperationException("工程已创建，请先断开设备再打开");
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
                Title = "另存为工程",
                SuggestedFileName = "SaveAsProject",
                FileTypeChoices =
                    [
                        new("工程文件") { Patterns = ["*.uhprj"] },
                        new("所有文件") { Patterns = ["*"] }
                    ]
            });
            if (result != null)
            {
                await ProjectSaveService.SaveProjectAsync(result.Path.LocalPath, Layout);

                OperationContext.Ui("project_save_as", "ok", LogModule.Project).Information("成功另存为至 {ProjectPath}", result.Path.LocalPath);
                NotificationService.Show("另存为成功", $"路径: {result.Path.AbsolutePath}", NotificationType.Success);
            }
            else
            {
                return;
            }
        }
        catch (Exception ex)
        {
            OperationContext.Ui("project_save_as", "failed", LogModule.Project).Error(ex, "另存为错误, {Reason}", ex.Message);
            NotificationService.Show("另存为错误", ex.Message, NotificationType.Error);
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
            NotificationService.Show("设备已连接", "", NotificationType.Success);
        }
        catch (Exception ex) when (ex is TimeoutException || ex is TaskCanceledException)
        {
            OperationContext.Ui("device_connect", "failed", LogModule.Xcp).Error(ex, "设备连接超时");
            NotificationService.Show("设备连接错误", "连接超时", NotificationType.Error);
        }
        catch (Exception ex)
        {
            OperationContext.Ui("device_connect", "failed", LogModule.Xcp).Error(ex, "设备连接错误，{Reason}", ex.Message);
            NotificationService.Show("设备连接错误", ex.Message, NotificationType.Error);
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
            NotificationService.Show("设备已断开", "", NotificationType.Success);
            OperationContext.Ui("device_disconnect", "ok", LogModule.Xcp).Information("设备已断开");
        }
        catch (Exception ex)
        {
            OperationContext.Ui("device_disconnect", "failed", LogModule.Xcp).Error(ex, "设备断开连接错误，{Reason}", ex.Message);
            NotificationService.Show("设备断开连接错误", ex.Message, NotificationType.Error);
        }
    }

    [ReactiveCommand]
    private void ShowDeviceInformation()
    {
        if (XcpService.Client == null) return;

        List<string> info = [];

        string endian = XcpService.Client.DeviceStatus.ConnectRes.IsLittleEndian ? "端序：小端序" : "端序：大端序";
        info.Add(endian);
        info.Add(XcpService.Client.DeviceStatus.ConnectRes.Granularity.ToString());

        NotificationService.Show("设备信息", String.Join(Environment.NewLine, info));
    }

    #endregion
    [ReactiveCommand]
    private async Task SaveMonitorData()
    {
        try
        {
            var result = await DataSaveService.ExportMonitorAsync();
            var details = result.Files.Select(file => $"通道 {file.ChannelId}：{file.Path}")
                .Concat(result.Failures.Select(failure => $"通道 {failure.ChannelId}：{failure.Reason}"));
            var message = string.Join(Environment.NewLine, details);
            NotificationService.Show(result.Outcome switch
            {
                DataSaveService.ExportOutcome.Success => "保存成功",
                DataSaveService.ExportOutcome.Partial => "部分通道保存失败",
                _ => "保存失败"
            }, message, result.Outcome == DataSaveService.ExportOutcome.Success ? NotificationType.Success : NotificationType.Warning);
            OperationContext.Ui("monitor_export", result.Status, LogModule.Monitoring).Information("监控数据导出 {Result}", message);
        }
        catch (Exception ex)
        {
            NotificationService.Show("保存失败", ex.Message, NotificationType.Warning);
        }
    }

    [ReactiveCommand]
    private Task OpenShortcutsAsync() => OpenDocumentationAsync("快捷键");

    [ReactiveCommand]
    private Task OpenUserManualAsync() => OpenDocumentationAsync("使用说明");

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
                NotificationService.Show("打开工程目录失败", $"目录不存在或无法访问：{folder}", NotificationType.Warning);
                return;
            }

            if (!await window.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder)))
                NotificationService.Show("打开工程目录失败", $"系统无法打开目录：{folder}", NotificationType.Warning);
        }
        catch (Exception ex)
        {
            NotificationService.Show("打开工程目录失败", ex.Message, NotificationType.Warning);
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
            NotificationService.Show("打开 GitHub 失败", ex.Message, NotificationType.Warning);
        }
    }

    private async Task OpenDocumentationAsync(string title)
    {
        try
        {
            var document = await DocumentationService.LoadAsync(title);
            await ShowDocumentationWindow.Handle(document);
        }
        catch (Exception ex)
        {
            LogService.ForModule(LogModule.Application).Error(ex, "打开{Title}文档失败", title);
            NotificationService.Show($"打开{title}失败", ex.Message, NotificationType.Error);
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
    private async Task RenameTab(IDockable tab)
    {
        if (tab is not DocumentDock) return;

        string? newName = await ShowRenameDialog.Handle(tab.Title);

        if (!string.IsNullOrWhiteSpace(newName))
        {
            tab.Title = newName;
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
            NotificationService.Show("下载标定变量错误", "可下载变量数量为 0", NotificationType.Warning);
            return;
        }
        try
        {
            await XcpService.Client!.DownloadSymbols(items);
            NotificationService.Show("标定成功", $"共下载 {items.Count()} 个变量", NotificationType.Success);
        }
        catch (Exception ex)
        {
            NotificationService.Show("标定错误", ex.Message, NotificationType.Error);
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
            NotificationService.Show("上传标定变量错误", $"{unknownItems.Count}个变量: {errorDetails} 类型为 Unknown", NotificationType.Warning);
            return;
        }
        try
        {
            foreach (var item in SymbolRuntimeService.CalibrateSymbolRuntimesSource.Items)
            {
                await XcpService.Client!.UploadSymbol(item);
            }
            NotificationService.Show("上传标定变量成功", $"共上传{SymbolRuntimeService.CalibrateSymbolRuntimesSource.Count}个变量", NotificationType.Success);
        }
        catch (Exception ex)
        {
            NotificationService.Show("上传标定变量错误", ex.Message, NotificationType.Error);
        }
    }

    [ReactiveCommand]
    private async Task SaveCalibrateParameters()
    {
        try
        {
            string path = await CalibrateParametersSaveService.SaveAsync();
            NotificationService.Show("参数已保存", path, NotificationType.Success);
            OperationContext.Ui("calibration_export", "ok", LogModule.Calibration).Information("参数已保存, {Path}", path);
        }
        catch (Exception ex)
        {
            NotificationService.Show("参数保存失败", ex.Message, NotificationType.Warning);
        }
    }
    [ReactiveCommand]
    private async Task LoadCalibrateParameters(Window window)
    {
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择参数文件",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new("参数文件") { Patterns = ["*.json"] },
                new("所有文件") { Patterns = ["*"] }
            ]
        });

        if (files is { Count: > 0 })
        {
            var path = files[0].Path.LocalPath;
            try
            {
                var result = await CalibrateParametersSaveService.LoadAsync(path);
                string summary = $"已填入 {result.LoadedCount} 个标定变量，跳过 {result.SkippedCount} 项参数。";
                if (result.Messages.Count > 0)
                    summary += "\n" + string.Join("\n", result.Messages.Take(5))
                        + (result.Messages.Count > 5 ? "\n其余原因请查看日志。" : "");
                NotificationService.Show("参数读取结果", summary,
                    result.SkippedCount > 0 ? NotificationType.Warning : NotificationType.Success);
                var logger = OperationContext.Ui("calibration_import", result.SkippedCount == 0 ? "ok" : "partial", LogModule.Calibration);
                logger.Information("标定参数读取, {Path}, 已填入 {LoadedCount} 个变量, 跳过 {SkippedCount} 项参数",
                    path, result.LoadedCount, result.SkippedCount);
                foreach (var message in result.Messages) logger.Warning("标定参数跳过: {Reason}", message);
            }
            catch (Exception ex)
            {
                NotificationService.Show("参数读取失败", ex.Message, NotificationType.Warning);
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



    public void Dispose()
    {
#if DEBUG
        randomCts?.Cancel();
        randomCts?.Dispose();
#endif
        _disposables.Dispose();
    }
}
