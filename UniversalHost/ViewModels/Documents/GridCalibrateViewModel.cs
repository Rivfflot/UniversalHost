using Avalonia.Input.Platform;
using DynamicData;
using ReactiveUI;
using ReactiveUI.Binding;
using ReactiveUI.Primitives.Signals;
using ReactiveUI.SourceGenerators;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Threading.Tasks;
using UniversalHost.Models.Symbols;
using UniversalHost.Services;
using UniversalHost.Services.Communication;
using UniversalHost.Services.ProjectFiles;
using UniversalHost.FirmwareSymbols;
using UniversalHost.ViewModels.Windows;

namespace UniversalHost.ViewModels.Documents;

public record struct GridCalibrateLayoutSave(
    Guid[] DisplaySymbols,
    bool IsNameVisible,
    bool IsAliasVisible,
    bool IsValueVisible,
    bool IsUnitVisible);
public partial class GridCalibrateViewModel : ReactiveObject, IDisposable
{
    private readonly CompositeDisposable _disposables = [];

    private readonly SourceList<Guid> _keysSourceList = new();
    public ISourceList<Guid> KeysSource => _keysSourceList;
    public GridCalibrateLayoutSave Save => new(_keysSourceList.Items.ToArray(),
                     IsNameColumnVisible, IsAliasColumnVisible, IsValueColumnVisible, IsUnitColumnVisible);

    private readonly ReadOnlyObservableCollection<CalibrateSymbolRuntime> _displaySymbolRuntimes;
    // 绑定到 DataGrid 的数据源
    public ReadOnlyObservableCollection<CalibrateSymbolRuntime> DisplaySymbolRuntimes => _displaySymbolRuntimes;

    [Reactive] private CalibrateSymbolRuntime? _selectedSymbolRuntime; // DataGrid 选中的行
    [Reactive] private bool _isEditingValue;
    private readonly IObservable<bool> _canStep;
    [Reactive] private bool _isNameColumnVisible;
    [Reactive] private bool _isAliasColumnVisible;
    [Reactive] private bool _isValueColumnVisible;
    [Reactive] private bool _isUnitColumnVisible;

    // 保存和恢复布局使用 Document Id
    public readonly string Id;

    public GridCalibrateViewModel(string id) : this(id, new GridCalibrateLayoutSave([], true, true, true, true)) { }

    public GridCalibrateViewModel(string id, GridCalibrateLayoutSave save)
    {
        Id = id;
        _canStep = this.WhenAnyValue(x => x.IsEditingValue, editing => !editing);

        _isNameColumnVisible = save.IsNameVisible;
        _isAliasColumnVisible = save.IsAliasVisible;
        _isValueColumnVisible = save.IsValueVisible;
        _isUnitColumnVisible = save.IsUnitVisible;

        //只添加列表中有的变量
        _keysSourceList.AddRange(
             save.DisplaySymbols.Where(id =>
                 SymbolRuntimeService.CalibrateSymbolRuntimesSource.Lookup(id).HasValue));
        //源移除变量时移除此窗口的相应变量
        SymbolRuntimeService.CalibrateSymbolRuntimesSource.Connect()
                .OnItemRemoved(removedRuntime =>
                {
                    _keysSourceList.Remove(removedRuntime.Symbol.Id);
                    if (SelectedSymbolRuntime?.Symbol.Id == removedRuntime.Symbol.Id) SelectedSymbolRuntime = null;
                })
                .Subscribe()
                .DisposeWith(_disposables);

        _keysSourceList.Connect()
                .Transform(key =>
                    SymbolRuntimeService.CalibrateSymbolRuntimesSource
                        .Lookup(key)
                        .Value)
                .WitnessOn(RxSchedulers.MainThreadScheduler)
                .Bind(out _displaySymbolRuntimes)
                .Subscribe()
                .DisposeWith(_disposables);
    }
    public bool Contains(Guid id)
    {
        return KeysSource.Items.Contains(id);
    }
    public void AddOrRemoveSymbol(Guid symbolId)
    {
        if (KeysSource.Items.Contains(symbolId))
        {
            KeysSource.Remove(symbolId);
        }
        else
        {
            KeysSource.Add(symbolId);
        }
    }
    /// <summary>
    /// 在DataType改变时调用
    /// </summary>
    public void RefreshDisplay()
    {
        if (SelectedSymbolRuntime is { } selected)
        {
            var current = SymbolRuntimeService.CalibrateSymbolRuntimesSource.Lookup(selected.Symbol.Id);
            SelectedSymbolRuntime = current.HasValue ? current.Value : null;
        }
        _keysSourceList.Edit(list =>
        {
            var ids = list.ToArray();
            list.Clear();
            list.AddRange(ids);
        });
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
        if (_selectedSymbolRuntime == null) return;
        _keysSourceList.Remove(_selectedSymbolRuntime.Symbol.Id);
        _selectedSymbolRuntime = null;
    }
    [ReactiveCommand]
    void ClearSelectedSymbols()
    {
        _keysSourceList.Clear();
    }
    [ReactiveCommand]
    private async Task CopySymbolNameAsync(Avalonia.Controls.TopLevel topLevel)
    {
        if (topLevel?.Clipboard is { } clipboard && _selectedSymbolRuntime != null)
        {
            await clipboard.SetTextAsync(_selectedSymbolRuntime.Symbol.Name);
        }
    }
    [ReactiveCommand]
    private async Task CopySymbolValueAsync(Avalonia.Controls.TopLevel topLevel)
    {
        if (topLevel?.Clipboard is { } clipboard && _selectedSymbolRuntime != null)
        {
            await clipboard.SetTextAsync(_selectedSymbolRuntime.ValueString);
        }
    }
    [ReactiveCommand]
    private Task DownloadValues() => CalibrationDownload.RunAsync(DisplaySymbolRuntimes);
    [ReactiveCommand]
    private Task UploadValues() => CalibrationUpload.RunAsync(DisplaySymbolRuntimes);
    [ReactiveCommand]
    public Task DownloadSelectedSymbolValue() => DownloadSelectedAsync(null);

