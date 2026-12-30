using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;
using DynamicData;
using ReactiveUI;
using ReactiveUI.Binding;
using ReactiveUI.Primitives.Concurrency;
using ReactiveUI.Primitives.Signals;
using ReactiveUI.SourceGenerators;
using ScottPlot;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using UniversalHost.Models.Symbols;
using UniversalHost.Models.Plotting;
using UniversalHost.Services;
using UniversalHost.ViewModels.Windows;

namespace UniversalHost.ViewModels.Documents;

public partial class CurveMonitorLayout : ReactiveObject
{
    //曲线样式保存
    public class CurveItemStorage
    {
        public Guid Id { get; set; }
        public bool IsVisible { get; set; }
        public uint? ColorArgb { get; set; }
        public CurveAxisRange? YAxisRange { get; set; }
    }
    //曲线绑定项
    public partial class CurveItem : ReactiveObject
    {
        public Guid Id => Runtime.Symbol.Id;
        public MonitorSymbolRuntime Runtime { get; }
        public ScottPlot.Plottables.Signal? Signal;
        public ScottPlot.AxisPanels.LeftAxis? YAxis;
        public CurveAxisRange? YAxisRange { get; set; }
        #region Curve Style
        private bool _isVisible = true;
        public bool IsVisible
        {
            get => _isVisible;
            set
            {
                this.RaiseAndSetIfChanged(ref _isVisible, value);
                Signal?.IsVisible = value && Runtime.SampleHistory.Count > 0;
            }
        }
        private Avalonia.Media.Color _color;
        // 颜色属于曲线项，不能随视图停用时的绘图对象一起丢失。
        internal bool HasColor { get; private set; }
        public Avalonia.Media.Color Color
        {
            get => _color;
            set
            {
                HasColor = true;
                if (Signal is { } signal)
                    signal.Color = new ScottPlot.Color(value.R, value.G, value.B, value.A);
                this.RaiseAndSetIfChanged(ref _color, value);
                Brush = Avalonia.Media.Brush.Parse(Color.ToString());
                this.RaisePropertyChanged(nameof(Brush));
            }
        }
        [Reactive] private Avalonia.Media.IBrush _brush = Avalonia.Media.Brushes.Transparent;
        #endregion
        public CurveItem(MonitorSymbolRuntime runtime)
        {
            Runtime = runtime;
        }
        public void ApplyStorage(CurveItemStorage storage)
        {
            IsVisible = storage.IsVisible;
            YAxisRange = storage.YAxisRange is { IsValid: true } ? storage.YAxisRange : null;
            if (storage.ColorArgb is { } color) Color = Avalonia.Media.Color.FromUInt32(color);
        }
    }
    [JsonIgnore] private readonly SourceList<CurveItem> _curvesSource = new();
    [JsonIgnore] public ISourceList<CurveItem> CurvesSource => _curvesSource;
    private List<CurveItemStorage>? _pendingCurves;

    // 保留已有工程文件使用的字段名。
    [JsonPropertyName("BitsMonitorSymbols")]
    public List<CurveItemStorage> CurvesSourceStorage
    {
        get => _pendingCurves ?? CurvesSource.Items.Select(
                            x => new CurveItemStorage
                            {
                                Id = x.Id,
                                IsVisible = x.IsVisible,
                                ColorArgb = x.HasColor ? x.Color.ToUInt32() : null,
                                YAxisRange = x.YAxisRange,
                            }).ToList(); // 保存时：从 SourceList 转换到 List
        // 反序列化只保存 Id 和样式，不能查询上一工程或尚未建立的运行时。
        set => _pendingCurves = value ?? [];
    }

    internal void RestoreRuntimes(IObservableCache<MonitorSymbolRuntime, Guid> runtimes)
    {
        if (_pendingCurves == null) return;

        _curvesSource.Edit(list =>
        {
            list.Clear();
            foreach (var storage in _pendingCurves)
            {
                var lookup = runtimes.Lookup(storage.Id);
                if (!lookup.HasValue) continue;

                var item = new CurveItem(lookup.Value);
                item.ApplyStorage(storage);
                list.Add(item);
            }
        });
        _pendingCurves = null;
    }
    //页面布局保存项
    public Dictionary<ushort, CurveAxisRange> XAxisRanges { get; set; } = [];

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CurveAxisRange? XAxisRange
    {
        get => null;
        set
        {
            if (value is { IsValid: true })
                XAxisRanges.TryAdd(0, value);
        }
    }

    internal static CurveAxisRange FullXAxisRange(int capacity) => capacity == 1
        ? new() { Min = -0.5, Max = 0.5 }
        : new() { Min = 0, Max = capacity - 1 };

