using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DynamicData;
using DynamicData.Binding;
using ReactiveUI;
using ReactiveUI.Binding;
using ReactiveUI.Primitives.Signals;
using ReactiveUI.SourceGenerators;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UniversalHost.Models;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services;
using UniversalHost.Services.Communication.Serial;
using UniversalHost.Services.Localization;
using UniversalHost.Services.ProjectFiles;
using UniversalHost.Symbols;


namespace UniversalHost.ViewModels.Tools;

public partial class SettingViewModel : ReactiveObject, IDisposable
{
    public FirmwareImportCoordinator ImportCoordinator => FirmwareImportCoordinator.Instance;
    private bool CanChangeLayout()
    {
        try
        {
            FirmwareSymbolService.EnsureLayoutEditable();
            if (ImportCoordinator.IsBusy) throw new InvalidOperationException(Strings.WaitForFirmware);
            return true;
        }
        catch (InvalidOperationException ex)
        {
            NotificationService.Show(Strings.VariableAccess, ex.Message, NotificationType.Warning);
            return false;
        }
    }

    private bool CanChangeCalibrateSymbols()
    {
        if (!ImportCoordinator.IsBusy) return true;
        NotificationService.Show(Strings.VariableAccess, Strings.WaitForFirmware, NotificationType.Warning);
        return false;
    }
    internal void AddSymbol(SymbolTableEntry row, bool calibrate)
    {
        try
        {
            var access = SymbolSelectionService.AddConfiguredSymbol(row, calibrate);
            NotificationService.Show(calibrate ? Strings.SymbolAddedToCalibration : Strings.SymbolAddedToMonitoring,
                $"{access.SourceFileName} : {access.Name}", NotificationType.Success);
        }
        catch (Exception ex) { NotificationService.Show(Strings.AddVariable, ex.Message, NotificationType.Warning); }
    }
    public static SettingViewModel Instance { get; private set; } = new SettingViewModel();
    private readonly CompositeDisposable _disposables = [];
    private readonly CompositeDisposable _projectSubscriptions = [];

    [Reactive] private int _selectedSettingTab = 0;
    public ProjectSaveService ProjectSaveServiceInstance => ProjectSaveService.Instance;//用于UI绑定
    public GlobalStatus GlobalStatusInstance => GlobalStatus.Instance;//用于UI绑定
                                                                      // 设备设置
    public static IEnumerable<CommunicationMode> AvailableCommunicationModes => Enum.GetValues<CommunicationMode>();
    [Reactive] private byte? _deviceIDTemp;
    private readonly ReadOnlyObservableCollection<string> _symbolFilePaths;
    public ReadOnlyObservableCollection<string> SymbolFilePaths => _symbolFilePaths;
    private readonly IObservable<bool> _canEditFirmwareSymbols = GlobalStatus.Instance
        .WhenAnyValue(x => x.CanEditFirmwareSymbols)
        .WitnessOn(RxSchedulers.MainThreadScheduler);

    // 符号表过滤
    [Reactive] private string _symbolSearchText = string.Empty;

    // 使用 DynamicData 的过滤功能
    private readonly SourceList<SymbolTableEntry> _symbolRows = new();
    private readonly ReadOnlyObservableCollection<SymbolTableEntry> _filteredSymbols;
    public ReadOnlyObservableCollection<SymbolTableEntry> FilteredSymbols => _filteredSymbols;

    // 串口设置
    [Reactive] private int? _baudRateTemp;
    [Reactive] private UInt16? _serialTimeoutTemp;
    [Reactive] private UInt16? _serialRetryTimesTemp;
    [Reactive] private UInt16? _serialTurnaroundDelayTemp;

    // 串口和IP的SourceList，用于更新数据
    private readonly SourceList<string> _serialPortSource;
    private readonly SourceList<string> _localIPSource;

    private readonly ReadOnlyObservableCollection<string> _availableSerialPorts;
    public ReadOnlyObservableCollection<string> AvailableSerialPorts => _availableSerialPorts;
    public static IEnumerable<System.IO.Ports.Parity> AvailableParities => Enum.GetValues<System.IO.Ports.Parity>();
    public static IEnumerable<System.IO.Ports.StopBits> AvailableStopBits =>
        [System.IO.Ports.StopBits.One, System.IO.Ports.StopBits.OnePointFive, System.IO.Ports.StopBits.Two];
    public static IEnumerable<SerialDuplexMode> AvailableSerialDuplexModes => Enum.GetValues<SerialDuplexMode>();
    public static IEnumerable<SerialDirectionControl> AvailableSerialDirectionControls => Enum.GetValues<SerialDirectionControl>();

    // UDP设置
    private readonly ReadOnlyObservableCollection<string> _availableIPv4Addresses;
    public ReadOnlyObservableCollection<string> AvailableIPv4Addresses => _availableIPv4Addresses;
    [Reactive] private string? _remoteAddressTemp;//IP
    [Reactive] private string? _remoteAddressError;//IP错误提示
    [Reactive] private int? _iapLocalPortTemp;
    [Reactive] private int? _iapRemotePortTemp;
    [Reactive] private int? _xcpLocalPortTemp;
    [Reactive] private int? _xcpRemotePortTemp;
    [Reactive] private int? _udpTimeoutTemp = 10;
    [Reactive] private UInt16? _udpRetryTimesTemp = 10;

