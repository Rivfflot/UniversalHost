using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using UniversalHost.Local;

namespace UniversalHost.Agent;

internal sealed partial class DesktopTools
{
    [McpServerTool(Name = "curve_compare"), Description("读取两处采样坐标的交点与差值。")]
    public Task<JsonElement> CurveCompare(CancellationToken ct, string window, Guid id, double first, double second) =>
        desktop.CallAsync(DesktopOperation.CurveCompare, new { window, id, first, second }, ct);

    [McpServerTool(Name = "curve_style"), Description("设置曲线可见性和共用 Y 轴。")]
    public Task<JsonElement> CurveStyle(CancellationToken ct, string window, Guid id, bool visible, bool sharedAxis) =>
        desktop.CallAsync(DesktopOperation.CurveStyle, new { window, id, visible, sharedAxis }, ct);

    [McpServerTool(Name = "window_select"), Description("选中表格、曲线、位监控或标定窗口已显示的变量。")]
    public Task<JsonElement> WindowSelect(CancellationToken ct, string window, Guid id) =>
        desktop.CallAsync(DesktopOperation.WindowSelect, new { window, id }, ct);

    [McpServerTool(Name = "command_display"), Description("选择指令窗口中的显示项及选中项。")]
    public Task<JsonElement> CommandDisplay(CancellationToken ct, string window, byte id, bool visible, bool selected = false) =>
        desktop.CallAsync(DesktopOperation.CommandDisplay, new { window, id, visible, selected }, ct);

    [McpServerTool(Name = "workspace_reset"), Description("重置当前工程窗口布局。")]
    public Task<JsonElement> WorkspaceReset(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.WorkspaceReset, new {  }, ct);

    [McpServerTool(Name = "variable_cleanup"), Description("清理重复变量（duplicates）、清空变量列表（all）或清除位别名（bit_aliases）。监控期间可清除位别名。")]
    public Task<JsonElement> VariableCleanup(CancellationToken ct, bool calibration, string action) =>
        desktop.CallAsync(DesktopOperation.VariableCleanup, new { calibration, action }, ct);

    [McpServerTool(Name = "monitor_capacity"), Description("应用指定通道的历史长度，省略通道编号时应用到通道 0。")]
    public Task<JsonElement> MonitorCapacity(CancellationToken ct, int samples, int channelId = 0) =>
        desktop.CallAsync(DesktopOperation.MonitorCapacity, new { samples, channelId }, ct);
}