    internal CurveAxisRange? GetManualXAxisRange(ushort channelId) =>
        XAxisRanges.TryGetValue(channelId, out var range) && range is { IsValid: true } ? range : null;
    public CurveAxisRange? SharedYAxisRange { get; set; }
    public Guid? SelectedCurveId { get; set; }
    [JsonIgnore][Reactive] private GridLength _leftPanelLength = new(150);
    [JsonPropertyName("LeftPanelLength")]
    public double LeftPanelLengthStorage
    {
        get => _leftPanelLength.Value;
        set
        {
            _leftPanelLength = new(value);
        }
    }
    [Reactive] private bool _isNameVisible = true;
    [Reactive] private bool _isAliasVisible = true;
    [Reactive] private bool _isValueVisible = true;
    [Reactive] private bool _isUnitVisible = true;
    [Reactive] private bool _isYAxisAutoScaleEnabled = true;
    [Reactive] private bool _isSharedYAxisEnabled;
};
public partial class CurveMonitorViewModel : ReactiveObject, IDisposable
{
    private readonly CompositeDisposable _disposables = [];
    // 保存和恢复布局使用 Document Id
    public readonly string Id;
    public CurveMonitorLayout CurvesLayout { get; init; }
    public Action<CurveMonitorLayout.CurveItem>? RemoveCurve;
    public Action<CurveMonitorLayout.CurveItem>? AddCurve;
    public Action? RefreshCurve;
    // 激活的视图提供实时坐标快照；隐藏窗口直接使用布局中暂存的范围。
    public Action? CapturePlotState;
    internal Action<ushort?, CurveAxisRange?>? ApplyXAxisRange;

    internal void CaptureXAxisRange(ushort channelId, int capacity, double min, double max)
    {
        var channel = MonitoringConfiguration.Current.ChannelCache.Lookup(channelId);
        var full = CurveMonitorLayout.FullXAxisRange(capacity);
        if (channel.HasValue && channel.Value.Samples == capacity && (min != full.Min || max != full.Max)
            && CurveAxisRange.Create(min, max) is { } range)
            CurvesLayout.XAxisRanges[channelId] = range;
        else
            CurvesLayout.XAxisRanges.Remove(channelId);
    }

    internal void SetXAxisRange(ushort channelId, CurveAxisRange? range)
    {
        if (range == null)
            CurvesLayout.XAxisRanges.Remove(channelId);
        else
            CurvesLayout.XAxisRanges[channelId] = range;
        ApplyXAxisRange?.Invoke(channelId, range);
    }
    public ObservableCollection<CurveMonitorLayout.CurveItem> SelectedCurveItems { get; } = [];

    // 坐标轴、布局和测量统一使用选区末项。
    public CurveMonitorLayout.CurveItem? SelectedCurveItem
    {
        get => SelectedCurveItems.LastOrDefault();
        set
        {
            if (SelectedCurveItems.Count <= 1 && ReferenceEquals(value, SelectedCurveItem)) return;
            SelectedCurveItems.Clear();
            if (value != null) SelectedCurveItems.Add(value);
        }
    }
    // 测量模式和读数属于窗口运行时状态，不写入工程布局。
    private CurveMeasurementMode _measurementMode;
    public CurveMeasurementMode MeasurementMode
    {
        get => _measurementMode;
        private set
        {
            if (_measurementMode == value) return;
            this.RaiseAndSetIfChanged(ref _measurementMode, value);
            this.RaisePropertyChanged(nameof(IsMouseCoordinatesEnabled));
            this.RaisePropertyChanged(nameof(IsNearestPointEnabled));
            this.RaisePropertyChanged(nameof(IsVerticalCursorsEnabled));
            this.RaisePropertyChanged(nameof(IsHorizontalCursorsEnabled));
            this.RaisePropertyChanged(nameof(IsMeasurementReadoutVisible));
        }
    }
    public bool IsMouseCoordinatesEnabled
    {
        get => MeasurementMode == CurveMeasurementMode.MouseCoordinates;
        set => SetMeasurementMode(CurveMeasurementMode.MouseCoordinates, value);
    }
    public bool IsNearestPointEnabled
    {
        get => MeasurementMode == CurveMeasurementMode.NearestPoint;
        set => SetMeasurementMode(CurveMeasurementMode.NearestPoint, value);
    }
    public bool IsVerticalCursorsEnabled
    {
        get => MeasurementMode == CurveMeasurementMode.VerticalCursors;
        set => SetMeasurementMode(CurveMeasurementMode.VerticalCursors, value);
    }
    public bool IsHorizontalCursorsEnabled
    {
        get => MeasurementMode == CurveMeasurementMode.HorizontalCursors;
        set => SetMeasurementMode(CurveMeasurementMode.HorizontalCursors, value);
    }
    public bool IsMeasurementReadoutVisible => MeasurementMode != CurveMeasurementMode.None;
    [Reactive] private CurveMeasurementReadout _measurementReadout = CurveMeasurementReadout.Empty;

