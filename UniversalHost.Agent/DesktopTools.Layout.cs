using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using UniversalHost.Local;

namespace UniversalHost.Agent;

internal sealed partial class DesktopTools
{
    [McpServerTool(Name = "window_list"), Description("List windows and tabs with IDs, titles and activation state. isTab identifies tabs. Workspace windows include tab, tabTitle, normal bounds in device-independent pixels (DIP) and current state.")]
    public Task<JsonElement> WindowList(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.WindowList, new {  }, ct);

    [McpServerTool(Name = "window_create"), Description("Create a tab or window and return its ID. For iap and fault, show the existing tool if available.")]
    public Task<JsonElement> WindowCreate(
        CancellationToken ct,
        [Description("One of tab, grid, curve, bits, calibration, commands, iap or fault.")] string kind,
        [Description("Target tab ID from window_list. Defaults to the current workspace. Omit for kind tab.")] string? tab = null) =>
        desktop.CallAsync(DesktopOperation.WindowCreate, new { kind, tab }, ct);

    [McpServerTool(Name = "window_set_position"), Description("Move a workspace window within its tab, preserving its size and restoring it to normal state.")]
    public Task<JsonElement> WindowSetPosition(
        CancellationToken ct,
        [Description("Workspace window ID from window_list.")] string window,
        [Description("Finite horizontal offset from the tab's left edge in DIP.")] double x,
        [Description("Finite vertical offset from the tab's top edge in DIP.")] double y) =>
        desktop.CallAsync(DesktopOperation.WindowSetPosition, new { window, x, y }, ct);

    [McpServerTool(Name = "window_set_size"), Description("Resize a workspace window within its size limits, preserving the top-left corner and restoring normal state.")]
    public Task<JsonElement> WindowSetSize(
        CancellationToken ct,
        [Description("Workspace window ID from window_list.")] string window,
        [Description("Positive finite width in DIP.")] double width,
        [Description("Positive finite height in DIP.")] double height) =>
        desktop.CallAsync(DesktopOperation.WindowSetSize, new { window, width, height }, ct);

    [McpServerTool(Name = "window_activate"), Description("Activate an existing window or workspace tab.")]
    public Task<JsonElement> WindowActivate(
        CancellationToken ct,
        [Description("Window or tab ID from window_list.")] string window) =>
        desktop.CallAsync(DesktopOperation.WindowActivate, new { window }, ct);

    [McpServerTool(Name = "window_rename"), Description("Rename a window or tab with an editable title.")]
    public Task<JsonElement> WindowRename(
        CancellationToken ct,
        [Description("Window or tab ID from window_list.")] string window,
        [Description("New nonblank title.")] string title) =>
        desktop.CallAsync(DesktopOperation.WindowRename, new { window, title }, ct);

    [McpServerTool(Name = "window_close"), Description("Close a window or tab if it supports closing.")]
    public Task<JsonElement> WindowClose(
        CancellationToken ct,
        [Description("Window or tab ID from window_list.")] string window) =>
        desktop.CallAsync(DesktopOperation.WindowClose, new { window }, ct);

    [McpServerTool(Name = "window_display"), Description("Add or remove a variable in a grid, bits, curve or calibration window. This does not change collection settings.")]
    public Task<JsonElement> WindowDisplay(
        CancellationToken ct,
        [Description("Window ID from window_list.")] string window,
        [Description("Variable UUID from variable_list. Use calibration variables only for calibration windows.")] Guid id,
        [Description("True to add, false to remove.")] bool visible) =>
        desktop.CallAsync(DesktopOperation.WindowDisplay, new { window, id, visible }, ct);

    [McpServerTool(Name = "curve_select"), Description("Select a curve already assigned to a curve window.")]
    public Task<JsonElement> CurveSelect(
        CancellationToken ct,
        [Description("Curve window ID from curve_list.")] string window,
        [Description("Variable UUID assigned to this curve window.")] Guid id) =>
        desktop.CallAsync(DesktopOperation.CurveSelect, new { window, id }, ct);

    [McpServerTool(Name = "curve_x_axis_range"), Description("Read or change one channel's X-axis range in a curve window. Returns effective bounds and automatic mode.")]
    public Task<JsonElement> CurveXAxisRange(
        CancellationToken ct,
        [Description("Curve window ID from curve_list.")] string window,
        [Description("Monitoring channel ID from monitor_channel_list.")] int channelId,
        [Description("get reads the range, set applies both bounds, auto restores the full channel range.")] string action = "get",
        [Description("Finite lower sample coordinate required for set.")] double? minimum = null,
        [Description("Finite upper sample coordinate greater than minimum, required for set.")] double? maximum = null) =>
        desktop.CallAsync(DesktopOperation.CurveXAxisRange, new { window, channelId, action, minimum, maximum }, ct);

    [McpServerTool(Name = "curve_auto_scale"), Description("Turn automatic Y-axis scaling on or off for a curve window.")]
    public Task<JsonElement> CurveAutoScale(
        CancellationToken ct,
        [Description("Curve window ID from curve_list.")] string window,
        [Description("True to enable automatic Y-axis scaling.")] bool enabled) =>
        desktop.CallAsync(DesktopOperation.CurveAutoScale, new { window, enabled }, ct);
}
