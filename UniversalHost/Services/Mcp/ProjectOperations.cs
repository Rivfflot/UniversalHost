using DynamicData;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using UniversalHost.Models;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services.Communication.Serial;
using UniversalHost.Services.Logging;
using UniversalHost.Services.ProjectFiles;
using UniversalHost.Symbols;

namespace UniversalHost.Services.Mcp;

internal sealed partial class DesktopOperations
{
    private bool _switching;
    private static string CurrentPath => ProjectSaveService.Instance.ProjectFilePath;

    private static string ProjectPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(".uhprj", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请指定 .uhprj 文件的绝对路径");
        return Path.GetFullPath(path);
    }

    private async Task<object> ChangeProjectAsync(string operation, JsonElement args)
    {
        if (_switching || !State.CanEditCommunicationSettings || FirmwareImportCoordinator.Instance.IsBusy)
            throw new InvalidOperationException("请等待工程操作、设备连接、固件解析或升级结束");
        string path = ProjectPath(args.Text("path"));
        if (operation == "project_new" && File.Exists(path)) throw new IOException("目标工程已存在");
        _switching = true;
        try
        {
            if (operation == "project_new") await main.CreateProjectAsync(path);
            else await main.LoadProjectAsync(path);
            return new { status = "ok", project = CurrentPath };
        }
        finally { _switching = false; }
    }

    private async Task<object> InvokeProjectToolAsync(string op, JsonElement args, CancellationToken token)
    {
        var fw = FirmwareImportCoordinator.Instance;
        var device = Settings.DeviceConfig;
        switch (op)
        {
            case "log_query":
            case "log_export": return await ReadLogAsync(op, args);
            case "project_save":
            case "project_save_as":
                string dest = op == "project_save" ? CurrentPath : ProjectPath(args.Text("path"));
                if (op == "project_save_as" && File.Exists(dest)) throw new IOException("目标文件已存在");
                await ProjectSaveService.SaveProjectAsync(dest, main.Layout);
                return new { path = dest };
            case "device_settings": return new { device.DeviceID, mode = device.Mode.ToString(),
                Settings.UdpConfig, Settings.SerialConfig, Settings.McpPermissions };
            case "device_udp":
            case "device_serial":
                if (!State.CanEditCommunicationSettings) throw new InvalidOperationException("请先断开设备并结束升级");
                if (op == "device_udp") SetUdp(args);
                else SetSerial(args);
                UniversalHost.ViewModels.Tools.SettingViewModel.Instance.RefreshCommunicationSettings();
                break;
            case "serial_ports": return await Task.Run(SerialPort.GetPortNames);
            case "symbol_files": return device.SymbolFilePaths.Items.Select(source =>
            {
                var image = device.FirmwareSnapshots.FirstOrDefault(f => f.SourcePath == source);
                return new { source, image?.Sha256, symbols = image?.Symbols.Count, image?.Target };
            }).ToArray();
            case "symbol_reload":
            case "symbol_import":
                var report = op == "symbol_reload" ? await fw.ReloadFilesAsync()
                    : await fw.ImportFileAsync(args.Text("path"), args.Optional("previousPath"));
                return new { report.UpdatedFiles, report.Removed, report.Diagnostics,
                    failures = report.Failures.Select(f => new { f.Path, reason = f.Error.Message }).ToArray() };
            case "symbol_remove":
                FirmwareSymbolService.EnsureLayoutEditable();
                if (fw.IsBusy) throw new InvalidOperationException("固件解析中");
                var source = args.Text("source");
                if (!device.SymbolFilePaths.Items.Contains(source)) throw new ArgumentException("找不到固件来源");
                device.SymbolFilePaths.Remove(source);
                FirmwareSymbolService.RemoveSnapshot(Settings, source);
                return new { invalid = Settings.MonitorConfig.MonitoredSymbols.Items.Concat(Settings.CalibrateConfig.CalibratedSymbols.Items)
                    .Where(s => s.SourceKey == source).Select(s => new { s.Id, s.Name }).ToArray() };
            case "monitor_capacity":
                return ChannelResult(MonitoringConfiguration.Update(args.OptionalNumber("channelId") ?? 0,
                    samples: args.Number("samples")));
            case "variable_cleanup":
                string action = args.Text("action");
                if (action != "bit_aliases") FirmwareSymbolService.EnsureSymbolEditable();
                if (fw.IsBusy) throw new InvalidOperationException("固件解析中");
                bool cal = args.Flag("calibration");
                var list = cal ? Settings.CalibrateConfig.CalibratedSymbols : Settings.MonitorConfig.MonitoredSymbols;
                switch (action)
                {
                    case "duplicates":
                        if (cal) return new { removed = Settings.CalibrateConfig.RemoveDuplicateSymbols() };
                        int removed = 0;
                        MonitoringConfiguration.Edit(() => removed = MonitoringConfiguration.Current.RemoveDuplicateSymbols());
                        return new { removed };
                    case "all":
                        if (cal) list.Clear();
                        else MonitoringConfiguration.Edit(list.Clear);
                        break;
                    case "bit_aliases": foreach (var item in list.Items) item.BitAliasesStorage = null; break;
                    default: throw new ArgumentException("未知清理操作");
                }
                break;
            case "variable_remove":
            case "variable_properties":
            case "variable_bit_alias":
                EditVariable(op, args);
                break;
            case "calibration_preview": return PreviewCalibration(args.GetProperty("values").Deserialize<Dictionary<Guid, string>>()!);
            case "calibration_commit": return await CommitCalibrationAsync(args.GetProperty("preview").GetGuid());
            case "calibration_limits": SetLimits(args.Id(), args.GetProperty("minimum").GetDouble(), args.GetProperty("maximum").GetDouble()); break;
            case "calibration_read":
                var client = Connected;
                var items = args.GetProperty("ids").EnumerateArray().Select(x =>
                    SymbolRuntimeService.CalibrateSymbolRuntimesSource.KeyValues[x.GetGuid()]).ToArray();
                foreach (var runtime in items) await client.UploadSymbol(runtime);
                return items.Select(x => new { x.Symbol.Id, value = x.ValueString }).ToArray();
            case "calibration_import": return await CalibrateParametersSaveService.LoadAsync(args.Text("path"));
            case "calibration_export": return new { path = await CalibrateParametersSaveService.SaveAsync() };
            case "iap_start": return await StartFirmwareAsync(args.Optional("path"), token);
            case "iap_status":
                return DockableRegistry.IapToolViewModel.GetStatus();
            case "iap_cancel":
                var task = DockableRegistry.IapToolViewModel;
                if (!task.IsRunning) throw new InvalidOperationException("当前没有正在执行的升级任务");
                task.Cancel(OperationSource.Mcp);
                break;
            case "user_commands": return Settings.UserCommandConfig.UserCommands.Items.Where(Configured)
                .Select(c => new { c.Id, c.Name, c.Description }).ToArray();
            case "user_command_execute":
                var cmd = Settings.UserCommandConfig.UserCommands.KeyValues[args.GetProperty("id").GetByte()];
                await ExecuteUserCommandAsync(cmd, OperationSource.Mcp);
                break;
            case "fault_record_upload": return new { path = await DockableRegistry.FaultRecordViewModel.UploadAsync() };
            default: return InvokeLayoutTool(op, args);
        }
        return new { status = "ok" };
    }