    private void SetMeasurementMode(CurveMeasurementMode mode, bool enabled)
    {
        if (enabled) MeasurementMode = mode;
        else if (MeasurementMode == mode) MeasurementMode = CurveMeasurementMode.None;
    }
    [ReactiveCommand]
    private void ToggleMouseCoordinates() => IsMouseCoordinatesEnabled = !IsMouseCoordinatesEnabled;
    [ReactiveCommand]
    private void ToggleNearestPoint() => IsNearestPointEnabled = !IsNearestPointEnabled;
    [ReactiveCommand]
    private void ToggleVerticalCursors() => IsVerticalCursorsEnabled = !IsVerticalCursorsEnabled;
    [ReactiveCommand]
    private void ToggleHorizontalCursors() => IsHorizontalCursorsEnabled = !IsHorizontalCursorsEnabled;
    // 数据源
    private readonly ReadOnlyObservableCollection<CurveMonitorLayout.CurveItem> _displayCurves;
    public ReadOnlyObservableCollection<CurveMonitorLayout.CurveItem> DisplayCurves => _displayCurves;
    public CurveMonitorViewModel(string id) : this(id, new CurveMonitorLayout()) { }
    public CurveMonitorViewModel(string id, CurveMonitorLayout layout)
    {
        Id = id;
        CurvesLayout = layout;
        SelectedCurveItems.CollectionChanged += (_, _) =>
        {
            if (SelectedCurveItem is { } selected) CurvesLayout.SelectedCurveId = selected.Id;
            this.RaisePropertyChanged(nameof(SelectedCurveItem));
            RefreshCurve?.Invoke();
        };
        CurvesLayout.RestoreRuntimes(SymbolRuntimeService.MonitorSymbolRuntimesSource);

        // 隐藏的窗口没有绘图对象，也要同步丢弃已失效的横轴范围。
        MonitoringConfiguration.Current.ChannelCache.Connect()
            .AutoRefresh(channel => channel.Samples)
            .WhereReasonsAre(ChangeReason.Refresh, ChangeReason.Remove)
            .Subscribe(changes =>
            {
                foreach (var change in changes)
                    CurvesLayout.XAxisRanges.Remove(change.Key);
            }).DisposeWith(_disposables);
        CurvesLayout.WhenAnyValue(x => x.IsYAxisAutoScaleEnabled)
            .Skip(1)
            .Where(enabled => enabled)
            .Subscribe(_ => CurvesLayout.XAxisRanges.Clear())
            .DisposeWith(_disposables);

        //源移除变量时移除此窗口的相应变量
        SymbolRuntimeService.MonitorSymbolRuntimesSource.Connect()
                    .OnItemRemoved(removed =>
                    {
                        var toRemove = CurvesLayout.CurvesSource.Items
                            .FirstOrDefault(x => x.Id == removed.Symbol.Id);

                        if (toRemove != null)
                        {
                            SelectedCurveItems.Remove(toRemove);
                            RemoveCurve?.Invoke(toRemove);
                            CurvesLayout.CurvesSource.Remove(toRemove);
                        }
                    })
                    .Subscribe()
                    .DisposeWith(_disposables);

        SymbolRuntimeService.MonitorSymbolRuntimesSource.Connect()
                    .OnItemUpdated((current, _) =>
                    {
                        var oldItem = CurvesLayout.CurvesSource.Items
                                    .FirstOrDefault(x => x.Id == current.Symbol.Id);

                        if (oldItem != null)
                        {
                            int selectedIndex = SelectedCurveItems.IndexOf(oldItem);
                            var newItem = new CurveMonitorLayout.CurveItem(current)
                            {
                                IsVisible = oldItem.IsVisible,
                            };
                            // 移除绘图对象前采集旧轴，运行时重建也保留独立纵轴范围。
                            RemoveCurve?.Invoke(oldItem);
                            newItem.YAxisRange = oldItem.YAxisRange;
                            if (oldItem.HasColor) newItem.Color = oldItem.Color;
                            CurvesLayout.CurvesSource.Replace(oldItem, newItem);
                            AddCurve?.Invoke(newItem);
                            if (selectedIndex >= 0)
                            {
                                // 等待 DisplayCurves 绑定完成，避免 ListBox 因新项尚未出现而清空选择。
                                RxSchedulers.MainThreadScheduler.Schedule(() =>
                                {
                                    SelectedCurveItems.Remove(oldItem);
                                    if (DisplayCurves.Contains(newItem) && !SelectedCurveItems.Contains(newItem))
                                        SelectedCurveItems.Insert(Math.Min(selectedIndex, SelectedCurveItems.Count), newItem);
                                }).DisposeWith(_disposables);
                            }
                        }
                    })
                    .Subscribe()
                    .DisposeWith(_disposables);

        CurvesLayout.CurvesSource.Connect()
                .WitnessOn(RxSchedulers.MainThreadScheduler)
                .Bind(out _displayCurves)
                .Subscribe(_ =>
                {
                    if (SelectedCurveItem == null && _displayCurves.Count > 0)
                        SelectedCurveItem = _displayCurves.FirstOrDefault(x => x.Id == CurvesLayout.SelectedCurveId)
                            ?? _displayCurves[0];
                })
                .DisposeWith(_disposables);

        // IsVisible 改变时刷新Plot
        CurvesLayout.CurvesSource.Connect()
             .WitnessOn(RxSchedulers.MainThreadScheduler)
             .AutoRefresh(x => x.IsVisible)
             .Subscribe((_) => { RefreshCurve?.Invoke(); }).DisposeWith(_disposables);


    }
    public bool Contains(Guid symbolId)
    {
        return CurvesLayout.CurvesSource.Items.Any(x => x.Id == symbolId);
    }
    public void AddOrRemoveSymbol(Guid symbolId)
    {
        var item = CurvesLayout.CurvesSource.Items.FirstOrDefault(x => x.Id == symbolId);
        // 如果存在，其移除
        if (item != null)
        {
            SelectedCurveItems.Remove(item);
            RemoveCurve?.Invoke(item);
            CurvesLayout.CurvesSource.Remove(item);
        }
        // 如果不存在，添加
        else
        {
            var newItem = new CurveMonitorLayout.CurveItem(SymbolRuntimeService.MonitorSymbolRuntimesSource.KeyValues[symbolId]);
            CurvesLayout.CurvesSource.Add(newItem);
            AddCurve?.Invoke(newItem);
        }
    }
    [ReactiveCommand]
    private void ResetCurveColors(IPalette? palette)
    {
        if (palette == null || DisplayCurves.Count == 0) return;

        for (int i = 0; i < DisplayCurves.Count; i++)
            DisplayCurves[i].Color = Avalonia.Media.Color.FromUInt32(palette.GetColor(i).ARGB);

        RefreshCurve?.Invoke();
    }
    [ReactiveCommand]
    private void SelectCurveItem(int number)
    {
        // 编号从 1 开始，超出当前变量数量时保留原选择。
        if (number < 1 || number > DisplayCurves.Count) return;
        SelectedCurveItem = DisplayCurves[number - 1];
    }
    [ReactiveCommand]
    private void ToggleYAxisAutoScale()
    {
        CurvesLayout.IsYAxisAutoScaleEnabled = !CurvesLayout.IsYAxisAutoScaleEnabled;
    }
    [ReactiveCommand]
    private void ToggleCurveItemVisible()
    {
        foreach (var item in SelectedCurveItems)
            item.IsVisible = !item.IsVisible;
    }
    /// <summary>
    /// 手动添加变量的按钮命令
    /// </summary>
    [ReactiveCommand]
    private async Task OpenAddDisplaySymbolWindow()
    {
        SelectWindowViewModel.Instance.UpdateDocumentId(Id);
        UniversalHost.Views.Windows.SelectSymbolWindow.Window.Show();
        UniversalHost.Views.Windows.SelectSymbolWindow.Window.Activate();
    }
    /// <summary>
    /// 手动删除选中变量的按钮命令
    /// </summary>
    [ReactiveCommand]
    private void RemoveSelectedSymbol()
    {
        if (SelectedCurveItems.Count == 0) return;
        var items = SelectedCurveItems.ToArray();
        SelectedCurveItems.Clear();
        foreach (var item in items) RemoveCurve?.Invoke(item);
        CurvesLayout.CurvesSource.RemoveMany(items);
    }
    [ReactiveCommand]
    void ClearSelectedSymbols()
    {
        foreach (var item in DisplayCurves)
        {
            RemoveCurve?.Invoke(item);
        }
        CurvesLayout.CurvesSource.Clear();
        SelectedCurveItem = null;
    }
    [ReactiveCommand]
    private Task CopySymbolNameAsync(TopLevel topLevel) =>
        CopySelectionAsync(topLevel, item => item.Runtime.Symbol.Name);
    [ReactiveCommand]
    private Task CopySymbolValueAsync(TopLevel topLevel) =>
        CopySelectionAsync(topLevel, item => item.Runtime.ValueString);

    private async Task CopySelectionAsync(TopLevel topLevel, Func<CurveMonitorLayout.CurveItem, string> getText)
    {
        if (topLevel?.Clipboard is not { } clipboard || SelectedCurveItems.Count == 0) return;
        var selected = SelectedCurveItems.ToHashSet();
        await clipboard.SetTextAsync(string.Join(Environment.NewLine, DisplayCurves.Where(selected.Contains).Select(getText)));
    }
    public void Dispose()
    {
        CurvesLayout.CurvesSource.Dispose();
        _disposables.Dispose();
    }
}
