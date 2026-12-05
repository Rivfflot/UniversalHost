using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using UniversalHost.Local;

namespace UniversalHost.Agent;

internal sealed partial class DesktopTools
{
    [McpServerTool(Name = "calibration_preview"), Description("按变量 ID 和字符串值整批预检。")]
    public Task<JsonElement> CalibrationPreview(CancellationToken ct, Dictionary<Guid,string> values) =>
        desktop.CallAsync(DesktopOperation.CalibrationPreview, new { values }, ct);

    [McpServerTool(Name = "calibration_commit"), Description("按当前权限和有效上下限提交已预览的批次。")]
    public Task<JsonElement> CalibrationCommit(CancellationToken ct, Guid preview) =>
        desktop.CallAsync(DesktopOperation.CalibrationCommit, new { preview }, ct);

    [McpServerTool(Name = "calibration_limits"), Description("设置标定变量的上下限。")]
    public Task<JsonElement> CalibrationLimits(CancellationToken ct, Guid id, double minimum, double maximum) =>
        desktop.CallAsync(DesktopOperation.CalibrationLimits, new { id, minimum, maximum }, ct);

    [McpServerTool(Name = "calibration_read"), Description("回传指定变量，用于读回核对。")]
    public Task<JsonElement> CalibrationRead(CancellationToken ct, Guid[] ids) =>
        desktop.CallAsync(DesktopOperation.CalibrationRead, new { ids }, ct);

    [McpServerTool(Name = "calibration_import"), Description("加载参数文件中的待下发值。")]
    public Task<JsonElement> CalibrationImport(CancellationToken ct, string path) =>
        desktop.CallAsync(DesktopOperation.CalibrationImport, new { path }, ct);

    [McpServerTool(Name = "calibration_export"), Description("保存标定参数文件。")]
    public Task<JsonElement> CalibrationExport(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.CalibrationExport, new {  }, ct);

    [McpServerTool(Name = "iap_start"), Description("用当前工程已选的 BIN 启动升级。可选 path 指定其他 BIN。已有升级会话时返回 busy。")]
    public Task<JsonElement> IapStart(CancellationToken ct, string? path = null) =>
        desktop.CallAsync(DesktopOperation.IapStart, new { path }, ct);

    [McpServerTool(Name = "iap_status"), Description("查询当前在线升级的进度与结果。")]
    public Task<JsonElement> IapStatus(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.IapStatus, new { }, ct);

    [McpServerTool(Name = "iap_cancel"), Description("取消当前正在执行的在线升级。")]
    public Task<JsonElement> IapCancel(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.IapCancel, new { }, ct);

    [McpServerTool(Name = "user_commands"), Description("列出已配置的用户指令。")]
    public Task<JsonElement> UserCommands(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.UserCommands, new {  }, ct);

    [McpServerTool(Name = "user_command_execute"), Description("执行当前工程已配置的用户指令。")]
    public Task<JsonElement> UserCommandExecute(CancellationToken ct, byte id) =>
        desktop.CallAsync(DesktopOperation.UserCommandExecute, new { id }, ct);

    [McpServerTool(Name = "fault_record_upload"), Description("上传故障录波并保存 CSV。")]
    public Task<JsonElement> FaultRecordUpload(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.FaultRecordUpload, new {  }, ct);

    [McpServerTool(Name = "log_query"), Description("查询工程日志。")]
    public Task<JsonElement> LogQuery(CancellationToken ct, int limit = 100, string filter = "") =>
        desktop.CallAsync(DesktopOperation.LogQuery, new { limit, filter }, ct);

    [McpServerTool(Name = "log_export"), Description("导出当前工程最近的日志文件。")]
    public Task<JsonElement> LogExport(CancellationToken ct) =>
        desktop.CallAsync(DesktopOperation.LogExport, new {  }, ct);
}
