using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using UniversalHost.Models;
using UniversalHost.Services;
using UniversalHost.ViewModels.Tools;


namespace UniversalHost.Views.Tools;

public partial class SettingView : UserControl
{
    private void MonitorChannelNumberCommitted(object? sender, EventArgs e)
    {
        if (sender is not MonitorChannelNumber { DataContext: UserSymbolInfo symbol } editor)
            return;

        if (editor.IsEffectivelyEnabled)
            SettingViewModel.EditMonitor(() =>
            {
                if (!ushort.TryParse(editor.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out ushort channelId))
                    throw new ArgumentException("请输入 0 至 65535 的整数通道编号。");
                if (channelId != symbol.ChannelId)
                    MonitoringConfiguration.Assign(symbol.Id, channelId);
            });

        editor.SetCurrentValue(NumericUpDown.ValueProperty, (decimal?)symbol.ChannelId);
        editor.SetCurrentValue(NumericUpDown.TextProperty, symbol.ChannelId.ToString(CultureInfo.CurrentCulture));
    }

    public static readonly IValueConverter IsHexAddress = new FuncValueConverter<string, bool>(
        value => value?.StartsWith("0x", StringComparison.Ordinal) == true);

    public SettingView()
    {
        InitializeComponent();
        UseRowShortcuts(MonitorSymbolsGrid);
        UseRowShortcuts(CalibrateSymbolsGrid);
        UseRowShortcuts(MonitorVariablesGrid);
        UseRowShortcuts(CalibrateVariablesGrid);
    }

    private void UseRowShortcuts(DataGrid grid)
    {
        var symbolTable = grid == MonitorSymbolsGrid || grid == CalibrateSymbolsGrid;
        var monitor = grid == MonitorVariablesGrid || grid == MonitorSymbolsGrid;
        bool CanHandle(Key key) => symbolTable
            ? key == Key.Enter
            : !grid.IsReadOnly && (key == Key.Delete || (monitor && key == Key.Space));

        Key? pending = null;
        grid.LostFocus += (_, _) => pending = null;
        grid.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Source != grid || e.KeyModifiers != KeyModifiers.None ||
                !CanHandle(e.Key) || grid.SelectedItems.Count == 0) return;

            pending = e.Key;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);

        // 松键时执行一次，避免长按重复操作。
        grid.AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key != pending) return;
            pending = null;
            if (e.Source != grid || !CanHandle(e.Key) || grid.SelectedItems.Count == 0 ||
                DataContext is not SettingViewModel vm) return;

            e.Handled = true;
            if (symbolTable)
            {
                if (monitor && !vm.GlobalStatusInstance.CanEditMonitorSymbol) return;
                foreach (SymbolTableEntry row in grid.SelectedItems)
                    if (row.CanAdd) vm.AddSymbol(row, calibrate: !monitor);
                return;
            }

            var symbols = grid.SelectedItems.Cast<UserSymbolInfo>().ToArray();
            if (e.Key == Key.Space) vm.ToggleMonitorSymbols(symbols);
            else if (monitor) vm.RemoveMonitorSymbols(symbols);
            else vm.RemoveCalibrateSymbols(symbols);
        }, RoutingStrategies.Tunnel);
    }

    private const string McpConnectionNotes = """
        接入已打开的 UniversalHost

        1. 在上位机的“设置 > MCP”中勾选“启用 MCP 接入”。在支持本地 stdio 的 MCP 客户端中添加下方配置。若客户端分栏填写，服务名填 UniversalHost，传输方式选 stdio，程序路径和启动参数分别填写 command 和 args 的值。
        2. 让客户端在上位机所在的电脑上，以同一个系统账号启动 Agent。Windows 上两者还需使用相同的运行权限，通常都以普通用户运行。
        3. 如果 Agent 无法启动、找不到实例或连接超时，先核对程序路径和上位机的 MCP 状态。客户端的沙箱也可能阻止启动 Agent、读取当前用户的实例登记目录（Windows 上为 %LOCALAPPDATA%\UniversalHost\mcp-instances），或访问本地连接（Windows 命名管道，Linux/macOS 本地套接字）。请在客户端为此 MCP 服务放行所需资源，或经授权用客户端支持的方式在本机沙箱外运行此服务，然后重启该服务。仅支持远程 MCP 的客户端需改用支持本地 stdio 的客户端。
        4. 能列出工具时，可调用 discover_instances 检查是否发现桌面，再调用 desktop_status 验证接入。若有多个实例，先用 inspect_instance 核对工程路径，再用 select_instance 选择目标。

        客户端 JSON 配置
        """;

    private async void CopyMcpInfo(object? sender, RoutedEventArgs e) =>
        await CopyMcpTextAsync($"{McpConnectionNotes}\n\n{DesktopAccess.Instance.ConnectionInfo}", "已复制 MCP 接入信息");

    private async void CopyMcpJson(object? sender, RoutedEventArgs e) =>
        await CopyMcpTextAsync(DesktopAccess.Instance.ConnectionInfo, "已复制 MCP JSON 配置");

    private async Task CopyMcpTextAsync(string text, string successTitle)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard ?? throw new InvalidOperationException("剪贴板不可用");
            await clipboard.SetTextAsync(text);
            NotificationService.Show(successTitle, "");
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

    private void SymbolFileMenuItemCopyPathClick(object? sender, RoutedEventArgs e)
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

    private async void SymbolFileMenuItemUpdatePathClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window window && DataContext is SettingViewModel vm && sender is MenuItem { DataContext: string path })
            await vm.UpdateSymbolFilePathAsync(window, path);
    }
}
