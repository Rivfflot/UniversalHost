using Avalonia.Input.Platform;
using DynamicData;
using ReactiveUI;
using ReactiveUI.Primitives.Signals;
using ReactiveUI.SourceGenerators;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Threading.Tasks;
using UniversalHost.Models;
using UniversalHost.Services;
using UniversalHost.Services.Communication;
using UniversalHost.Services.ProjectFiles;
using UniversalHost.Symbols;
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

    private readonly ReadOnlyObservableCollection<SymbolRuntime> _displaySymbolRuntimes;
    // 绑定到 DataGrid 的数据源
    public ReadOnlyObservableCollection<SymbolRuntime> DisplaySymbolRuntimes => _displaySymbolRuntimes;

    [Reactive] private SymbolRuntime? _selectedSymbolRuntime; // DataGrid 选中的行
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
    private async Task DownloadValues()
    {
        var unknownItems = DisplaySymbolRuntimes.Where(item => item.Symbol.DataType == ScalarType.Unknown).ToList();

        if (unknownItems.Count > 0)
        {
            var errorDetails = string.Join(", ", unknownItems.Select(i => $"{i.Symbol.Name}({i.Symbol.Alias})"));
            NotificationService.Show(Strings.CalibrationError, Strings.UnknownVariableType(errorDetails), NotificationType.Warning);
            return;
        }
        try
        {
            int cnt = await XcpService.Client!.DownloadSymbols(DisplaySymbolRuntimes);
            NotificationService.Show(Strings.CalibrationComplete, Strings.DownloadSummary(cnt, DisplaySymbolRuntimes.Count - cnt), NotificationType.Success);
        }
        catch (Exception ex)
        {
            NotificationService.Show(Strings.CalibrationError, ex.Message, NotificationType.Error);
        }
    }
    [ReactiveCommand]
    private async Task UploadValues()
    {
        // 固定本次上传批次，等待设备响应期间允许增删标定列表。
        var symbols = DisplaySymbolRuntimes.ToArray();
        var unknownItems = symbols.Where(item => item.Symbol.DataType == ScalarType.Unknown).ToList();

        if (unknownItems.Count > 0)
        {
            var errorDetails = string.Join(", ", unknownItems.Select(i => $"{i.Symbol.Name}({i.Symbol.Alias})"));
            NotificationService.Show(Strings.CalibrationUploadFailed, Strings.UnknownVariableType(errorDetails), NotificationType.Warning);
            return;
        }
        try
        {
            foreach (var item in symbols)
            {
                await XcpService.Client!.UploadSymbol(item);
            }
            NotificationService.Show(Strings.VariablesUploaded, Strings.UploadedVariables(symbols.Length), NotificationType.Success);
        }
        catch (Exception ex)
        {
            NotificationService.Show(Strings.CalibrationUploadFailed, ex.Message, NotificationType.Error);
        }
    }
    [ReactiveCommand]
    public async Task DownloadSelectedSymbolValue()
    {
        if (SelectedSymbolRuntime == null || GlobalStatus.Instance.IsConnected == false)
        {
            return;
        }
        if (SelectedSymbolRuntime.Symbol.DataType == ScalarType.Unknown)
        {
            NotificationService.Show(Strings.CalibrationError, Strings.UnknownVariableWithAlias(SelectedSymbolRuntime.Symbol.Name, SelectedSymbolRuntime.Symbol.Alias), NotificationType.Warning);
            return;
        }
        try
        {
            if (await XcpService.Client!.DownloadSymbol(SelectedSymbolRuntime))
            {
                NotificationService.Show(Strings.CalibrationComplete, Strings.VariableDownloaded(SelectedSymbolRuntime.Symbol.Name, SelectedSymbolRuntime.Symbol.Alias, SelectedSymbolRuntime.ValueString), NotificationType.Success);
            }
            else
            {
                NotificationService.Show(Strings.CalibrationSkipped, Strings.VariableUnchanged(SelectedSymbolRuntime.Symbol.Name, SelectedSymbolRuntime.Symbol.Alias), NotificationType.Success);
            }
        }
        catch (Exception ex)
        {
            NotificationService.Show(Strings.CalibrationError, ex.Message, NotificationType.Error);
        }
    }
    [ReactiveCommand]
    private async Task UploadSelectedSymbolValue()
    {
        if (SelectedSymbolRuntime == null || GlobalStatus.Instance.IsConnected == false)
        {
            return;
        }
        if (SelectedSymbolRuntime.Symbol.DataType == ScalarType.Unknown)
        {
            NotificationService.Show(Strings.CalibrationUploadFailed, Strings.UnknownVariableWithAlias(SelectedSymbolRuntime.Symbol.Name, SelectedSymbolRuntime.Symbol.Alias), NotificationType.Warning);
            return;
        }
        try
        {
            await XcpService.Client!.UploadSymbol(SelectedSymbolRuntime);
            NotificationService.Show(Strings.VariableUploaded, $"{SelectedSymbolRuntime.Symbol.Name}({SelectedSymbolRuntime.Symbol.Alias})", NotificationType.Success);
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
