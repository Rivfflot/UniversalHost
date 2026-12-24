using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using UniversalHost.Local;

namespace UniversalHost.Agent;

internal sealed partial class DesktopTools
{
    [McpServerTool(Name = "project_open"), Description("Switch to an existing project while disconnected and idle. Older formats may be upgraded and backed up.")]
    public Task<JsonElement> ProjectOpen(
        CancellationToken ct,
        [Description("Absolute path to an existing .uhprj file.")] string path) =>
        desktop.CallAsync(DesktopOperation.ProjectOpen, new { path }, ct);

    [McpServerTool(Name = "project_new"), Description("Create and open a project while disconnected and idle. Existing files are rejected.")]
    public Task<JsonElement> ProjectNew(
        CancellationToken ct,
        [Description("Absolute path for a new .uhprj file.")] string path) =>
        desktop.CallAsync(DesktopOperation.ProjectNew, new { path }, ct);

    [McpServerTool(Name = "project_save"), Description("Save the current project, including window layout and display selections, to its current file.")]
    public Task<JsonElement> ProjectSave(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.ProjectSave, new {  }, ct);

    [McpServerTool(Name = "project_save_as"), Description("Save the current project to a new file and return its path. Existing files are rejected.")]
    public Task<JsonElement> ProjectSaveAs(
        CancellationToken ct,
        [Description("Absolute path for a new .uhprj file.")] string path) =>
        desktop.CallAsync(DesktopOperation.ProjectSaveAs, new { path }, ct);

    [McpServerTool(Name = "device_settings"), Description("Read the project device ID, communication mode, connection settings and MCP permissions.")]
    public Task<JsonElement> DeviceSettings(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.DeviceSettings, new {  }, ct);

    [McpServerTool(Name = "device_udp"), Description("Switch the project to UDP and replace its communication settings. Disconnect and finish any upgrade first.")]
    public Task<JsonElement> DeviceUdp(
        CancellationToken ct,
        [Description("Local IPv4 address.")] string localAddress,
        [Description("Device IPv4 address.")] string remoteAddress,
        [Description("Local XCP port, 1-65535.")] int xcpLocalPort,
        [Description("Device XCP port, 1-65535.")] int xcpRemotePort,
        [Description("Local upgrade port, 1-65535.")] int iapLocalPort,
        [Description("Device upgrade port, 1-65535.")] int iapRemotePort,
        [Description("Device ID, 0-255.")] byte deviceId,
        [Description("Positive timeout in milliseconds.")] int timeoutMilliseconds,
        [Description("Retry count, 0-65535.")] ushort retryTimes) =>
        desktop.CallAsync(DesktopOperation.DeviceUdp, new { localAddress, remoteAddress, xcpLocalPort, xcpRemotePort, iapLocalPort, iapRemotePort, deviceId, timeoutMilliseconds, retryTimes }, ct);

    [McpServerTool(Name = "device_serial"), Description("Switch the project to serial communication and replace its settings. Disconnect and finish any upgrade first.")]
    public Task<JsonElement> DeviceSerial(
        CancellationToken ct,
        [Description("Port name from serial_ports.")] string port,
        [Description("Positive baud rate.")] int baudRate,
        [Description("None, Odd, Even, Mark or Space.")] string parity,
        [Description("One, OnePointFive or Two.")] string stopBits,
        [Description("FullDuplex or HalfDuplex.")] string duplex,
        [Description("Automatic, RtsHighWhileSending or RtsLowWhileSending. FullDuplex requires Automatic.")] string direction,
        [Description("Turnaround delay in milliseconds, 0-65535.")] ushort turnaroundDelayMilliseconds,
        [Description("True if the adapter echoes transmitted data.")] bool localEcho,
        [Description("Receive timeout in milliseconds, 1-65535.")] ushort timeoutMilliseconds,
        [Description("Retry count, 0-65535.")] ushort retryTimes,
        [Description("Device ID, 0-255.")] byte deviceId) =>
        desktop.CallAsync(DesktopOperation.DeviceSerial, new { port, baudRate, parity, stopBits, duplex, direction, turnaroundDelayMilliseconds, localEcho, timeoutMilliseconds, retryTimes, deviceId }, ct);

