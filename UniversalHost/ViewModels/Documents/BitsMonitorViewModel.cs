using Avalonia.Media;
using DynamicData;
using DynamicData.Kernel;
using ReactiveUI;
using ReactiveUI.Primitives.Signals;
using ReactiveUI.SourceGenerators;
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
using UniversalHost.Services;
using UniversalHost.ViewModels.Windows;

namespace UniversalHost.ViewModels.Documents;

public partial class BitsMonitorLayout : ReactiveObject
{
    private static readonly string ZeroString = "0";
    private static readonly string OneString = "1";
    private static readonly IBrush DefaultBackground = Brushes.Transparent;
    private static readonly IBrush ActiveBackground = Brush.Parse("rgba(255,165,0,0.4)");
    public class BitStyle : ReactiveObject
    {
        public string Name => $"Bit {AliasInfo.Index}";
        public SymbolBitAlias AliasInfo { get; }
        private string _valueString = "";
        [JsonIgnore]
        public string ValueString
        {
            get => _valueString;
            set
            {
                if (_valueString != value)
                {
                    this.RaiseAndSetIfChanged(ref _valueString, value);
                    this.RaisePropertyChanged(nameof(BackgroundBrush));
                }
            }
        }
        [JsonIgnore] public IBrush BackgroundBrush => _valueString == OneString ? ActiveBackground : DefaultBackground;
        public BitStyle(SymbolBitAlias aliasInfo) { AliasInfo = aliasInfo; }
    }
    public partial class BitsMonitorSymbol : ReactiveObject
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        [JsonIgnore] public MonitorSymbolRuntime Runtime { get; } = new MonitorSymbolRuntime<byte>(new MonitorSymbolInfo(), 1);

        [JsonIgnore] public ObservableCollection<BitStyle> Bits { get; } = [];
        [Reactive] private bool _isExpanded = true;
        public BitsMonitorSymbol() { }
        public BitsMonitorSymbol(MonitorSymbolRuntime runtime)
        {
            Runtime = runtime;
            Id = runtime.Symbol.Id;
            for (int i = 0; i < (runtime.ValueSizeInBytes * 8); i++)
            {
                Bits.Add(new BitStyle(runtime.Symbol.GetBitAlias(i)));
            }
        }
        public void RefreshBits(Span<byte> buffer)
        {
            bool hasValue = Runtime.TryGetBitsValue(buffer[..Bits.Count]);
            for (int i = 0; i < Bits.Count; i++)
            {
                Bits[i].ValueString = !hasValue ? "" : buffer[i] == 0 ? ZeroString : OneString;
            }
        }
    }
    [JsonIgnore] private readonly ObservableCollection<BitsMonitorSymbol> _bitsMonitorSymbols = new([]);
    [JsonIgnore] public ObservableCollection<BitsMonitorSymbol> BitsMonitorSymbols => _bitsMonitorSymbols;
    private List<BitsMonitorSymbol>? _pendingSymbols;

    [JsonPropertyName("BitsMonitorSymbols")]
    public List<BitsMonitorSymbol> BitsSourceStorage
    {
        get => _pendingSymbols ?? BitsMonitorSymbols.ToList();
        // 反序列化时新工程的运行时尚未建立，只保留保存数据。
        set => _pendingSymbols = value ?? [];
    }

    internal void RestoreRuntimes(IObservableCache<MonitorSymbolRuntime, Guid> runtimes)
    {
        if (_pendingSymbols == null) return;

        BitsMonitorSymbols.Clear();
        foreach (var storage in _pendingSymbols)
        {
            var lookup = runtimes.Lookup(storage.Id);
            if (!lookup.HasValue) continue;

            var item = new BitsMonitorSymbol(lookup.Value)
            {
                IsExpanded = storage.IsExpanded,
            };
            BitsMonitorSymbols.Add(item);
        }
        _pendingSymbols = null;
    }
    [Reactive] private bool _isNameVisible = true;
    [Reactive] private bool _isAliasVisible = true;
    [Reactive] private bool _isValueVisible = true;
};
public partial class BitsMonitorViewModel : ReactiveObject, IDisposable
{
    private readonly CompositeDisposable _disposables = [];

