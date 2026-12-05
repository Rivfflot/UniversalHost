using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using UniversalHost.Local;

namespace UniversalHost.Agent;

internal sealed partial class DesktopTools(DesktopConnection desktop)
{
    [McpServerTool(Name = "discover_instances"), Description("列出本用户启用了本地接入的桌面实例。")]
    public static Task<string[]> Discover(CancellationToken ct) => DesktopConnection.DiscoverAsync(ct);

    [McpServerTool(Name = "inspect_instance"), Description("读取实例的工程路径和进程信息，保持未接入状态。")]
    public static Task<JsonElement> Inspect(string instance, CancellationToken ct) => DesktopConnection.InspectAsync(instance, ct);

    [McpServerTool(Name = "select_instance"), Description("选择并接入指定实例。")]
    public Task<JsonElement> Select(string instance, CancellationToken ct) => desktop.SelectAsync(instance, ct);

    [McpServerTool(Name = "desktop_status"), Description("查询当前实例的工程、设备与采集状态。")]
    public Task<JsonElement> DesktopStatus(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.DesktopStatus, new {  }, ct);

    [McpServerTool(Name = "symbol_search"), Description("分页查询固件符号和完整成员路径，返回来源及根地址。")]
    public Task<JsonElement> SymbolSearch(CancellationToken ct, string query, int offset = 0, int limit = 50) =>
        desktop.CallAsync(DesktopOperation.SymbolSearch, new { query, offset, limit }, ct);

    [McpServerTool(Name = "variable_add"), Description("从符号表添加指定来源、根地址和成员路径的监控或标定变量。")]
    public Task<JsonElement> VariableAdd(CancellationToken ct, string source, string root, uint address, string path, bool calibration = false) =>
        desktop.CallAsync(DesktopOperation.VariableAdd, new { source, root, address, path, calibration }, ct);

    [McpServerTool(Name = "variable_list"), Description("查询工程中已配置的变量及 ID。")]
    public Task<JsonElement> VariableList(CancellationToken ct, bool calibration = false) =>
        desktop.CallAsync(DesktopOperation.VariableList, new { calibration }, ct);

    [McpServerTool(Name = "monitor_collect"), Description("设置指定监控变量是否采集。")]
    public Task<JsonElement> MonitorCollect(CancellationToken ct, Guid id, bool enabled) =>
        desktop.CallAsync(DesktopOperation.MonitorCollect, new { id, enabled }, ct);

    [McpServerTool(Name = "curve_list"), Description("查询曲线窗口及已选择的显示项。")]
    public Task<JsonElement> CurveList(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.CurveList, new {  }, ct);

    [McpServerTool(Name = "curve_create"), Description("在当前工作区新建曲线窗口。")]
    public Task<JsonElement> CurveCreate(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.CurveCreate, new {  }, ct);

    [McpServerTool(Name = "curve_display"), Description("设置曲线窗口中显示的变量。")]
    public Task<JsonElement> CurveDisplay(CancellationToken ct, string window, Guid id, bool visible) =>
        desktop.CallAsync(DesktopOperation.CurveDisplay, new { window, id, visible }, ct);

    [McpServerTool(Name = "monitor_start"), Description("开始采集已勾选的监控变量。")]
    public Task<JsonElement> MonitorStart(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.MonitorStart, new {  }, ct);

    [McpServerTool(Name = "monitor_stop"), Description("停止当前监控。")]
    public Task<JsonElement> MonitorStop(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.MonitorStop, new {  }, ct);

    [McpServerTool(Name = "monitor_samples"), Description("读取指定变量最近的有限样本。")]
    public Task<JsonElement> MonitorSamples(CancellationToken ct, Guid id, int limit = 100) =>
        desktop.CallAsync(DesktopOperation.MonitorSamples, new { id, limit }, ct);

    [McpServerTool(Name = "monitor_export"), Description("将监控数据保存到工程的数据目录并返回路径。")]
    public Task<JsonElement> MonitorExport(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.MonitorExport, new {  }, ct);

    [McpServerTool(Name = "device_connect"), Description("使用当前工程的通信设置连接设备。")]
    public Task<JsonElement> DeviceConnect(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.DeviceConnect, new {  }, ct);

    [McpServerTool(Name = "device_disconnect"), Description("断开 XCP 连接。")]
    public Task<JsonElement> DeviceDisconnect(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.DeviceDisconnect, new {  }, ct);
}
