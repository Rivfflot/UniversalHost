using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using UniversalHost.Local;

namespace UniversalHost.Agent;

internal sealed partial class DesktopTools
{
    [McpServerTool(Name = "window_list"), Description("查询窗口和标签页的名称、ID 及激活状态。isTab 标记工作区标签页。工作区窗口返回所属标签页 ID（tab）、名称（tabTitle）、普通状态下的位置和大小（position，以 DIP 为单位）及当前状态（state）。")]
    public Task<JsonElement> WindowList(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.WindowList, new {  }, ct);

    [McpServerTool(Name = "window_create"), Description("创建 tab、grid、curve、bits、calibration、commands、iap 或 fault 窗口。创建窗口时可指定目标标签页。")]
    public Task<JsonElement> WindowCreate(CancellationToken ct, string kind,
        [Description("window_list 返回的工作区标签页 ID。省略时使用当前工作区。kind 为 tab 时省略。")] string? tab = null) =>
        desktop.CallAsync(DesktopOperation.WindowCreate, new { kind, tab }, ct);

    [McpServerTool(Name = "window_set_position"), Description("设置窗口左上角在所属标签页内的位置，保留原有大小。最小化或最大化的窗口会恢复为普通状态。")]
    public Task<JsonElement> WindowSetPosition(CancellationToken ct,
        [Description("window_list 返回的工作区窗口 ID。")] string window,
        [Description("相对标签页工作区左边缘的横坐标，单位为 DIP。")] double x,
        [Description("相对标签页工作区上边缘的纵坐标，单位为 DIP。")] double y) =>
        desktop.CallAsync(DesktopOperation.WindowSetPosition, new { window, x, y }, ct);

    [McpServerTool(Name = "window_set_size"), Description("设置工作区窗口的宽度和高度，保持左上角坐标。尺寸须符合窗口的大小限制。最小化或最大化的窗口会恢复为普通状态。")]
    public Task<JsonElement> WindowSetSize(CancellationToken ct,
        [Description("window_list 返回的工作区窗口 ID。")] string window,
        [Description("窗口宽度，单位为 DIP，须为有限正数。")] double width,
        [Description("窗口高度，单位为 DIP，须为有限正数。")] double height) =>
        desktop.CallAsync(DesktopOperation.WindowSetSize, new { window, width, height }, ct);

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