    // 监控
    private readonly MonitorChannelRow _allMonitorChannels = new(null);
    private readonly DispatcherTimer _confirmChannelDeleteTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly ObservableCollection<MonitorChannelRow> _monitorChannels = [];
    public ReadOnlyObservableCollection<MonitorChannelRow> MonitorChannels { get; }
    [Reactive] private MonitorChannelRow[] _monitorChannelFilters = [];
    [Reactive] private MonitorChannelRow? _selectedMonitorChannel;
    [Reactive] private decimal? _newMonitorChannelId = 1;
    [Reactive] private string? _monitorSerialBudget;

    public static IEnumerable<ScalarType> AvailableDataTypes => Enum.GetValues<ScalarType>();
    // 监控符号表
    [Reactive] private string _monitorSymbolSearchText = string.Empty;

    private readonly ReadOnlyObservableCollection<UserSymbolInfo> _filteredMonitorSymbols;
    public ReadOnlyObservableCollection<UserSymbolInfo> FilteredMonitorSymbols => _filteredMonitorSymbols;
    [Reactive] private bool? _selectAllMonitorSymbolsBox;
    [Reactive] private bool _isMonitorSymbolPropertiesOpen = true;
    //标定
    [Reactive] private string _calibrateSymbolSearchText = string.Empty;
    private readonly ReadOnlyObservableCollection<UserSymbolInfo> _filteredCalibrateSymbols;
    public ReadOnlyObservableCollection<UserSymbolInfo> FilteredCalibrateSymbols => _filteredCalibrateSymbols;
    [Reactive] private bool _isCalibrateSymbolPropertiesOpen = true;

    //指令
    [Reactive] private string _userCommandSearchText = string.Empty;
    private readonly ReadOnlyObservableCollection<UserCommand> _filteredUserCommands;
    public ReadOnlyObservableCollection<UserCommand> FilteredUserCommands => _filteredUserCommands;

    // IAP设置
    [Reactive] private string? _iapFilePathTemp;
    [Reactive] private string? _iapFilePathError;
    [Reactive] private UInt16? _waitForHandshakeTimeoutSecondsTemp;
    [Reactive] private UInt16? _waitForEraseTimeoutSecondsTemp;
    [Reactive] private UInt16? _waitForWriteTimeoutSecondsTemp;
    [Reactive] private UInt16? _waitForCheckTimeoutSecondsTemp;
    [Reactive] private UInt16? _waitForRebootTimeoutSecondsTemp;

    //日志设置
    public static IEnumerable<Serilog.Events.LogEventLevel> AvailableLogEventLevel => Enum.GetValues<Serilog.Events.LogEventLevel>();