    private static bool Configured(UserCommand c) => !string.IsNullOrWhiteSpace(c.Name) || !string.IsNullOrWhiteSpace(c.Description);
    internal static Task ExecuteUserCommandAsync(UserCommand command, OperationSource source)
    {
        if (source == OperationSource.Mcp)
        {
            if (!Settings.McpPermissions.RunUserCommand)
                throw new InvalidOperationException("缺少权限：用户指令 · 允许执行已配置的用户指令");
            if (!Configured(command))
                throw new InvalidOperationException("请选择已配置的用户指令");
        }
        return Connected.ExecuteUserCmd(command.Id);
    }

    private static void EditVariable(string op, JsonElement args)
    {
        if (FirmwareImportCoordinator.Instance.IsBusy) throw new InvalidOperationException("固件解析中");
        bool cal = args.Flag("calibration");
        var list = cal ? Settings.CalibrateConfig.CalibratedSymbols : Settings.MonitorConfig.MonitoredSymbols;
        var s = list.KeyValues[args.Id()];
        if (op == "variable_remove")
        {
            if (cal) list.Remove(s);
            else MonitoringConfiguration.Edit(() => list.Remove(s));
            return;
        }
        if (op == "variable_bit_alias") { s.GetBitAlias(args.Number("bit")).Alias = args.Text("alias"); return; }
        if (cal) ApplyProperties();
        else MonitoringConfiguration.Edit(ApplyProperties);

        void ApplyProperties()
        {
            var member = args.Optional("memberPath");
            var type = args.Optional("manualType");
            var offset = args.GetProperty("offset").Deserialize<uint?>();
            if (member != null || type != null || offset != null)
            {
                if (cal) FirmwareSymbolService.EnsureLayoutEditable();
                if (cal && (s.MinValue != null || s.MaxValue != null) && !Settings.McpPermissions.EditLimits)
                    throw new InvalidOperationException("已有上下限的标定变量更改访问位置需要允许修改上下限");
                if (member != null && (type != null || offset != null)) throw new ArgumentException("请选择成员路径或手动模式");
                if (member != null) FirmwareSymbolService.ChangePath(Settings.DeviceConfig, s, member);
                else
                {
                    var scalar = type == null ? s.DataType : Enum.Parse<ScalarType>(type, true);
                    if (!Enum.IsDefined(scalar) || scalar == ScalarType.Unknown) throw new ArgumentException("无效类型");
                    if (offset.HasValue) SymbolSelectionService.ApplyInput(Settings.DeviceConfig, s, SymbolInputKind.Offset, [offset.Value]);
                    else FirmwareSymbolService.MakeManual(s);
                    s.DataType = scalar;
                    s.RefreshAccessDisplay();
                }
            }
            if (args.Optional("alias") is string alias) s.Alias = alias;
            if (args.Optional("unit") is string unit) s.Unit = unit;
            if (args.Optional("description") is string description) s.Description = description;
        }
    }

