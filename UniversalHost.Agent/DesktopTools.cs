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

    [McpServerTool(Name = "variable_list"), Description("查询已配置变量、ID 和采样通道，可按通道和文本筛选。")]
    public Task<JsonElement> VariableList(CancellationToken ct, bool calibration = false, int? channelId = null, string? query = null) =>
        desktop.CallAsync(DesktopOperation.VariableList, new { calibration, channelId, query }, ct);

    [McpServerTool(Name = "monitor_channel_list"), Description("查询监控通道、历史长度和各通道的采样容量统计。")]
    public Task<JsonElement> MonitorChannelList(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.MonitorChannelList, new { }, ct);

    [McpServerTool(Name = "monitor_channel_add"), Description("按固件事件编号添加监控通道。")]
    public Task<JsonElement> MonitorChannelAdd(CancellationToken ct, int channelId, string? alias = null,
        string? description = null, int? samples = null) =>
        desktop.CallAsync(DesktopOperation.MonitorChannelAdd, new { channelId, alias, description, samples }, ct);

    [McpServerTool(Name = "monitor_channel_update"), Description("修改指定通道的别名、描述或应用历史长度。省略字段保留原值。")]
    public Task<JsonElement> MonitorChannelUpdate(CancellationToken ct, int channelId, string? alias = null,
        string? description = null, int? samples = null) =>
        desktop.CallAsync(DesktopOperation.MonitorChannelUpdate, new { channelId, alias, description, samples }, ct);

    [McpServerTool(Name = "monitor_channel_delete"), Description("删除非零通道，将变量移入通道 0 并停用，返回迁移的变量 ID。")]
    public Task<JsonElement> MonitorChannelDelete(CancellationToken ct, int channelId) =>
        desktop.CallAsync(DesktopOperation.MonitorChannelDelete, new { channelId }, ct);

    [McpServerTool(Name = "monitor_variable_assign"), Description("把监控变量分配到指定通道，保留监控勾选状态和变量 ID。")]
    public Task<JsonElement> MonitorVariableAssign(CancellationToken ct, Guid id, int channelId) =>
        desktop.CallAsync(DesktopOperation.MonitorVariableAssign, new { id, channelId }, ct);

    [McpServerTool(Name = "monitor_collect"), Description("设置指定监控变量是否采集。")]
    public Task<JsonElement> MonitorCollect(CancellationToken ct, Guid id, bool enabled) =>
        desktop.CallAsync(DesktopOperation.MonitorCollect, new { id, enabled }, ct);

    [McpServerTool(Name = "curve_list"), Description("查询曲线窗口、曲线变量及其采样通道。")]
    public Task<JsonElement> CurveList(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.CurveList, new {  }, ct);

    [McpServerTool(Name = "curve_create"), Description("在指定标签页新建曲线窗口。省略标签页时使用当前工作区。")]
    public Task<JsonElement> CurveCreate(CancellationToken ct,
        [Description("window_list 返回的工作区标签页 ID。")] string? tab = null) =>
        desktop.CallAsync(DesktopOperation.CurveCreate, new { tab }, ct);

    [McpServerTool(Name = "curve_display"), Description("设置曲线窗口中显示的变量。")]
    public Task<JsonElement> CurveDisplay(CancellationToken ct, string window, Guid id, bool visible) =>
        desktop.CallAsync(DesktopOperation.CurveDisplay, new { window, id, visible }, ct);

    [McpServerTool(Name = "monitor_start"), Description("同步开始采集所有已启用的监控通道。")]
    public Task<JsonElement> MonitorStart(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.MonitorStart, new {  }, ct);

    [McpServerTool(Name = "monitor_stop"), Description("停止全部监控通道并处理已接收的数据。")]
    public Task<JsonElement> MonitorStop(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.MonitorStop, new {  }, ct);

    [McpServerTool(Name = "monitor_samples"), Description("读取指定变量所属通道和最近样本。")]
    public Task<JsonElement> MonitorSamples(CancellationToken ct, Guid id, int limit = 100) =>
        desktop.CallAsync(DesktopOperation.MonitorSamples, new { id, limit }, ct);

    [McpServerTool(Name = "monitor_export"), Description("停止采样后按通道导出 CSV，返回成功文件及失败通道。")]
    public Task<JsonElement> MonitorExport(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.MonitorExport, new {  }, ct);

    [McpServerTool(Name = "device_connect"), Description("使用当前工程的通信设置连接设备。")]
    public Task<JsonElement> DeviceConnect(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.DeviceConnect, new {  }, ct);

    [McpServerTool(Name = "device_disconnect"), Description("断开 XCP 连接。")]
    public Task<JsonElement> DeviceDisconnect(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.DeviceDisconnect, new {  }, ct);
}