    private void RefreshLanguage()
    {
        foreach (var row in MonitorChannelFilters) row.RefreshLabel();
        // Reuse resolved firmware rows. Only translated type labels can change.
        _symbolRows.Edit(rows =>
        {
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                string type = SymbolSelectionService.DisplayType(row.TypeCode);
                if (row.TypeName != type) rows[i] = row with { TypeName = type };
            }
        });
        if (!string.IsNullOrEmpty(RemoteAddressError)) RemoteAddressError = Strings.EnterAValidIPv4Address;
        if (!string.IsNullOrEmpty(IapFilePathError)) IapFilePathError = Strings.EnterAValidPath;
        RefreshSerialBudget(ProjectSaveService.Instance.Settings);
    }

    public SettingViewModel()
    {
        Loc.Changed += RefreshLanguage;

        //符号表路径
        // 使用 DynamicData 的 Switch：切换工程时退订旧集合，并清除旧项。
        ProjectSaveService.Instance.WhenAnyValue(x => x.Settings.DeviceConfig.SymbolFilePaths)
                                                .Select(source => source.Connect())
                                                .Switch()
                                                .Bind(out _symbolFilePaths)
                                                .RefCount()
                                                .Subscribe().DisposeWith(_disposables);
        // 符号过滤逻辑
        var symbolFilter = this.WhenValueChanged(x => x.SymbolSearchText)
                              .Throttle(TimeSpan.FromMilliseconds(100))
                              .Select(text => new Func<SymbolTableEntry, bool>(row => string.IsNullOrWhiteSpace(text) ||
                                  row.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || row.TypeName.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                                  row.AddressHex.Contains(text, StringComparison.OrdinalIgnoreCase) || row.SourceFileName.Contains(text, StringComparison.OrdinalIgnoreCase)));

        _symbolRows.DisposeWith(_disposables);
        Observable.Switch(ProjectSaveService.Instance.WhenAnyValue(x => x.Settings.DeviceConfig)
                    .Select(device => device.Symbols.Connect().QueryWhenChanged(_ => SymbolSelectionService.BuildRows(device))))
                    .WitnessOn(RxSchedulers.MainThreadScheduler)
                    .Subscribe(rows => _symbolRows.Edit(list => { list.Clear(); list.AddRange(rows); }))
                    .DisposeWith(_disposables);
        _symbolRows.Connect()
                    .Filter(symbolFilter)
                    .WitnessOn(RxSchedulers.MainThreadScheduler)
                    .Bind(out _filteredSymbols)
                    .Subscribe().DisposeWith(_disposables);
        MonitorChannels = new(_monitorChannels);
        _confirmChannelDeleteTimer.Tick += (_, _) => ResetChannelDeleteConfirmation();
        SelectedMonitorChannel = _allMonitorChannels;
        MonitorChannelFilters = [_allMonitorChannels];

        var monitorSymbolFilter = this.WhenAnyValue(x => x.MonitorSymbolSearchText)
            .Throttle(TimeSpan.FromMilliseconds(100))
            .CombineLatest(this.WhenAnyValue(x => x.SelectedMonitorChannel),
                (query, channel) => MonitoringConfiguration.VariableFilter(channel?.FilterId, query));

        ProjectSaveService.Instance.WhenAnyValue(x => x.Settings.MonitorConfig.MonitoredSymbols)
            .Select(source => source.Connect())
            .Switch()
            .AutoRefresh(symbol => symbol.ChannelId)
            .AutoRefresh(symbol => symbol.Alias, changeSetBuffer: TimeSpan.FromMilliseconds(100))
            .AutoRefresh(symbol => symbol.Description, changeSetBuffer: TimeSpan.FromMilliseconds(100))
            .AutoRefresh(symbol => symbol.IsMonitored, changeSetBuffer: TimeSpan.FromMilliseconds(50))
            .Filter(monitorSymbolFilter)
            .WitnessOn(RxSchedulers.MainThreadScheduler)
            .Bind(out _filteredMonitorSymbols)
            .QueryWhenChanged(cache =>
            {
                int enabled = cache.Items.Count(symbol => symbol.IsMonitored);
                return enabled == 0 ? false : enabled == cache.Count ? true : (bool?)null;
            })
            .Subscribe(state => SelectAllMonitorSymbolsBox = state)
            .DisposeWith(_disposables);

        GlobalStatusInstance.WhenAnyValue(x => x.CanEditMonitorSymbol)
            .Where(canEdit => !canEdit)
            .WitnessOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(_ => ResetChannelDeleteConfirmation()).DisposeWith(_disposables);
        //CAL
        var calibrateSymbolFilter = this.WhenValueChanged(x => x.CalibrateSymbolSearchText)
                                     .Throttle(TimeSpan.FromMilliseconds(100))
                                     .Select(UserSymbolInfo.CreateUserSymbolInfoSearchFilter);

        ProjectSaveService.Instance.WhenAnyValue(x => x.Settings.CalibrateConfig.CalibratedSymbols)
                          .Select(source => source.Connect())
                          .Switch()
                          .AutoRefresh(symbol => symbol.Alias, changeSetBuffer: TimeSpan.FromSeconds(1))
                          .AutoRefresh(symbol => symbol.Description, changeSetBuffer: TimeSpan.FromSeconds(1))
                          .Filter(calibrateSymbolFilter)
                          .WitnessOn(RxSchedulers.MainThreadScheduler)
                          .Bind(out _filteredCalibrateSymbols)
                          .Subscribe().DisposeWith(_disposables);

        // 初始化串口列表
        _serialPortSource = new SourceList<string>();
        _serialPortSource.AddRange(SerialPort.GetPortNames());
        _serialPortSource.Connect()
                       .Bind(out _availableSerialPorts)
                       .Subscribe().DisposeWith(_disposables);

        // 初始化本地IP列表
        _localIPSource = new SourceList<string>();
        _localIPSource.AddRange(GetLocalIPv4Addresses());
        _localIPSource.Connect()
                    .Bind(out _availableIPv4Addresses)
                    .Subscribe().DisposeWith(_disposables);

        // 用户指令过滤
        var userCommandFilter = this.WhenValueChanged(x => x.UserCommandSearchText)
                                        .Throttle(TimeSpan.FromMilliseconds(100))
                                        .Select(UserCommand.CreateUserSymbolInfoSearchFilter);

        ProjectSaveService.Instance.WhenAnyValue(x => x.Settings.UserCommandConfig.UserCommands)
                           .Select(source => source.Connect())
                           .Switch()
                           .AutoRefresh(c => c.Name, changeSetBuffer: TimeSpan.FromSeconds(1))
                           .AutoRefresh(c => c.Description, changeSetBuffer: TimeSpan.FromSeconds(1))
                           .Filter(userCommandFilter)
                           .WitnessOn(RxSchedulers.MainThreadScheduler)
                           .Bind(out _filteredUserCommands)
                           .Subscribe().DisposeWith(_disposables);
        ProjectSaveService.Instance.WhenAnyValue(x => x.Settings)
            .Subscribe(BindProjectSettings)
            .DisposeWith(_disposables);
    }

    internal void RefreshCommunicationSettings() => BindProjectSettings(ProjectSaveService.Instance.Settings);

    private void BindProjectSettings(ProjectSettings settings)
    {
        // 先停止旧输入回写，再读取新工程；所有回写都捕获本次工程的设置。
        _projectSubscriptions.Clear();
        // 串口相关
        DeviceIDTemp = settings.DeviceConfig.DeviceID;
        BaudRateTemp = settings.SerialConfig.BaudRate;
        SerialTimeoutTemp = settings.SerialConfig.TimeoutMilliseconds;
        SerialRetryTimesTemp = settings.SerialConfig.RetryTimes;
        SerialTurnaroundDelayTemp = settings.SerialConfig.TurnaroundDelayMilliseconds;

        this.WhenAnyValue(x => x.DeviceIDTemp)
            .BindWithDefault(v => DeviceIDTemp = v, v => settings.DeviceConfig.DeviceID = v, (byte)0).DisposeWith(_projectSubscriptions);
        this.WhenAnyValue(x => x.BaudRateTemp)
            .BindWithDefault(v => BaudRateTemp = v, v => settings.SerialConfig.BaudRate = v, 115200).DisposeWith(_projectSubscriptions);
        this.WhenAnyValue(x => x.SerialTimeoutTemp)
            .BindWithDefault(v => SerialTimeoutTemp = v, v => settings.SerialConfig.TimeoutMilliseconds = v, (UInt16)50).DisposeWith(_projectSubscriptions);
        this.WhenAnyValue(x => x.SerialRetryTimesTemp)
            .BindWithDefault(v => SerialRetryTimesTemp = v, v => settings.SerialConfig.RetryTimes = v, (UInt16)10).DisposeWith(_projectSubscriptions);
        this.WhenAnyValue(x => x.SerialTurnaroundDelayTemp)
            .BindWithDefault(v => SerialTurnaroundDelayTemp = v, v => settings.SerialConfig.TurnaroundDelayMilliseconds = v, (UInt16)2).DisposeWith(_projectSubscriptions);

        // UDP相关
        // 工程地址可能不属于当前网卡，仍须作为选项保留，避免双向绑定将其清空。
        var localAddress = settings.UdpConfig.LocalAddress;
        if (!string.IsNullOrEmpty(localAddress) && !_localIPSource.Items.Contains(localAddress))
            _localIPSource.Add(localAddress);

        // 检查UI输入的IP是否合法
        RemoteAddressTemp = settings.UdpConfig.RemoteAddress;
        this.WhenAnyValue<SettingViewModel, string?>(x => x.RemoteAddressTemp)
        .Subscribe((Action<string?>)(ip =>
        {
            if (string.IsNullOrWhiteSpace(ip))
            {
                settings.UdpConfig.RemoteAddress = "127.0.0.1";
                RemoteAddressError = null;
            }
            else if (IsStrictIPv4(ip))
            {
                settings.UdpConfig.RemoteAddress = ip;
                RemoteAddressError = null;
            }
            else
            {
                // 如果不合法则不做任何操作
                RemoteAddressError = Strings.EnterAValidIPv4Address;
            }
        })).DisposeWith(_projectSubscriptions);

        // init
        IapLocalPortTemp = settings.UdpConfig.IapLocalPort;
        IapRemotePortTemp = settings.UdpConfig.IapRemotePort;
        XcpLocalPortTemp = settings.UdpConfig.XcpLocalPort;
        XcpRemotePortTemp = settings.UdpConfig.XcpRemotePort;
        UdpTimeoutTemp = settings.UdpConfig.TimeoutMilliseconds;
        UdpRetryTimesTemp = settings.UdpConfig.RetryTimes;

        // check
        this.WhenAnyValue(x => x.IapLocalPortTemp)
            .BindWithDefault(v => IapLocalPortTemp = v, v => settings.UdpConfig.IapLocalPort = v, 50002).DisposeWith(_projectSubscriptions);
        this.WhenAnyValue(x => x.IapRemotePortTemp)
            .BindWithDefault(v => IapRemotePortTemp = v, v => settings.UdpConfig.IapRemotePort = v, 50001).DisposeWith(_projectSubscriptions);
        this.WhenAnyValue(x => x.XcpLocalPortTemp)
            .BindWithDefault(v => XcpLocalPortTemp = v, v => settings.UdpConfig.XcpLocalPort = v, 50010).DisposeWith(_projectSubscriptions);
        this.WhenAnyValue(x => x.XcpRemotePortTemp)
            .BindWithDefault(v => XcpRemotePortTemp = v, v => settings.UdpConfig.XcpRemotePort = v, 50011).DisposeWith(_projectSubscriptions);
        this.WhenAnyValue(x => x.UdpTimeoutTemp)
            .BindWithDefault(v => UdpTimeoutTemp = v, v => settings.UdpConfig.TimeoutMilliseconds = v, 50).DisposeWith(_projectSubscriptions);
        this.WhenAnyValue(x => x.UdpRetryTimesTemp)
            .BindWithDefault(v => UdpRetryTimesTemp = v, v => settings.UdpConfig.RetryTimes = v, (UInt16)10).DisposeWith(_projectSubscriptions);
        // 监控
        ResetChannelDeleteConfirmation();
        _monitorChannels.Clear();
        SelectedMonitorChannel = _allMonitorChannels;
        settings.MonitorConfig.Channels.Connect()
            .Transform(channel => new MonitorChannelRow(channel))
            .SortAndBind(_monitorChannels, SortExpressionComparer<MonitorChannelRow>.Ascending(row => row.ChannelId))
            .Subscribe(_ =>
            {
                var selected = SelectedMonitorChannel;
                MonitorChannelFilters = [_allMonitorChannels, .. _monitorChannels];
                SelectedMonitorChannel = selected != null && MonitorChannelFilters.Contains(selected) ? selected : _allMonitorChannels;
            }).DisposeWith(_projectSubscriptions);
        settings.MonitorConfig.Committed
            .Where(changes => changes != MonitorConfigChange.Settings)
            .Subscribe(_ => RefreshMonitorChannels()).DisposeWith(_projectSubscriptions);
        settings.DeviceConfig.WhenAnyValue(x => x.Mode)
            .WitnessOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(_ => RefreshMonitorChannels()).DisposeWith(_projectSubscriptions);
        settings.SerialConfig.WhenAnyValue(x => x.BaudRate, x => x.ParitySetting, x => x.StopBitsSetting, x => x.DuplexMode)
            .CombineLatest(settings.DeviceConfig.WhenAnyValue(x => x.Mode))
            .Subscribe(_ => RefreshSerialBudget(settings)).DisposeWith(_projectSubscriptions);

        // IAP相关
        IapFilePathTemp = settings.IapConfig.IapFilePath;
        this.WhenAnyValue(x => x.IapFilePathTemp)
        .Subscribe(path =>
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                // 空路径 → 使用应用程序当前地址
                settings.IapConfig.IapFilePath = AppContext.BaseDirectory;
                IapFilePathError = null;
            }
            else if (IsValidPath(path))
            {
                // 合法路径 → 同步
                settings.IapConfig.IapFilePath = path;
                IapFilePathError = null;
            }
            else
            {
                // 非法路径 → 提示错误
                IapFilePathError = Strings.EnterAValidPath;
            }
        }).DisposeWith(_projectSubscriptions);

        WaitForHandshakeTimeoutSecondsTemp = settings.IapConfig.WaitForHandshakeTimeoutSeconds;
        WaitForEraseTimeoutSecondsTemp = settings.IapConfig.WaitForEraseTimeoutSeconds;
        WaitForWriteTimeoutSecondsTemp = settings.IapConfig.WaitForWriteTimeoutSeconds;
        WaitForCheckTimeoutSecondsTemp = settings.IapConfig.WaitForCheckTimeoutSeconds;
        WaitForRebootTimeoutSecondsTemp = settings.IapConfig.WaitForRebootTimeoutSeconds;

        this.WhenAnyValue(x => x.WaitForHandshakeTimeoutSecondsTemp)
            .BindWithDefault(v => WaitForHandshakeTimeoutSecondsTemp = v, v => settings.IapConfig.WaitForHandshakeTimeoutSeconds = v, (UInt16)5).DisposeWith(_projectSubscriptions);

        this.WhenAnyValue(x => x.WaitForEraseTimeoutSecondsTemp)
            .BindWithDefault(v => WaitForEraseTimeoutSecondsTemp = v, v => settings.IapConfig.WaitForEraseTimeoutSeconds = v, (UInt16)10).DisposeWith(_projectSubscriptions);

        this.WhenAnyValue(x => x.WaitForWriteTimeoutSecondsTemp)
            .BindWithDefault(v => WaitForWriteTimeoutSecondsTemp = v, v => settings.IapConfig.WaitForWriteTimeoutSeconds = v, (UInt16)10).DisposeWith(_projectSubscriptions);

        this.WhenAnyValue(x => x.WaitForCheckTimeoutSecondsTemp)
            .BindWithDefault(v => WaitForCheckTimeoutSecondsTemp = v, v => settings.IapConfig.WaitForCheckTimeoutSeconds = v, (UInt16)10).DisposeWith(_projectSubscriptions);

        this.WhenAnyValue(x => x.WaitForRebootTimeoutSecondsTemp)
            .BindWithDefault(v => WaitForRebootTimeoutSecondsTemp = v, v => settings.IapConfig.WaitForRebootTimeoutSeconds = v, (UInt16)30).DisposeWith(_projectSubscriptions);

        // 升级工具也可以选择文件，设置窗口同步显示同一份路径。
        settings.IapConfig.WhenAnyValue(x => x.IapFilePath)
            .Subscribe(path => IapFilePathTemp = path)
            .DisposeWith(_projectSubscriptions);
    }

    public void Dispose()
    {
        _confirmChannelDeleteTimer.Stop();
        Loc.Changed -= RefreshLanguage;
        _disposables.Dispose();
        _projectSubscriptions.Dispose();
        _serialPortSource.Dispose();
        _localIPSource.Dispose();
    }
    #region MEA
    internal static void EditMonitor(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            NotificationService.Show(Strings.MonitoringSettings, ex.Message, NotificationType.Warning);
        }
    }

    private void RefreshMonitorChannels()
    {
        var stats = MonitoringConfiguration.StatisticsByChannel();
        bool serial = ProjectSaveService.Instance.Settings.DeviceConfig.Mode == CommunicationMode.Serial;
        foreach (var row in _monitorChannels)
            row.Refresh(stats.GetValueOrDefault(row.ChannelId, (0, 0, 0)), serial);
    }

    private void RefreshSerialBudget(ProjectSettings settings)
    {
        var port = settings.SerialConfig;
        MonitorSerialBudget = settings.DeviceConfig.Mode == CommunicationMode.Serial &&
            port.DuplexMode == SerialDuplexMode.FullDuplex && port.BaudRate > 0
            ? Strings.SerialReceiveBudget(SerialConnectionOptions.GetSuggestedReceiveBudget(port.BaudRate, port.ParitySetting, port.StopBitsSetting))
            : null;
    }

    [ReactiveCommand]
    private void AddMonitorChannel() => EditMonitor(() =>
    {
        if (NewMonitorChannelId is not { } id || id != decimal.Truncate(id))
            throw new ArgumentException(Strings.EnterAnIntegerChannelID);
        MonitoringConfiguration.Add((int)id);
    });

    [ReactiveCommand]
    private void ApplyMonitorChannelSamples(MonitorChannelRow row) => EditMonitor(() =>
    {
        if (row.PendingSamples is not { } samples || samples != decimal.Truncate(samples))
            throw new ArgumentException(Strings.EnterAnIntegerHistoryLength);
        if (row.Channel?.Samples == samples) return;
        MonitoringConfiguration.Update(row.ChannelId, samples: (int)samples);
        NotificationService.Show(Strings.Applied, Strings.ChannelHistoryLengthSetToSamples(row.ChannelId, samples), NotificationType.Success);
    });

    [ReactiveCommand]
    private void DeleteMonitorChannel(MonitorChannelRow row) => EditMonitor(() =>
    {
        if (!row.ConfirmDelete)
        {
            ResetChannelDeleteConfirmation();
            row.ConfirmDelete = true;
            _confirmChannelDeleteTimer.Start();
            return;
        }
        ResetChannelDeleteConfirmation();
        var moved = MonitoringConfiguration.Delete(row.ChannelId);
        NotificationService.Show(Strings.ChannelRemoved, Strings.ChannelRemovedSummary(row.ChannelId, moved.Length), NotificationType.Success);
    });

    private void ResetChannelDeleteConfirmation()
    {
        _confirmChannelDeleteTimer.Stop();
        foreach (var row in _monitorChannels)
            row.ConfirmDelete = false;
    }

    [ReactiveCommand]
    private void HeaderOfIsMonitoredChanged() => EditMonitor(() =>
    {
        // CheckBox 会先切换自身状态再执行命令，因此以各行状态决定操作。
        var symbols = FilteredMonitorSymbols.ToArray();
        var selectAll = symbols.Any(symbol => !symbol.IsMonitored);
        MonitoringConfiguration.SetEnabled(symbols, selectAll);
        SelectAllMonitorSymbolsBox = symbols.Length > 0 && selectAll;
    });

    internal void ToggleMonitorSymbols(UserSymbolInfo[] symbols) => EditMonitor(() =>
        MonitoringConfiguration.SetEnabled(symbols, symbols.Any(symbol => !symbol.IsMonitored)));

    [ReactiveCommand]
    private void AddMonitorSymbol(SymbolTableEntry symbol) => AddSymbol(symbol, false);
    [ReactiveCommand]
    private void ClearMonitorSymbols() => EditMonitor(() =>
    {
        var symbols = MonitoringConfiguration.Current.MonitoredSymbols;
        var count = symbols.Count;
        MonitoringConfiguration.Edit(symbols.Clear);
        NotificationService.Show(Strings.MonitoredVariablesCleared, Strings.RemovedVariables(count), NotificationType.Success);
    });
    [ReactiveCommand]
    private void RemoveDuplicateMonitorSymbols() => EditMonitor(() =>
    {
        int cnt = 0;
        MonitoringConfiguration.Edit(() => cnt = MonitoringConfiguration.Current.RemoveDuplicateSymbols());
        NotificationService.Show(Strings.Removed, Strings.RemovedDuplicateVariables(cnt), NotificationType.Success);
    });
    [ReactiveCommand]
    private void RemoveMonitorSymbol(UserSymbolInfo symbol) => RemoveMonitorSymbols([symbol]);

    internal void RemoveMonitorSymbols(UserSymbolInfo[] symbols) => EditMonitor(() =>
    {
        MonitoringConfiguration.Edit(() => MonitoringConfiguration.Current.MonitoredSymbols.Remove(symbols));
        NotifySymbolsRemoved(symbols, Strings.Monitoring);
    });
    #endregion
    #region CAL
    [ReactiveCommand]
    private void ClearCalibrateSymbols()
    {
        if (!CanChangeCalibrateSymbols()) return;
        var count = ProjectSaveService.Instance.Settings.CalibrateConfig.CalibratedSymbols.Count;
        ProjectSaveService.Instance.Settings.CalibrateConfig.CalibratedSymbols.Clear();
        NotificationService.Show(Strings.CalibrationVariablesCleared, Strings.RemovedVariables(count), NotificationType.Success);
    }
    [ReactiveCommand]
    private void RemoveDuplicateCalibrateSymbols()
    {
        if (!CanChangeCalibrateSymbols()) return;
        var cnt = ProjectSaveService.Instance.Settings.CalibrateConfig.RemoveDuplicateSymbols();
        NotificationService.Show(Strings.Removed, Strings.RemovedDuplicateVariables(cnt), NotificationType.Success);
    }
    [ReactiveCommand]
    private void AddCalibrateSymbol(SymbolTableEntry symbol) => AddSymbol(symbol, true);
    [ReactiveCommand]
    private void RemoveCalibrateSymbol(UserSymbolInfo symbol) => RemoveCalibrateSymbols([symbol]);

    internal void RemoveCalibrateSymbols(UserSymbolInfo[] symbols)
    {
        if (!CanChangeCalibrateSymbols()) return;
        ProjectSaveService.Instance.Settings.CalibrateConfig.CalibratedSymbols.Remove(symbols);
        NotifySymbolsRemoved(symbols, Strings.Calibration);
    }
    #endregion

    private static void NotifySymbolsRemoved(UserSymbolInfo[] symbols, string listName)
    {
        var message = symbols.Length == 1
            ? $"{symbols[0].SourceFileName} : {symbols[0].Name}"
            : Strings.RemovedCalibrationVariables(symbols.Length);
        NotificationService.Show(Strings.SymbolRemovedFrom(listName), message, NotificationType.Success);
    }

    [ReactiveCommand]
    private void ClearBitAliases(UserSymbolInfo symbol) => symbol.BitAliasesStorage = null;

    [ReactiveCommand]
    private void ClearAllBitAliases()
    {
        var settings = ProjectSaveService.Instance.Settings;
        var count = 0;
        foreach (var symbol in settings.MonitorConfig.MonitoredSymbols.Items
            .Concat(settings.CalibrateConfig.CalibratedSymbols.Items))
        {
            if (symbol.BitAliasesStorage != null)
                count++;
            symbol.BitAliasesStorage = null;
        }
        NotificationService.Show(Strings.BitAliasesCleared, Strings.ClearedBitAliasesForVariables(count), NotificationType.Success);
    }

    [ReactiveCommand(CanExecute = nameof(_canEditFirmwareSymbols))]
    private Task ReloadSymbolFileAsync() => ImportCoordinator.ReloadAsync();

    [ReactiveCommand(CanExecute = nameof(_canEditFirmwareSymbols))]
    private async Task SelectSymbolFileAsync(Window window)
    {
        var path = await PickSymbolFileAsync(window, Strings.SelectSymbolFile);
        if (path != null)
            await ImportCoordinator.ImportAsync(path);
    }

    public async Task UpdateSymbolFilePathAsync(Window window, string previousPath)
    {
        if (!CanChangeLayout()) return;
        var project = ProjectSaveService.Instance;
        var settings = project.Settings;
        var projectPath = project.ProjectFilePath;
        try
        {
            var path = await PickSymbolFileAsync(window, Strings.SelectReplacementFirmwareSymbolFile);
            if (path != null && ReferenceEquals(settings, project.Settings) && projectPath == project.ProjectFilePath)
                await ImportCoordinator.ImportAsync(path, previousPath);
        }
        catch (Exception ex)
        {
            NotificationService.Show(Strings.PathUpdateFailed, ex.Message, NotificationType.Error);
        }
    }

    private static async Task<string?> PickSymbolFileAsync(Window window, string title)
    {
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new(Strings.FirmwareSymbolFiles) { Patterns = ["*.elf", "*.axf", "*.out"] },
                new(Strings.AllFiles) { Patterns = ["*"] }
            ]
        });

        return files.Count > 0 ? files[0].Path.LocalPath : null;
    }

    [ReactiveCommand(CanExecute = nameof(_canEditFirmwareSymbols))]
    private void ClearSymbolFilePaths()
    {
        if (!CanChangeLayout()) return;
        var count = ProjectSaveService.Instance.Settings.DeviceConfig.SymbolFilePaths.Count;
        ProjectSaveService.Instance.Settings.DeviceConfig.SymbolFilePaths.Clear();
        FirmwareSymbolService.RemoveSnapshot(ProjectSaveService.Instance.Settings);
        NotificationService.Show(Strings.SymbolFileListCleared, Strings.RemovedPaths(count), NotificationType.Success);
    }

    [ReactiveCommand(CanExecute = nameof(_canEditFirmwareSymbols))]
    private void ClearSymbols()
    {
        if (!CanChangeLayout()) return;
        var count = ProjectSaveService.Instance.Settings.DeviceConfig.Symbols.Count;
        FirmwareSymbolService.RemoveSnapshot(ProjectSaveService.Instance.Settings);
        NotificationService.Show(Strings.SymbolsCleared, Strings.RemovedSymbols(count), NotificationType.Success);
    }

    [ReactiveCommand(CanExecute = nameof(_canEditFirmwareSymbols))]
    private void RemoveSymbolFile(string path)
    {
        if (!CanChangeLayout()) return;
        if (!string.IsNullOrEmpty(path))
        {
            ProjectSaveService.Instance.Settings.DeviceConfig.SymbolFilePaths.Remove(path);
            FirmwareSymbolService.RemoveSnapshot(ProjectSaveService.Instance.Settings, path);
        }
        NotificationService.Show(Strings.FileRemoved, Strings.RemovedFile(path), NotificationType.Success);
    }

    [ReactiveCommand]
    private void ShowSymbolFileInformation(string path)
    {
        var image = ProjectSaveService.Instance.Settings.DeviceConfig.FirmwareSnapshots.FirstOrDefault(f => f.SourcePath == path);
        NotificationService.Show(Strings.SavedFirmwareDetails, image == null ? Strings.NoSnapshotUpdateFirmwareSymbols :
            Strings.FirmwareDetailsFormat(image.Target.Format, image.Target.Platform, image.Target.Abi, image.Target.AddressUnitBits, image.Target.LittleEndian ? Strings.LittleEndian : Strings.BigEndian, image.Backend, image.Sha256), NotificationType.Info);
    }

    [ReactiveCommand]
    private async Task CopySymbolFilePathAsync((Window window, string path) parameter)
    {
        var (window, path) = parameter;
        if (!string.IsNullOrEmpty(path))
        {
            path = ProjectFilePathService.ResolvePath(path, ProjectSaveService.Instance.ProjectFilePath);
            var topLevel = TopLevel.GetTopLevel(window);
            if (topLevel?.Clipboard != null)
            {
                await topLevel.Clipboard.SetTextAsync(path);
            }
        }
        NotificationService.Show(Strings.PathCopiedToClipboard, path, NotificationType.Success);
    }

    [ReactiveCommand]
    private void OpenSymbolFileFolder(string path)
    {
        try
        {
            var directory = Path.GetDirectoryName(ProjectFilePathService.ResolvePath(path, ProjectSaveService.Instance.ProjectFilePath));
            // 根据操作系统打开文件夹
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = directory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            LogService.ForModule(LogModule.Symbols).Error(ex, "打开错误 {Reason}", ex.Message);
            NotificationService.Show(Strings.OpenError, ex.Message, NotificationType.Error);
        }
    }

    [ReactiveCommand]
    private void ClearUserCommands()
    {
        foreach (var item in ProjectSaveService.Instance.Settings.UserCommandConfig.UserCommands.Items)
        {
            item.Name = string.Empty;
            item.Description = string.Empty;
        }
    }
    // 刷新串口列表
    [ReactiveCommand]
    private void RefreshPorts()
    {
        var current_selection = ProjectSaveService.Instance.Settings.SerialConfig.SelectedSerialPort;

        // 同步增量更新，保留仍可用的列表项及其选择。
        UpdateAvailableItems(_serialPortSource, SerialPort.GetPortNames());

        // 刷新后恢复原选择。若原串口已不可用且有串口，默认选择第一个串口。
        if (_availableSerialPorts.Contains(current_selection))
        {
            ProjectSaveService.Instance.Settings.SerialConfig.SelectedSerialPort = current_selection;
        }
        else if (!string.IsNullOrEmpty(current_selection) && _availableSerialPorts.Count > 0)
        {
            ProjectSaveService.Instance.Settings.SerialConfig.SelectedSerialPort = _availableSerialPorts[0];
        }
        NotificationService.Show(Strings.SerialPortsRefreshed, String.Join(", ", _availableSerialPorts), NotificationType.Success);
    }

    // 刷新本地IP
    private static List<string> GetLocalIPv4Addresses()
    {
        List<string> ipList = [];
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up)
                continue;

            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                    ipList.Add(ua.Address.ToString());
            }
        }
        return ipList;
    }
    [ReactiveCommand]
    private void RefreshIP()
    {
        var current = ProjectSaveService.Instance.Settings.UdpConfig.LocalAddress;

        var addresses = GetLocalIPv4Addresses();
        if (!string.IsNullOrEmpty(current))
            addresses.Add(current);
        UpdateAvailableItems(_localIPSource, addresses);

        if (_availableIPv4Addresses.Contains(current))
            ProjectSaveService.Instance.Settings.UdpConfig.LocalAddress = current;

        NotificationService.Show(Strings.LocalIPAddressesRefreshed, String.Join(" ,", _availableIPv4Addresses), NotificationType.Success);
    }

    // 由 UI 线程上的初始化/刷新调用；不要清空仍有效的项，以免 ComboBox 丢失选择。
    private static void UpdateAvailableItems(SourceList<string> source, IEnumerable<string> items)
    {
        var available = items.Distinct().ToList();
        source.Edit(list =>
        {
            foreach (var item in list.Where(item => !available.Contains(item)).ToList())
                list.Remove(item);

            foreach (var item in available)
            {
                if (!list.Contains(item))
                    list.Add(item);
            }
        });
    }

    // 判断ipv4是否合法
    [GeneratedRegex(@"^((25[0-5]|2[0-4]\d|1\d{2}|[1-9]?\d)\.){3}(25[0-5]|2[0-4]\d|1\d{2}|[1-9]?\d)$")]
    private static partial Regex StrictIPv4Pattern();

    private static bool IsStrictIPv4(string ip) => StrictIPv4Pattern().IsMatch(ip);

    // 判断路径是否合法
    private static bool IsValidPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        // 检查是否包含非法字符
        if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return false;
        try
        {
            // 获取完整路径，这会验证路径格式
            string fullPath = ProjectFilePathService.ResolvePath(path, ProjectSaveService.Instance.ProjectFilePath);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

public static class ReactiveExtensions
{
    public static IDisposable BindWithDefault<TProperty>(
        this IObservable<TProperty?> source,
        Action<TProperty> writeBack,
        Action<TProperty> apply,
        TProperty defaultValue)
        where TProperty : struct
    {
        return source.Subscribe(value =>
        {
            apply(value ?? defaultValue);
            if (value is null)
                writeBack(defaultValue);
        });
    }
}
