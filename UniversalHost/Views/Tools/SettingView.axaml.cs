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
using UniversalHost.Models.Symbols;
using UniversalHost.Services;
using UniversalHost.Services.Mcp;
using UniversalHost.ViewModels.Tools;


namespace UniversalHost.Views.Tools;

public partial class SettingView : UserControl
{
    private void MonitorChannelNumberCommitted(object? sender, EventArgs e)
    {
        if (sender is not MonitorChannelNumber { DataContext: MonitorSymbolInfo symbol } editor)
            return;

        if (editor.IsEffectivelyEnabled)
            SettingViewModel.EditMonitor(() =>
            {
                if (!ushort.TryParse(editor.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out ushort channelId))
                    throw new ArgumentException(Strings.InvalidChannelNumber);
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

            if (monitor)
            {
                var symbols = grid.SelectedItems.Cast<MonitorSymbolInfo>().ToArray();
                if (e.Key == Key.Space) vm.ToggleMonitorSymbols(symbols);
                else vm.RemoveMonitorSymbols(symbols);
            }
            else vm.RemoveCalibrateSymbols(grid.SelectedItems.Cast<CalibrateSymbolInfo>().ToArray());
        }, RoutingStrategies.Tunnel);
    }

    private static string McpConnectionNotes => Strings.McpGuide;

    private async void CopyMcpInfo(object? sender, RoutedEventArgs e) =>
        await CopyMcpTextAsync($"{McpConnectionNotes}\n\n{DesktopAccess.Instance.ConnectionInfo}", Strings.MCPSetupCopied);

    private async void CopyMcpJson(object? sender, RoutedEventArgs e) =>
        await CopyMcpTextAsync(DesktopAccess.Instance.ConnectionInfo, Strings.MCPJSONCopied);

    private async Task CopyMcpTextAsync(string text, string successTitle)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard ?? throw new InvalidOperationException(Strings.ClipboardUnavailable);
            await clipboard.SetTextAsync(text);
            NotificationService.Show(successTitle, "");
        }
        catch (Exception ex) { NotificationService.Show(Strings.ClipboardCopyFailed, ex.Message, NotificationType.Warning); }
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
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard ?? throw new InvalidOperationException(Strings.ClipboardUnavailableForThisWindow);
            await clipboard.SetTextAsync(text);
        }
        catch (Exception ex)
        {
            NotificationService.Show(Strings.ClipboardCopyFailed, ex.Message, NotificationType.Warning);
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
