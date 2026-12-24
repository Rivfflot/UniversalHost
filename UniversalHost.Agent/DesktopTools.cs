using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using UniversalHost.Local;

namespace UniversalHost.Agent;

internal sealed partial class DesktopTools(DesktopConnection desktop)
{
    [McpServerTool(Name = "discover_instances"), Description("List IDs of reachable desktop instances with local access enabled for the current OS user.")]
    public static Task<string[]> Discover(CancellationToken ct) => DesktopConnection.DiscoverAsync(ct);

    [McpServerTool(Name = "inspect_instance"), Description("Read the project path and process information without changing the selected instance.")]
    public static Task<JsonElement> Inspect(
        [Description("Instance ID from discover_instances.")] string instance,
        CancellationToken ct) => DesktopConnection.InspectAsync(instance, ct);

    [McpServerTool(Name = "select_instance"), Description("Connect this MCP session to a desktop instance for subsequent calls. A sole instance is selected automatically on first use.")]
    public Task<JsonElement> Select(
        [Description("Instance ID from discover_instances or a select_instance response.")] string instance,
        CancellationToken ct) => desktop.SelectAsync(instance, ct);

    [McpServerTool(Name = "desktop_status"), Description("Check the target instance, open project path, device connection, monitoring and firmware upgrade state.")]
    public Task<JsonElement> DesktopStatus(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.DesktopStatus, new {  }, ct);

    [McpServerTool(Name = "symbol_search"), Description("Search firmware symbols and members. Use an addable row's source, root, address and path together in variable_add.")]
    public Task<JsonElement> SymbolSearch(
        CancellationToken ct,
        [Description("Case-insensitive substring of symbol name or source file name. Use an empty string for all.")] string query,
        [Description("Matching rows to skip, starting at zero.")] int offset = 0,
        [Description("Page size, clamped to 1-200.")] int limit = 50) =>
        desktop.CallAsync(DesktopOperation.SymbolSearch, new { query, offset, limit }, ct);

    [McpServerTool(Name = "variable_add"), Description("Add a variable from one symbol_search row and return its ID. New monitoring variables start enabled on channel 0.")]
    public Task<JsonElement> VariableAdd(
        CancellationToken ct,
        [Description("Exact source key.")] string source,
        [Description("Root symbol name.")] string root,
        [Description("Numeric root address, even for a member.")] uint address,
        [Description("Exact member path, empty for the root.")] string path,
        [Description("True for calibration, false for monitoring.")] bool calibration = false) =>
        desktop.CallAsync(DesktopOperation.VariableAdd, new { source, root, address, path, calibration }, ct);

    [McpServerTool(Name = "variable_list"), Description("List configured variables with IDs, types, addresses, limits, bit aliases and monitoring assignments.")]
    public Task<JsonElement> VariableList(
        CancellationToken ct,
        [Description("True for calibration, false for monitoring.")] bool calibration = false,
        [Description("Existing monitoring channel ID. Omit for calibration or all channels.")] int? channelId = null,
        [Description("Case-insensitive search text such as a name, address or source file.")] string? query = null) =>
        desktop.CallAsync(DesktopOperation.VariableList, new { calibration, channelId, query }, ct);

    [McpServerTool(Name = "monitor_channel_list"), Description("List channels, history lengths, enabled variable counts and payload and frame sizes in bytes. Serial frame sizes are upper bounds.")]
    public Task<JsonElement> MonitorChannelList(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.MonitorChannelList, new { }, ct);

    [McpServerTool(Name = "monitor_channel_add"), Description("Create a monitoring channel while acquisition is stopped. Match its ID to a firmware event.")]
    public Task<JsonElement> MonitorChannelAdd(
        CancellationToken ct,
        [Description("Unused firmware event ID, 0-65535. Channel 0 already exists.")] int channelId,
        [Description("Channel display name.")] string? alias = null,
        [Description("Channel description.")] string? description = null,
        [Description("History length in samples, 1-1000000. Defaults to 100000.")] int? samples = null) =>
        desktop.CallAsync(DesktopOperation.MonitorChannelAdd, new { channelId, alias, description, samples }, ct);

    [McpServerTool(Name = "monitor_channel_update"), Description("Update a channel while acquisition is stopped. Omitted fields keep their values.")]
    public Task<JsonElement> MonitorChannelUpdate(
        CancellationToken ct,
        [Description("Channel ID from monitor_channel_list.")] int channelId,
        [Description("New display name.")] string? alias = null,
        [Description("New channel description.")] string? description = null,
        [Description("History length in samples, 1-1000000.")] int? samples = null) =>
        desktop.CallAsync(DesktopOperation.MonitorChannelUpdate, new { channelId, alias, description, samples }, ct);