    private static void SetUdp(JsonElement a)
    {
        string Address(string key) => IPAddress.TryParse(a.Text(key), out var ip) && ip.AddressFamily == AddressFamily.InterNetwork
            ? ip.ToString() : throw new ArgumentException("需要 IPv4 地址：" + key);
        int Port(string key) => a.Number(key) is > 0 and <= ushort.MaxValue ? a.Number(key) : throw new ArgumentException("端口超出范围：" + key);
        var local = Address("localAddress");
        var remote = Address("remoteAddress");
        var xl = Port("xcpLocalPort");
        var xr = Port("xcpRemotePort");
        var il = Port("iapLocalPort");
        var ir = Port("iapRemotePort");
        var timeout = a.Number("timeoutMilliseconds");
        var retries = a.GetProperty("retryTimes").GetUInt16();
        var device = a.GetProperty("deviceId").GetByte();
        if (timeout <= 0) throw new ArgumentException("超时必须大于零");
        var u = Settings.UdpConfig;
        u.LocalAddress = local;
        u.RemoteAddress = remote;
        u.XcpLocalPort = xl;
        u.XcpRemotePort = xr;
        u.IapLocalPort = il;
        u.IapRemotePort = ir;
        u.TimeoutMilliseconds = timeout;
        u.RetryTimes = retries;
        Settings.DeviceConfig.Mode = CommunicationMode.UDP;
        Settings.DeviceConfig.DeviceID = device;
    }

    private static void SetSerial(JsonElement a)
    {
        var config = new SerialConfig { SelectedSerialPort = a.Text("port"), BaudRate = a.Number("baudRate"),
            ParitySetting = Enum.Parse<Parity>(a.Text("parity"), true), StopBitsSetting = Enum.Parse<StopBits>(a.Text("stopBits"), true),
            DuplexMode = Enum.Parse<SerialDuplexMode>(a.Text("duplex"), true),
            DirectionControl = Enum.Parse<SerialDirectionControl>(a.Text("direction"), true),
            TurnaroundDelayMilliseconds = a.GetProperty("turnaroundDelayMilliseconds").GetUInt16(),
            HasLocalEcho = a.Flag("localEcho"), TimeoutMilliseconds = a.GetProperty("timeoutMilliseconds").GetUInt16(),
            RetryTimes = a.GetProperty("retryTimes").GetUInt16() };
        var device = a.GetProperty("deviceId").GetByte();
        _ = new SerialConnectionOptions(config);
        var serial = Settings.SerialConfig;
        serial.SelectedSerialPort = config.SelectedSerialPort;
        serial.BaudRate = config.BaudRate;
        serial.ParitySetting = config.ParitySetting;
        serial.StopBitsSetting = config.StopBitsSetting;
        serial.DuplexMode = config.DuplexMode;
        serial.DirectionControl = config.DirectionControl;
        serial.HasLocalEcho = config.HasLocalEcho;
        serial.TurnaroundDelayMilliseconds = config.TurnaroundDelayMilliseconds;
        serial.TimeoutMilliseconds = config.TimeoutMilliseconds;
        serial.RetryTimes = config.RetryTimes;
        Settings.DeviceConfig.Mode = CommunicationMode.Serial;
        Settings.DeviceConfig.DeviceID = device;
    }

    private static async Task<object> ReadLogAsync(string op, JsonElement args)
    {
        string folder = Path.GetDirectoryName(CurrentPath)!;
        string file = LogSnapshot.GetFiles(folder, CancellationToken.None).FirstOrDefault()?.FullPath
            ?? throw new FileNotFoundException("工程目录没有日志");
        if (op == "log_export")
        {
            var dest = Path.Combine(folder, $"log-export-{Guid.NewGuid():N}.txt");
            await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            await using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write);
            await input.CopyToAsync(output);
            return new { path = dest };
        }
        var limit = Math.Clamp(args.Number("limit"), 1, 200);
        var filter = args.Text("filter");
        return await Task.Run(async () =>
        {
            var cursor = LogReadCursor.Empty;
            var results = new Queue<object>();
            while (true)
            {
                var batch = await LogFileReader.ReadAsync(file, cursor, 0, CancellationToken.None);
                foreach (var line in batch.Entries.Where(l => l.RawJson.Contains(filter, StringComparison.OrdinalIgnoreCase)))
                {
                    if (results.Count == limit) results.Dequeue();
                    results.Enqueue(new { line.Timestamp, line.Level, line.Module, line.MessagePreview });
                }
                cursor = batch.Cursor;
                if (cursor.Position >= batch.FileLength) return results.ToArray();
            }
        });
    }
}
