using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using DynamicData;
using System.Linq;
using System.Reactive.Linq;
using UniversalHost.Models.Symbols;
using UniversalHost.ViewModels.Documents;

namespace UniversalHost.Views.Documents;

public partial class GridMonitorView : UserControl
{
    private DataGridRow? _currentHoveredRow;
    private static readonly DataFormat<MonitorSymbolRuntime> RowFormat =
    DataFormat<MonitorSymbolRuntime>.CreateInProcessFormat<MonitorSymbolRuntime>("SymbolRuntimeRow");
    private readonly DataGridColumn _nameColumn, _aliasColumn;

    public GridMonitorView()
    {
        InitializeComponent();
        _nameColumn = Grid.Columns[0];
        _aliasColumn = Grid.Columns[1];
        Grid.AddHandler(PointerPressedEvent, Grid_PointerPressed, handledEventsToo: true);
        Grid.AddHandler(DragDrop.DragOverEvent, DataGrid_DragOver);
        Grid.AddHandler(DragDrop.DragLeaveEvent, DataGrid_DragLeave);
    }

    private void DataGrid_DragOver(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(RowFormat)) return;
        // 获取鼠标当前悬停的行控件
        if (sender is not DataGrid grid)
        {
            return;
        }
        var point = e.GetPosition(grid);
        var hit = grid?.InputHitTest(point) as Control;
        var row = hit?.FindAncestorOfType<DataGridRow>();
        // 如果滑到了新的一行上
        if (row != _currentHoveredRow)
        {
            // 抹除旧行上的视觉效果伪类
            if (_currentHoveredRow != null)
            {
                _currentHoveredRow.Classes.Remove("drag-hover");
            }
            // 为新行注入视觉效果伪类
            _currentHoveredRow = row;
            if (_currentHoveredRow != null)
            {
                _currentHoveredRow.Classes.Add("drag-hover");
            }
        }
    }

    private void DataGrid_DragLeave(object? sender, DragEventArgs e)
    {
        // 离开 DataGrid 区域时，清除视觉效果标记
        if (_currentHoveredRow != null)
        {
            _currentHoveredRow.Classes.Remove("drag-hover");
            _currentHoveredRow = null;
        }
    }

    private async void Grid_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Properties.IsRightButtonPressed)
        {
            base.OnPointerPressed(e);
        }
        else
        {
            if (sender is not DataGrid grid) return;

            // 获取当前鼠标点击处的物理坐标
            var point = e.GetPosition(grid);

            // 利用 InputHitTest 拿到点击到的具体前端可视控件（如 TextBlock）
            var hit = grid.InputHitTest(point) as Control;
            if (hit == null) return;

            // 从 hit 控件向上寻找它所属的 DataGridCell
            var cell = hit as DataGridCell ?? hit.FindAncestorOfType<DataGridCell>();
            if (cell == null) return;

            // 找到该单元格所处的单元格横向容器（DataGridCellsPresenter）
            var presenter = cell.FindAncestorOfType<Avalonia.Controls.Primitives.DataGridCellsPresenter>();
            if (presenter == null) return;

            // 计算当前单元格是当前行的第几列 (0, 1, 2, 3...)
            int columnIndex = presenter.Children.IndexOf(cell);

            // 安全边界拦截
            if (columnIndex < 0 || columnIndex >= grid.Columns.Count) return;

            var column = grid.Columns[columnIndex];
            if (column != _nameColumn && column != _aliasColumn)
            {
                return;
            }

            // 验证通过，寻找当前行的 DataContext
            var row = hit.FindAncestorOfType<DataGridRow>();
            if (row?.DataContext is not MonitorSymbolRuntime item)
                return;

            var transfer = new DataTransfer();
            transfer.Add(DataTransferItem.Create(RowFormat, item));

            await DragDrop.DoDragDropAsync(e, transfer, DragDropEffects.Move);
        }
    }

    private void Grid_DragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(RowFormat)
            ? DragDropEffects.Move
            : DragDropEffects.None;
    }

    private void Grid_Drop(object? sender, DragEventArgs e)
    {
        if (_currentHoveredRow != null)
        {
            _currentHoveredRow.Classes.Remove("drag-hover");
            _currentHoveredRow = null;
        }

        if (e.DataTransfer.TryGetValue(RowFormat) is not MonitorSymbolRuntime dragged) return;

        if (DataContext is not GridMonitorViewModel vm) return;

        var target = GetRowUnderPointer(e, sender as DataGrid);
        if (target == null) return;

        var keys = vm.KeysSource.Items;

        int oldIndex = keys.IndexOf(dragged.Symbol.Id);
        int newIndex = keys.IndexOf(target.Symbol.Id);

        if (oldIndex < 0 || newIndex < 0 || oldIndex == newIndex)
            return;

        vm.KeysSource.Edit(innerList =>
        {
            innerList.Move(oldIndex, newIndex);
            var temp = innerList.ToArray();
            innerList.Clear();
            innerList.AddRange(temp);
        });

        vm.SelectedSymbolRuntime = dragged;
    }


    private MonitorSymbolRuntime? GetRowUnderPointer(DragEventArgs e, DataGrid? grid)
    {
        if (grid == null)
            return null;

        var point = e.GetPosition(grid);

        var hit = grid.InputHitTest(point) as Control;
        if (hit == null)
            return null;

        var row = hit.FindAncestorOfType<DataGridRow>();
        return row?.DataContext as MonitorSymbolRuntime;
    }
}
