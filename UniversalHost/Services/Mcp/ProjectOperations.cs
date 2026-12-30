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
using UniversalHost.Models.Symbols;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services.Communication.Serial;
using UniversalHost.Services.Logging;
using UniversalHost.Services.ProjectFiles;
using UniversalHost.FirmwareSymbols;

namespace UniversalHost.Services.Mcp;

internal sealed partial class DesktopOperations
{
    private bool _switching;
    private static string CurrentPath => ProjectSaveService.Instance.ProjectFilePath;

    private static string ProjectPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(".uhprj", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Provide an absolute path to a .uhprj file.");
        return Path.GetFullPath(path);
    }

    private async Task<object> ChangeProjectAsync(string operation, JsonElement args)
    {
        if (_switching || !State.CanEditCommunicationSettings || FirmwareImportCoordinator.Instance.IsBusy)
            throw new InvalidOperationException("Wait for project operations, device connections, firmware parsing and upgrades to finish.");
        string path = ProjectPath(args.Text("path"));
        if (operation == "project_new" && File.Exists(path)) throw new IOException("The destination project already exists.");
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
                if (op == "project_save_as" && File.Exists(dest)) throw new IOException("The destination file already exists.");
                await ProjectSaveService.SaveProjectAsync(dest, main.Layout);
                return new { path = dest };
            case "device_settings": return new { device.DeviceID, mode = device.Mode.ToString(),
                Settings.UdpConfig, Settings.SerialConfig, Settings.McpPermissions };
            case "device_udp":
            case "device_serial":
                if (!State.CanEditCommunicationSettings) throw new InvalidOperationException("Disconnect the device and finish the firmware upgrade first.");
                if (op == "device_udp") SetUdp(args);
                else SetSerial(args);
                UniversalHost.ViewModels.Tools.SettingViewModel.Instance.RefreshCommunicationSettings();
                break;
            case "serial_ports": return await Task.Run(SerialPort.GetPortNames);
            case "symbol_files": return device.SymbolFilePaths.Items.Select(source =>
            {
                var image = CurrentProject.Firmware.FirmwareSnapshots.FirstOrDefault(f => f.SourcePath == source);
                return new { source, image?.Sha256, symbols = image?.Symbols.Length, image?.Target };
            }).ToArray();
            case "symbol_reload":
            case "symbol_import":
                var report = op == "symbol_reload" ? await fw.ReloadFilesAsync()
                    : await fw.ImportFileAsync(args.Text("path"), args.Optional("previousPath"));
                return new { report.UpdatedFiles, report.Removed, report.Diagnostics,
                    failures = report.Failures.Select(f => new { f.Path, reason = f.Error.Message }).ToArray() };
            case "symbol_remove":
                FirmwareSymbolService.EnsureLayoutEditable();
                if (fw.IsBusy) throw new InvalidOperationException("Firmware parsing is in progress.");
                var source = args.Text("source");
                if (!device.SymbolFilePaths.Items.Contains(source)) throw new ArgumentException("Firmware source not found. Check symbol_files.");
                device.SymbolFilePaths.Remove(source);
                FirmwareSymbolService.RemoveSnapshot(CurrentProject, source);
                return new { invalid = CurrentProject.Monitoring.MonitoredSymbols.Concat<UserSymbolInfo>(CurrentProject.Calibration.CalibratedSymbols.Items)
                    .Where(s => s.SourceKey == source).Select(s => new { s.Id, s.Name }).ToArray() };
            case "monitor_capacity":
                return ChannelResult(MonitoringConfiguration.Update(args.OptionalNumber("channelId") ?? 0,
                    samples: args.Number("samples")));
            case "variable_cleanup":
                string action = args.Text("action");
                if (action != "bit_aliases") FirmwareSymbolService.EnsureSymbolEditable();
                if (fw.IsBusy) throw new InvalidOperationException("Firmware parsing is in progress.");
                bool cal = args.Flag("calibration");
                IEnumerable<UserSymbolInfo> variables = cal ? CurrentProject.Calibration.CalibratedSymbols.Items
                    : CurrentProject.Monitoring.MonitoredSymbols;
                switch (action)
                {
                    case "duplicates":
                        if (cal) return new { removed = CurrentProject.Calibration.RemoveDuplicateSymbols() };
                        int removed = 0;
                        MonitoringConfiguration.Edit(() => removed = MonitoringConfiguration.Current.RemoveDuplicateSymbols());
                        return new { removed };
                    case "all":
                        if (cal) CurrentProject.Calibration.CalibratedSymbols.Clear();
                        else MonitoringConfiguration.Edit(CurrentProject.Monitoring.SymbolCache.Clear);
                        break;
                    case "bit_aliases": foreach (var item in variables) item.BitAliasesStorage = null; break;
                    default: throw new ArgumentException("Expected duplicates, all or bit_aliases.");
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
                var client = RequireConnection();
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
                if (!task.IsRunning) throw new InvalidOperationException("No firmware upgrade is running.");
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
                throw new InvalidOperationException("Permission required to execute configured user commands.");
            if (!Configured(command))
                throw new InvalidOperationException("Select a configured command from user_commands.");
        }
        return RequireConnection(source).ExecuteUserCmd(command.Id);
    }

    private static void EditVariable(string op, JsonElement args)
    {
        if (FirmwareImportCoordinator.Instance.IsBusy) throw new InvalidOperationException("Firmware parsing is in progress.");
        bool cal = args.Flag("calibration");
        var id = args.Id();
        UserSymbolInfo s = cal ? CurrentProject.Calibration.CalibratedSymbols.KeyValues[id]
            : CurrentProject.Monitoring.SymbolCache.KeyValues[id];
        if (op == "variable_remove")
        {
            if (cal) CurrentProject.Calibration.CalibratedSymbols.RemoveKey(id);
            else MonitoringConfiguration.Edit(() => CurrentProject.Monitoring.SymbolCache.RemoveKey(id));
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
                if (s is CalibrateSymbolInfo limits && (limits.MinValue != null || limits.MaxValue != null) && !Settings.McpPermissions.EditLimits)
                    throw new InvalidOperationException("Changing access for a calibration variable with limits requires permission to edit limits.");
                if (member != null && (type != null || offset != null)) throw new ArgumentException("Specify either memberPath or manual settings, not both.");
                if (member != null) FirmwareSymbolService.ChangePath(CurrentProject.Firmware, s, member);
                else
                {
                    var scalar = type == null ? s.DataType : Enum.Parse<ScalarType>(type, true);
                    if (!Enum.IsDefined(scalar) || scalar == ScalarType.Unknown) throw new ArgumentException("Invalid scalar type.");
                    if (offset.HasValue) SymbolSelectionService.ApplyInput(CurrentProject.Firmware, s, SymbolInputKind.Offset, [offset.Value]);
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
            ? ip.ToString() : throw new ArgumentException("Expected an IPv4 address for " + key);
        int Port(string key) => a.Number(key) is > 0 and <= ushort.MaxValue ? a.Number(key) : throw new ArgumentException("Port must be in the range 1-65535: " + key);
        var local = Address("localAddress");
        var remote = Address("remoteAddress");
        var xl = Port("xcpLocalPort");
        var xr = Port("xcpRemotePort");
        var il = Port("iapLocalPort");
        var ir = Port("iapRemotePort");
        var timeout = a.Number("timeoutMilliseconds");
        var retries = a.GetProperty("retryTimes").GetUInt16();
        var device = a.GetProperty("deviceId").GetByte();
        if (timeout <= 0) throw new ArgumentException("Timeout must be positive.");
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
            ?? throw new FileNotFoundException("No logs found in the project directory.");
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
