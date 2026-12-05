using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System;
using UniversalHost.Models;
using UniversalHost.Services;
using UniversalHost.ViewModels.Tools;


namespace UniversalHost.Views.Tools;

public partial class SettingView : UserControl
{
    public static readonly IValueConverter IsHexAddress = new FuncValueConverter<string, bool>(
        value => value?.StartsWith("0x", StringComparison.Ordinal) == true);

    public SettingView()
    {

        InitializeComponent();
    }

    private async void CopyMcpInfo(object? sender, RoutedEventArgs e)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard ?? throw new InvalidOperationException("剪贴板不可用");
            await clipboard.SetTextAsync(DesktopAccess.Instance.ConnectionInfo);
            NotificationService.Show("已复制 MCP 接入信息", "");
        }
        catch (Exception ex) { NotificationService.Show("复制失败", ex.Message, NotificationType.Warning); }
    }

    private void ShowSymbolCopyMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Source is not Avalonia.Visual source ||
            source.FindAncestorOfType<DataGridRow>(includeSelf: true) is not { } row)
            return;

        var menuKey = row.DataContext switch
        {
            SymbolTableEntry => "SymbolTableCopyMenu",
            UserSymbolInfo => "UserSymbolCopyMenu",
            _ => null
        };
        if (menuKey is null || Resources[menuKey] is not ContextMenu menu) return;

        menu.DataContext = row.DataContext;
        menu.Placement = e.TryGetPosition(row, out _) ? PlacementMode.Pointer : PlacementMode.Bottom;
        menu.Open(row);
        e.Handled = true;
    }

    private async void CopySymbolTextClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { CommandParameter: string text } || string.IsNullOrEmpty(text)) return;

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard ?? throw new InvalidOperationException("当前窗口无法访问剪贴板。");
            await clipboard.SetTextAsync(text);
        }
        catch (Exception ex)
        {
            NotificationService.Show("复制失败", ex.Message, NotificationType.Warning);
        }
    }

    private void SymbolFileMenuItemCopyPathClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window window && DataContext is SettingViewModel vm)
        {
            var path = (sender as MenuItem)?.DataContext as string;
            if (path != null)
            {
                vm.CopySymbolFilePathCommand.Execute((window, path)).Subscribe();
            }
        }
    }

    private async void SymbolFileMenuItemUpdatePathClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window window && DataContext is SettingViewModel vm && sender is MenuItem { DataContext: string path })
            await vm.UpdateSymbolFilePathAsync(window, path);
    }
}
