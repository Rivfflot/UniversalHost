using DynamicData;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using UniversalHost.Models.Symbols;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services.ProjectFiles;

namespace UniversalHost.Services;

public static class SymbolRuntimeService
{
    private static readonly CompositeDisposable _disposables = [];

    private static readonly SourceCache<MonitorSymbolRuntime, Guid> _monitorSymbolRuntimesSource =
                                                    new SourceCache<MonitorSymbolRuntime, Guid>(x => x.Symbol.Id);
    public static SourceCache<MonitorSymbolRuntime, Guid> MonitorSymbolRuntimesSource => _monitorSymbolRuntimesSource;

    private static readonly SourceCache<CalibrateSymbolRuntime, Guid> _calibrateSymbolRuntimesSource =
                                                   new SourceCache<CalibrateSymbolRuntime, Guid>(x => x.Symbol.Id);
    public static SourceCache<CalibrateSymbolRuntime, Guid> CalibrateSymbolRuntimesSource => _calibrateSymbolRuntimesSource;

    private static void SynchronizeMonitorRuntimes(MonitorConfig config)
    {
        var configured = config.MonitoredSymbols.Items.Where(symbol => symbol.IsMonitored).ToDictionary(symbol => symbol.Id);
        var replaced = new HashSet<Guid>();
        _monitorSymbolRuntimesSource.Edit(cache =>
        {
            foreach (var id in cache.Keys.Except(configured.Keys).ToArray())
                cache.Remove(id);
            foreach (var symbol in configured.Values)
            {
                int capacity = config.Channels.Lookup(symbol.ChannelId).Value.Samples;
                var current = cache.Lookup(symbol.Id);
                if (current.HasValue)
                {
                    var runtime = current.Value;
                    if (ReferenceEquals(runtime.Symbol, symbol) && runtime.LayoutMatches && runtime.SampleHistory.Capacity == capacity)
                        continue;
                    replaced.Add(symbol.Id);
                }
                cache.AddOrUpdate(MonitorSymbolRuntime.CreateSymbolRuntime(symbol, capacity));
            }
        });
        if (replaced.Count == 0) return;
        foreach (var monitor in DockableRegistry.GridMonitorDocuments.Values)
            if (monitor.KeysSource.Items.Any(replaced.Contains))
                monitor.RefreshDisplay();
    }

    /// <summary>
    /// 读取工程文件后重建符号表运行时
    /// </summary>
    public static void RebuildSymbolRuntimes()
    {
        //先清除
        _disposables.Clear();
        _monitorSymbolRuntimesSource.Clear();
        _calibrateSymbolRuntimesSource.Clear();
        //重建SourceCache
        var monitor = ProjectSaveService.Instance.Settings.MonitorConfig;
        monitor.Committed
            .Where(changes => (changes & (MonitorConfigChange.Acquisition | MonitorConfigChange.Capacity)) != 0)
            .StartWith(MonitorConfigChange.Capacity)
            .Subscribe(changes =>
            {
                SynchronizeMonitorRuntimes(monitor);
                if (changes.HasFlag(MonitorConfigChange.Acquisition))
                    foreach (var runtime in _monitorSymbolRuntimesSource.Items)
                        runtime.ClearHistory();
            })
            .DisposeWith(_disposables);

        ProjectSaveService.Instance.Settings.CalibrateConfig.CalibratedSymbols.Connect()
            .AutoRefreshOnObservable(ObserveLayoutChanges)
            .Transform(symbol => CalibrateSymbolRuntime.CreateSymbolRuntime(symbol), transformOnRefresh: true)
            .PopulateInto(_calibrateSymbolRuntimesSource)
            .DisposeWith(_disposables);
        _calibrateSymbolRuntimesSource.Connect()
            .OnItemUpdated((runtime, _) =>
            {
                foreach (var grid in DockableRegistry.GridCalibrateDocuments.Values)
                    if (grid.KeysSource.Items.Contains(runtime.Symbol.Id))
                        grid.RefreshDisplay();
            })
            .Subscribe()
            .DisposeWith(_disposables);

        //ValueString 5Hz更新
        Observable.Interval(TimeSpan.FromMilliseconds(200))
            .Subscribe(_ =>
            {
                foreach (var runtime in _monitorSymbolRuntimesSource.Items)
                    runtime.ValueToString();
            })
            .DisposeWith(_disposables);
    }

    private static IObservable<string?> ObserveLayoutChanges(UserSymbolInfo symbol) =>
        symbol.Changed.Select(change => change.PropertyName).Where(UserSymbolInfo.AffectsLayout);
}