    [McpServerTool(Name = "serial_ports"), Description("List serial port names on the desktop host. Requires an open project.")]
    public Task<JsonElement> SerialPorts(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.SerialPorts, new {  }, ct);

    [McpServerTool(Name = "symbol_files"), Description("List firmware source paths and available snapshot hashes, symbol counts and target details.")]
    public Task<JsonElement> SymbolFiles(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.SymbolFiles, new {  }, ct);

    [McpServerTool(Name = "symbol_import"), Description("Import firmware symbols or replace a source while disconnected. Check the returned diagnostics and failures.")]
    public Task<JsonElement> SymbolImport(
        CancellationToken ct,
        [Description("Firmware file path on the desktop host.")] string path,
        [Description("Exact source from symbol_files to replace. Omit to add a source.")] string? previousPath = null) =>
        desktop.CallAsync(DesktopOperation.SymbolImport, new { path, previousPath }, ct);

    [McpServerTool(Name = "symbol_remove"), Description("Remove a firmware source and its symbol snapshot while disconnected. Returns affected variable IDs and names.")]
    public Task<JsonElement> SymbolRemove(
        CancellationToken ct,
        [Description("Exact source path from symbol_files.")] string source) =>
        desktop.CallAsync(DesktopOperation.SymbolRemove, new { source }, ct);

    [McpServerTool(Name = "symbol_reload"), Description("Reparse configured firmware files while disconnected. Review updates, removals, diagnostics and per-file failures.")]
    public Task<JsonElement> SymbolReload(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.SymbolReload, new {  }, ct);

    [McpServerTool(Name = "variable_remove"), Description("Remove a configured variable from the project. Stop acquisition before removing a monitoring variable.")]
    public Task<JsonElement> VariableRemove(
        CancellationToken ct,
        [Description("Variable UUID from variable_list for the chosen list.")] Guid id,
        [Description("True for calibration, false for monitoring.")] bool calibration = false) =>
        desktop.CallAsync(DesktopOperation.VariableRemove, new { id, calibration }, ct);

    [McpServerTool(Name = "variable_properties"), Description("Edit variable metadata or access settings. Stop monitoring before editing a monitoring variable. Disconnect before changing access. Choose a member path or manual settings.")]
    public Task<JsonElement> VariableProperties(
        CancellationToken ct,
        [Description("Variable UUID from variable_list for the chosen list.")] Guid id,
        [Description("True for calibration, false for monitoring.")] bool calibration,
        [Description("New display name.")] string? alias = null,
        [Description("New engineering unit.")] string? unit = null,
        [Description("New variable description.")] string? description = null,
        [Description("Symbol member path. Omit manualType and offset when supplied.")] string? memberPath = null,
        [Description("Int8, Uint8, Int16, Uint16, Int32, Uint32, Int64, Uint64, Float32, Float64 or Boolean.")] string? manualType = null,
        [Description("Unsigned offset added to the root address in manual mode.")] uint? offset = null) =>
        desktop.CallAsync(DesktopOperation.VariableProperties, new { id, calibration, alias, unit, description, memberPath, manualType, offset }, ct);

    [McpServerTool(Name = "variable_bit_alias"), Description("Set or clear one bit label, including during acquisition.")]
    public Task<JsonElement> VariableBitAlias(
        CancellationToken ct,
        [Description("Variable UUID from variable_list for the chosen list.")] Guid id,
        [Description("Zero-based bit index, 0-63.")] int bit,
        [Description("New label, or an empty string to clear it.")] string alias,
        [Description("True for calibration, false for monitoring.")] bool calibration = false) =>
        desktop.CallAsync(DesktopOperation.VariableBitAlias, new { id, bit, alias, calibration }, ct);
}
