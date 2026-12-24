using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using UniversalHost.Local;

namespace UniversalHost.Agent;

internal sealed partial class DesktopTools
{
    [McpServerTool(Name = "calibration_preview"), Description("Validate a batch on a connected device without writing. Review old and proposed values and pass the preview ID to calibration_commit.")]
    public Task<JsonElement> CalibrationPreview(
        CancellationToken ct,
        [Description("Nonempty map of calibration UUIDs from variable_list to proposed values encoded as strings.")] Dictionary<Guid,string> values) =>
        desktop.CallAsync(DesktopOperation.CalibrationPreview, new { values }, ct);

    [McpServerTool(Name = "calibration_commit"), Description("Write a previewed batch to the connected device with calibration write permission. Preview again if the target, limits or values changed. For partial writes, check confirmed, uncertain and notExecuted and verify with calibration_read.")]
    public Task<JsonElement> CalibrationCommit(
        CancellationToken ct,
        [Description("Single-use preview UUID returned by calibration_preview.")] Guid preview) =>
        desktop.CallAsync(DesktopOperation.CalibrationCommit, new { preview }, ct);

    [McpServerTool(Name = "calibration_limits"), Description("Set both project limits for a calibration variable. Requires permission to edit limits.")]
    public Task<JsonElement> CalibrationLimits(
        CancellationToken ct,
        [Description("Calibration variable UUID from variable_list.")] Guid id,
        [Description("Finite lower bound, at most the upper bound.")] double minimum,
        [Description("Finite upper bound, at least the lower bound.")] double maximum) =>
        desktop.CallAsync(DesktopOperation.CalibrationLimits, new { id, minimum, maximum }, ct);

    [McpServerTool(Name = "calibration_read"), Description("Read values from the connected device into calibration variables and return them by ID. Use to verify writes.")]
    public Task<JsonElement> CalibrationRead(
        CancellationToken ct,
        [Description("Calibration variable UUIDs from variable_list.")] Guid[] ids) =>
        desktop.CallAsync(DesktopOperation.CalibrationRead, new { ids }, ct);

    [McpServerTool(Name = "calibration_import"), Description("Load matching values from a JSON parameter file into the project for review. No device write occurs.")]
    public Task<JsonElement> CalibrationImport(
        CancellationToken ct,
        [Description("Path to a calibration parameter file on the desktop host.")] string path) =>
        desktop.CallAsync(DesktopOperation.CalibrationImport, new { path }, ct);

    [McpServerTool(Name = "calibration_export"), Description("Save nonempty calibration values to a JSON parameter file and return its path. Use calibration_read first for fresh device values.")]
    public Task<JsonElement> CalibrationExport(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.CalibrationExport, new {  }, ct);

    [McpServerTool(Name = "iap_start"), Description("Start a device firmware upgrade. A busy result indicates an active upgrade. After submitted, poll iap_status for the outcome.")]
    public Task<JsonElement> IapStart(
        CancellationToken ct,
        [Description("Path to a .bin file, absolute or relative to the project. Omit to use the project selection.")] string? path = null) =>
        desktop.CallAsync(DesktopOperation.IapStart, new { path }, ct);

    [McpServerTool(Name = "iap_status"), Description("Read firmware upgrade progress and the latest result for the current project.")]
    public Task<JsonElement> IapStatus(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.IapStatus, new { }, ct);

    [McpServerTool(Name = "iap_cancel"), Description("Request cancellation of the running firmware upgrade. Check iap_status for the outcome.")]
    public Task<JsonElement> IapCancel(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.IapCancel, new { }, ct);

    [McpServerTool(Name = "user_commands"), Description("List configured device commands and their IDs for command_display or user_command_execute.")]
    public Task<JsonElement> UserCommands(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.UserCommands, new {  }, ct);

    [McpServerTool(Name = "user_command_execute"), Description("Send a configured command to the connected device. Requires project permission to execute user commands.")]
    public Task<JsonElement> UserCommandExecute(
        CancellationToken ct,
        [Description("Numeric command ID from user_commands.")] byte id) =>
        desktop.CallAsync(DesktopOperation.UserCommandExecute, new { id }, ct);

    [McpServerTool(Name = "fault_record_upload"), Description("Retrieve a fault recording from the device, save it as CSV and return the file path.")]
    public Task<JsonElement> FaultRecordUpload(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.FaultRecordUpload, new {  }, ct);

    [McpServerTool(Name = "log_query"), Description("Read recent matching entries from the latest project log.")]
    public Task<JsonElement> LogQuery(
        CancellationToken ct,
        [Description("Maximum entries, clamped to 1-200.")] int limit = 100,
        [Description("Case-insensitive substring of the raw JSON entry. Empty matches all.")] string filter = "") =>
        desktop.CallAsync(DesktopOperation.LogQuery, new { limit, filter }, ct);

    [McpServerTool(Name = "log_export"), Description("Copy the latest project log file and return the exported path.")]
    public Task<JsonElement> LogExport(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.LogExport, new {  }, ct);
}
