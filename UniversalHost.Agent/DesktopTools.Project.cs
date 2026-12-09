using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using UniversalHost.Local;

namespace UniversalHost.Agent;

internal sealed partial class DesktopTools
{
    [McpServerTool(Name = "project_open"), Description("打开指定工程。")]
    public Task<JsonElement> ProjectOpen(CancellationToken ct, string path) =>
        desktop.CallAsync(DesktopOperation.ProjectOpen, new { path }, ct);

    [McpServerTool(Name = "project_new"), Description("在新路径创建工程。")]
    public Task<JsonElement> ProjectNew(CancellationToken ct, string path) =>
        desktop.CallAsync(DesktopOperation.ProjectNew, new { path }, ct);

    [McpServerTool(Name = "project_save"), Description("保存当前工程、窗口及显示选择。")]
    public Task<JsonElement> ProjectSave(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.ProjectSave, new {  }, ct);

    [McpServerTool(Name = "project_save_as"), Description("另存为新的工程。")]
    public Task<JsonElement> ProjectSaveAs(CancellationToken ct, string path) =>
        desktop.CallAsync(DesktopOperation.ProjectSaveAs, new { path }, ct);

    [McpServerTool(Name = "device_settings"), Description("读取设备、通信参数和工程权限。")]
    public Task<JsonElement> DeviceSettings(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.DeviceSettings, new {  }, ct);

    [McpServerTool(Name = "device_udp"), Description("设置 UDP 通信参数。")]
    public Task<JsonElement> DeviceUdp(CancellationToken ct, string localAddress, string remoteAddress, int xcpLocalPort, int xcpRemotePort, int iapLocalPort, int iapRemotePort, byte deviceId, int timeoutMilliseconds, ushort retryTimes) =>
        desktop.CallAsync(DesktopOperation.DeviceUdp, new { localAddress, remoteAddress, xcpLocalPort, xcpRemotePort, iapLocalPort, iapRemotePort, deviceId, timeoutMilliseconds, retryTimes }, ct);

    [McpServerTool(Name = "device_serial"), Description("设置串口通信参数。")]
    public Task<JsonElement> DeviceSerial(CancellationToken ct, string port, int baudRate, string parity, string stopBits, string duplex, string direction, ushort turnaroundDelayMilliseconds, bool localEcho, ushort timeoutMilliseconds, ushort retryTimes, byte deviceId) =>
        desktop.CallAsync(DesktopOperation.DeviceSerial, new { port, baudRate, parity, stopBits, duplex, direction, turnaroundDelayMilliseconds, localEcho, timeoutMilliseconds, retryTimes, deviceId }, ct);

    [McpServerTool(Name = "serial_ports"), Description("列出本机串口。")]
    public Task<JsonElement> SerialPorts(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.SerialPorts, new {  }, ct);

    [McpServerTool(Name = "symbol_files"), Description("列出固件来源和根符号数量。")]
    public Task<JsonElement> SymbolFiles(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.SymbolFiles, new {  }, ct);

    [McpServerTool(Name = "symbol_import"), Description("导入固件或替换已有来源的路径。")]
    public Task<JsonElement> SymbolImport(CancellationToken ct, string path, string? previousPath = null) =>
        desktop.CallAsync(DesktopOperation.SymbolImport, new { path, previousPath }, ct);

    [McpServerTool(Name = "symbol_remove"), Description("移除固件来源。")]
    public Task<JsonElement> SymbolRemove(CancellationToken ct, string source) =>
        desktop.CallAsync(DesktopOperation.SymbolRemove, new { source }, ct);

    [McpServerTool(Name = "symbol_reload"), Description("重载固件并报告逐文件结果和失效变量。")]
    public Task<JsonElement> SymbolReload(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.SymbolReload, new {  }, ct);

    [McpServerTool(Name = "variable_remove"), Description("删除已配置变量。")]
    public Task<JsonElement> VariableRemove(CancellationToken ct, Guid id, bool calibration = false) =>
        desktop.CallAsync(DesktopOperation.VariableRemove, new { id, calibration }, ct);

    [McpServerTool(Name = "variable_properties"), Description("监控期间可修改别名、单位和描述。修改成员路径、手动类型或偏移前需停止监控并断开设备。")]
    public Task<JsonElement> VariableProperties(CancellationToken ct, Guid id, bool calibration, string? alias = null, string? unit = null, string? description = null, string? memberPath = null, string? manualType = null, uint? offset = null) =>
        desktop.CallAsync(DesktopOperation.VariableProperties, new { id, calibration, alias, unit, description, memberPath, manualType, offset }, ct);

    [McpServerTool(Name = "variable_bit_alias"), Description("设置或清除指定位的别名，监控期间可用。")]
    public Task<JsonElement> VariableBitAlias(CancellationToken ct, Guid id, int bit, string alias, bool calibration = false) =>
        desktop.CallAsync(DesktopOperation.VariableBitAlias, new { id, bit, alias, calibration }, ct);
}
