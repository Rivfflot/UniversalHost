using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using UniversalHost.Local;

namespace UniversalHost.Agent;

internal sealed partial class DesktopTools
{
    [McpServerTool(Name = "curve_compare"), Description("Measure a curve at two sample coordinates. Returns channel ID, y1, y2 and second-minus-first deltas. Both points need valid samples.")]
    public Task<JsonElement> CurveCompare(
        CancellationToken ct,
        [Description("Curve window ID from curve_list.")] string window,
        [Description("Variable UUID assigned to this curve window.")] Guid id,
        [Description("First X coordinate in samples.")] double first,
        [Description("Second X coordinate in samples.")] double second) =>
        desktop.CallAsync(DesktopOperation.CurveCompare, new { window, id, first, second }, ct);

    [McpServerTool(Name = "curve_style"), Description("Change one trace's visibility and the shared Y-axis setting for the entire window.")]
    public Task<JsonElement> CurveStyle(
        CancellationToken ct,
        [Description("Curve window ID from curve_list.")] string window,
        [Description("Variable UUID assigned to this curve window.")] Guid id,
        [Description("True to show the trace, false to hide it without removing it.")] bool visible,
        [Description("True to share the Y axis across curves in this window.")] bool sharedAxis) =>
        desktop.CallAsync(DesktopOperation.CurveStyle, new { window, id, visible, sharedAxis }, ct);

    [McpServerTool(Name = "window_select"), Description("Select a variable already displayed in a grid, bits, curve or calibration window. Use window_display to add it first if needed.")]
    public Task<JsonElement> WindowSelect(
        CancellationToken ct,
        [Description("Window ID from window_list.")] string window,
        [Description("UUID of a variable displayed in this window.")] Guid id) =>
        desktop.CallAsync(DesktopOperation.WindowSelect, new { window, id }, ct);

    [McpServerTool(Name = "command_display"), Description("Add or remove a command in a commands window and optionally select it. This does not execute the command.")]
    public Task<JsonElement> CommandDisplay(
        CancellationToken ct,
        [Description("Commands window ID from window_list.")] string window,
        [Description("Numeric command ID from user_commands.")] byte id,
        [Description("True to add, false to remove.")] bool visible,
        [Description("True to select the command if visible.")] bool selected = false) =>
        desktop.CallAsync(DesktopOperation.CommandDisplay, new { window, id, visible, selected }, ct);

    [McpServerTool(Name = "workspace_reset"), Description("Reset the current project's workspace layout.")]
    public Task<JsonElement> WorkspaceReset(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.WorkspaceReset, new {  }, ct);

    [McpServerTool(Name = "variable_cleanup"), Description("Bulk edit one variable list. Stop acquisition for duplicates or all. Bit aliases can be cleared during acquisition.")]
    public Task<JsonElement> VariableCleanup(
        CancellationToken ct,
        [Description("True for calibration, false for monitoring.")] bool calibration,
        [Description("duplicates removes duplicate variables, all deletes every variable in the list, bit_aliases clears all bit labels.")] string action) =>
        desktop.CallAsync(DesktopOperation.VariableCleanup, new { calibration, action }, ct);

    [McpServerTool(Name = "monitor_capacity"), Description("Set the history length of one monitoring channel while acquisition is stopped.")]
    public Task<JsonElement> MonitorCapacity(
        CancellationToken ct,
        [Description("History length in samples, 1-1000000.")] int samples,
        [Description("Existing channel ID. Defaults to 0.")] int channelId = 0) =>
        desktop.CallAsync(DesktopOperation.MonitorCapacity, new { samples, channelId }, ct);
}