    // 保存和恢复布局使用 Document Id
    public readonly string Id;
    public BitsMonitorLayout Layout { get; init; }
    [Reactive] private BitsMonitorLayout.BitsMonitorSymbol? _selectedBitsMonitorSymbol;
    private static readonly byte[] _buffer = new byte[64];

    public BitsMonitorViewModel(string id) : this(id, new BitsMonitorLayout()) { }
    public BitsMonitorViewModel(string id, BitsMonitorLayout layout)
    {
        Id = id;
        Layout = layout;
        Layout.RestoreRuntimes(SymbolRuntimeService.MonitorSymbolRuntimesSource);

        //源移除变量时移除此窗口的相应变量
        SymbolRuntimeService.MonitorSymbolRuntimesSource.Connect()
                    .OnItemRemoved(removed =>
                    {
                        var toRemove = Layout.BitsMonitorSymbols
                            .FirstOrDefault(x => x.Id == removed.Symbol.Id);

                        if (toRemove != null)
                        {
                            Layout.BitsMonitorSymbols.Remove(toRemove);
                            if (SelectedBitsMonitorSymbol == toRemove) SelectedBitsMonitorSymbol = null;
                        }
                    })
                    .Subscribe()
                    .DisposeWith(_disposables);

        SymbolRuntimeService.MonitorSymbolRuntimesSource.Connect()
                  .OnItemUpdated((current, _) =>
                  {
                      var oldSymbol = Layout.BitsMonitorSymbols.FirstOrDefault(x => x.Id == current.Symbol.Id);

                      if (oldSymbol != null)
                      {
                          var newSymbol = new BitsMonitorLayout.BitsMonitorSymbol(current)
                          {
                              IsExpanded = oldSymbol.IsExpanded,
                          };
                          Layout.BitsMonitorSymbols.Replace(oldSymbol, newSymbol);
                          if (SelectedBitsMonitorSymbol == oldSymbol)
                              SelectedBitsMonitorSymbol = newSymbol;
                      }
                  })
                  .Subscribe()
                  .DisposeWith(_disposables);

        Observable.Interval(TimeSpan.FromMilliseconds(200))
                    .WitnessOn(RxSchedulers.MainThreadScheduler)
                    .Subscribe(_ => RefreshAllBits())
                    .DisposeWith(_disposables);
    }
    public bool Contains(Guid symbolId)
    {
        return Layout.BitsMonitorSymbols.Any(x => x.Id == symbolId);
    }
    public void AddOrRemoveSymbol(Guid symbolId)
    {
        SymbolRuntimeService.MonitorSymbolRuntimesSource.Lookup(symbolId).IfHasValue(runtime =>
        {
            var exist = Layout.BitsMonitorSymbols.FirstOrDefault(s => s.Id == symbolId);
            // Remove
            if (exist != null)
            {
                Layout.BitsMonitorSymbols.Remove(exist);
            }
            // Add
            else
            {
                var newMonitorBits = new BitsMonitorLayout.BitsMonitorSymbol(runtime);
                Layout.BitsMonitorSymbols.Add(newMonitorBits);
            }

        });
    }
    private void RefreshAllBits()
    {
        foreach (var item in Layout.BitsMonitorSymbols)
        {
            item.RefreshBits(_buffer);
        }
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
    private void RemoveSelectedSymbol(BitsMonitorLayout.BitsMonitorSymbol symbol)
    {
        Layout.BitsMonitorSymbols.Remove(symbol);
    }

    [ReactiveCommand]
    void ClearSelectedSymbols()
    {
        Layout.BitsMonitorSymbols.Clear();
    }
    public void Dispose()
    {
        _disposables.Dispose();
    }
}
