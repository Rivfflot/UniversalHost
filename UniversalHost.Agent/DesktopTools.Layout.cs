using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using UniversalHost.Local;

namespace UniversalHost.Agent;

internal sealed partial class DesktopTools
{
    [McpServerTool(Name = "window_list"), Description("查询窗口和标签页名称、ID 及激活状态。")]
    public Task<JsonElement> WindowList(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.WindowList, new {  }, ct);

    [McpServerTool(Name = "window_create"), Description("创建 tab、grid、curve、bits、calibration、commands、iap 或 fault 窗口。")]
    public Task<JsonElement> WindowCreate(CancellationToken ct, string kind) =>
        desktop.CallAsync(DesktopOperation.WindowCreate, new { kind }, ct);

    [McpServerTool(Name = "window_activate"), Description("激活指定窗口。")]
    public Task<JsonElement> WindowActivate(CancellationToken ct, string window) =>
        desktop.CallAsync(DesktopOperation.WindowActivate, new { window }, ct);

    [McpServerTool(Name = "window_rename"), Description("重命名窗口。")]
    public Task<JsonElement> WindowRename(CancellationToken ct, string window, string title) =>
        desktop.CallAsync(DesktopOperation.WindowRename, new { window, title }, ct);

    [McpServerTool(Name = "window_close"), Description("关闭窗口。")]
    public Task<JsonElement> WindowClose(CancellationToken ct, string window) =>
        desktop.CallAsync(DesktopOperation.WindowClose, new { window }, ct);

    [McpServerTool(Name = "window_display"), Description("设置表格、位监控、曲线或标定窗口显示变量。")]
    public Task<JsonElement> WindowDisplay(CancellationToken ct, string window, Guid id, bool visible) =>
        desktop.CallAsync(DesktopOperation.WindowDisplay, new { window, id, visible }, ct);

    [McpServerTool(Name = "curve_select"), Description("选中曲线。")]
    public Task<JsonElement> CurveSelect(CancellationToken ct, string window, Guid id) =>
        desktop.CallAsync(DesktopOperation.CurveSelect, new { window, id }, ct);

    [McpServerTool(Name = "curve_x_axis_range"), Description("按通道查询（get）、设置（set）或恢复自动横轴范围（auto）。")]
    public Task<JsonElement> CurveXAxisRange(CancellationToken ct, string window, int channelId,
        string action = "get", double? minimum = null, double? maximum = null) =>
        desktop.CallAsync(DesktopOperation.CurveXAxisRange, new { window, channelId, action, minimum, maximum }, ct);

    [McpServerTool(Name = "curve_auto_scale"), Description("设置曲线 Y 轴自动适应。")]
    public Task<JsonElement> CurveAutoScale(CancellationToken ct, string window, bool enabled) =>
        desktop.CallAsync(DesktopOperation.CurveAutoScale, new { window, enabled }, ct);
}