    [McpServerTool(Name = "monitor_channel_delete"), Description("Delete a channel while acquisition is stopped. Moves its variables to channel 0, disables their collection and returns their IDs.")]
    public Task<JsonElement> MonitorChannelDelete(
        CancellationToken ct,
        [Description("Existing nonzero channel ID.")] int channelId) =>
        desktop.CallAsync(DesktopOperation.MonitorChannelDelete, new { channelId }, ct);

    [McpServerTool(Name = "monitor_variable_assign"), Description("Move a monitoring variable to another channel while stopped, preserving its ID and collection flag.")]
    public Task<JsonElement> MonitorVariableAssign(
        CancellationToken ct,
        [Description("Monitoring variable UUID from variable_list.")] Guid id,
        [Description("Destination ID from monitor_channel_list.")] int channelId) =>
        desktop.CallAsync(DesktopOperation.MonitorVariableAssign, new { id, channelId }, ct);

    [McpServerTool(Name = "monitor_collect"), Description("Enable or disable collection for one variable while stopped. Use monitor_start to begin acquisition.")]
    public Task<JsonElement> MonitorCollect(
        CancellationToken ct,
        [Description("Monitoring variable UUID from variable_list.")] Guid id,
        [Description("True to include the variable in acquisition.")] bool enabled) =>
        desktop.CallAsync(DesktopOperation.MonitorCollect, new { id, enabled }, ct);

    [McpServerTool(Name = "curve_list"), Description("List curve windows and the variable IDs and channel IDs assigned to each.")]
    public Task<JsonElement> CurveList(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.CurveList, new {  }, ct);

    [McpServerTool(Name = "curve_create"), Description("Create a curve window and return its ID for curve_display.")]
    public Task<JsonElement> CurveCreate(
        CancellationToken ct,
        [Description("Workspace tab ID from window_list. Defaults to the current workspace.")] string? tab = null) =>
        desktop.CallAsync(DesktopOperation.CurveCreate, new { tab }, ct);

    [McpServerTool(Name = "curve_display"), Description("Add or remove a monitoring variable in a curve window. Use curve_style to hide a trace while keeping it assigned.")]
    public Task<JsonElement> CurveDisplay(
        CancellationToken ct,
        [Description("Curve window ID from curve_list or curve_create.")] string window,
        [Description("Monitoring variable UUID from variable_list.")] Guid id,
        [Description("True to add, false to remove.")] bool visible) =>
        desktop.CallAsync(DesktopOperation.CurveDisplay, new { window, id, visible }, ct);

    [McpServerTool(Name = "monitor_start"), Description("Start acquisition on all enabled channels together after device_connect. Use monitor_collect to configure variables first.")]
    public Task<JsonElement> MonitorStart(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.MonitorStart, new {  }, ct);

    [McpServerTool(Name = "monitor_stop"), Description("Stop acquisition across all channels and process received samples before export.")]
    public Task<JsonElement> MonitorStop(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.MonitorStop, new {  }, ct);

    [McpServerTool(Name = "monitor_samples"), Description("Read the latest buffered samples for a monitoring variable in chronological order. Returns its channel, count and formatted values.")]
    public Task<JsonElement> MonitorSamples(
        CancellationToken ct,
        [Description("Monitoring variable UUID from variable_list.")] Guid id,
        [Description("Maximum number of samples, clamped to 1-2048.")] int limit = 100) =>
        desktop.CallAsync(DesktopOperation.MonitorSamples, new { id, limit }, ct);

    [McpServerTool(Name = "monitor_export"), Description("Export recorded data to CSV by channel after monitor_stop. Check both saved files and failed channels.")]
    public Task<JsonElement> MonitorExport(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.MonitorExport, new {  }, ct);

    [McpServerTool(Name = "device_connect"), Description("Connect to the device over XCP using the current project's communication settings.")]
    public Task<JsonElement> DeviceConnect(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.DeviceConnect, new {  }, ct);

    [McpServerTool(Name = "device_disconnect"), Description("Disconnect the current XCP device session.")]
    public Task<JsonElement> DeviceDisconnect(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.DeviceDisconnect, new {  }, ct);
}