    [ReactiveCommand(CanExecute = nameof(_canStep))]
    private Task Step(CalibrationStep operation) =>
        IsEditingValue ? Task.CompletedTask : DownloadSelectedAsync(operation);

    private async Task DownloadSelectedAsync(CalibrationStep? step)
    {
        var runtime = SelectedSymbolRuntime;
        var client = XcpService.Client;
        if (runtime == null || runtime.IsBusy || client == null || !GlobalStatus.Instance.IsConnected) return;
        var symbol = runtime.Symbol;
        if (symbol.DataType == ScalarType.Unknown)
        {
            NotificationService.Show(Strings.CalibrationError, Strings.UnknownVariableWithAlias(symbol.Name, symbol.Alias), NotificationType.Warning);
            return;
        }
        try
        {
            string? candidate = null;
            if (step.HasValue && !runtime.TryCalculateStep(step.Value, out candidate, out var error))
            {
                NotificationService.Show(Strings.CalibrationError, error, NotificationType.Warning);
                return;
            }
            var download = client.DownloadSymbolAsync(runtime, candidate);
            // 预检失败或值未变化时同步返回，不触发按钮状态切换。
            if (!download.IsCompleted) runtime.IsBusy = true;
            var result = await download;
            if (result.Error != null)
            {
                NotificationService.Show(Strings.CalibrationError, result.Error, NotificationType.Warning);
            }
            else if (result.Written > 0)
            {
                NotificationService.Show(Strings.CalibrationComplete, Strings.VariableDownloaded(symbol.Name, symbol.Alias, runtime.ValueString), NotificationType.Success);
            }
            else
            {
                NotificationService.Show(Strings.CalibrationSkipped, Strings.VariableUnchanged(symbol.Name, symbol.Alias), NotificationType.Success);
            }
        }
        catch (Exception ex)
        {
            NotificationService.Show(Strings.CalibrationError, ex.Message, NotificationType.Error);
        }
        finally { if (runtime.IsBusy) runtime.IsBusy = false; }
    }
    [ReactiveCommand]
    private async Task UploadSelectedSymbolValue()
    {
        var runtime = SelectedSymbolRuntime;
        if (runtime == null || runtime.IsBusy || GlobalStatus.Instance.IsConnected == false)
        {
            return;
        }
        if (runtime.Symbol.DataType == ScalarType.Unknown)
        {
            NotificationService.Show(Strings.CalibrationUploadFailed, Strings.UnknownVariableWithAlias(runtime.Symbol.Name, runtime.Symbol.Alias), NotificationType.Warning);
            return;
        }
        try
        {
            await XcpService.Client!.UploadSymbol(runtime);
            NotificationService.Show(Strings.VariableUploaded, $"{runtime.Symbol.Name}({runtime.Symbol.Alias})", NotificationType.Success);
        }
        catch (Exception ex)
        {
            NotificationService.Show(Strings.CalibrationUploadFailed, ex.Message, NotificationType.Error);
        }
    }
    public void Dispose()
    {
        _keysSourceList.Dispose();
        _disposables.Dispose();
    }
}
