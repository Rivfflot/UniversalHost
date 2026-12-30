using DynamicData;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using UniversalHost.Local;
using UniversalHost.Models.Symbols;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services.Communication;
using UniversalHost.Services.Logging;
using UniversalHost.Services.ProjectFiles;
using UniversalHost.FirmwareSymbols;
using UniversalHost.ViewModels;
using UniversalHost.ViewModels.Tools;

namespace UniversalHost.Services.Mcp;

internal sealed partial class DesktopOperations(MainWindowViewModel main)
{
    private static GlobalStatus State => GlobalStatus.Instance;
    private static ProjectData CurrentProject => ProjectSaveService.Instance.Project;
    private static GeneralConfig Settings => CurrentProject.General;

    internal async Task<object> InvokeAsync(DesktopOperation operationId, JsonElement args, CancellationToken token)
    {
        string operation = DesktopOperationNames.Name(operationId);
        if (_switching) throw new InvalidOperationException("Project switch in progress.");
        if (operation is "desktop_status" or "symbol_search" or "symbol_files" or "device_settings" or
            "serial_ports" or "monitor_samples" or "variable_list" or "window_list" or "curve_list" or
            "monitor_channel_list" or "user_commands" or "log_query" or "iap_status" or "curve_compare" ||
            operation == "curve_x_axis_range" && (args.Optional("action") is null or "get"))
            return await DispatchAsync(operation, args, token);
        try
        {
            var result = await DispatchAsync(operation, args, token);
            if (operation is "monitor_start" or "monitor_stop" or "iap_start" or "iap_cancel") return result;
            var status = JsonSerializer.SerializeToElement(result);
            string outcome = status.ValueKind == JsonValueKind.Object && status.TryGetProperty("status", out var field)
                ? field.GetString() ?? "ok" : "ok";
            DesktopAccess.Audit(OperationSource.Mcp, operation, outcome).Information(Strings.LogDesktopOperation, CurrentPath);
            return result;
        }
        catch (Exception ex)
        {
            DesktopAccess.Audit(OperationSource.Mcp, operation, "failed").Warning(Strings.LogDesktopOperationFailed, ex.Message);
            throw;
        }
    }

    private async Task<object> DispatchAsync(string operation, JsonElement args, CancellationToken token)
    {
        if (operation == "desktop_status")
            return new { instance = DesktopAccess.Instance.InstanceId, project = ProjectSaveService.Instance.ProjectFilePath,
                State.IsProjectOpened, State.IsConnected, State.IsMonitoring, State.IsIapRunning, Status = DesktopAccess.Instance.State.ToString() };
        if (operation is "project_open" or "project_new") return await ChangeProjectAsync(operation, args);
        if (!State.IsProjectOpened) throw new InvalidOperationException("Open or create a project first.");
        switch (operation)
        {
            case "symbol_search":
                return SearchSymbols(args.Text("query"), args.Number("offset"), args.Number("limit"));
            case "variable_add":
                var added = AddVariable(args.Text("source"), args.Text("root"), args.GetProperty("address").GetUInt32(),
                    args.Text("path"), args.Flag("calibration"));
                return new { added.Id, added.Name, added.MemberPath };
            case "variable_list":
                bool calibration = args.Flag("calibration");
                int? channelId = args.OptionalNumber("channelId");
                if (channelId.HasValue)
                {
                    if (calibration) throw new ArgumentException("Channel filtering is available only for monitoring variables.");
                    MonitoringConfiguration.GetChannel(channelId.Value);
                }
                var query = args.Optional("query");
                IEnumerable<UserSymbolInfo> variables = calibration
                    ? CurrentProject.Calibration.CalibratedSymbols.Items.Where(UserSymbolInfo.CreateUserSymbolInfoSearchFilter(query))
                    : CurrentProject.Monitoring.MonitoredSymbols.Where(MonitoringConfiguration.VariableFilter(channelId, query));
                return variables.Select(s => new { s.Id, s.Name, s.SourceKey, s.RootName, s.MemberPath,
                    s.ActualAddressHex, s.Alias, s.Offset, MinValue = (s as CalibrateSymbolInfo)?.MinValue,
                    MaxValue = (s as CalibrateSymbolInfo)?.MaxValue, s.BitAliasesStorage,
                    type = s.DataType.ToString(), IsMonitored = s is MonitorSymbolInfo { IsMonitored: true },
                    channelId = (s as MonitorSymbolInfo)?.ChannelId }).ToArray();
            case "monitor_collect":
                MonitoringConfiguration.SetEnabled([MonitoringConfiguration.GetVariable(args.Id())], args.Flag("enabled"));
                break;
            case "monitor_channel_list":
                var statistics = MonitoringConfiguration.StatisticsByChannel();
                return MonitoringConfiguration.Current.ChannelCache.Items.OrderBy(channel => channel.ChannelId)
                    .Select(channel =>
                    {
                        var (count, bytes, frame) = statistics.GetValueOrDefault(channel.ChannelId, (0, 0, 0));
                        return new { channelId = channel.ChannelId, alias = channel.Alias, description = channel.Description, samples = channel.Samples,
                            variableCount = count, variableBytes = bytes, frameBytes = frame,
                            frameBytesIsUpperBound = frame > 0 && Settings.DeviceConfig.Mode == CommunicationMode.Serial };
                    }).ToArray();
            case "monitor_channel_add":
                return ChannelResult(MonitoringConfiguration.Add(args.Number("channelId"), args.Optional("alias"),
                    args.Optional("description"), args.OptionalNumber("samples")));
            case "monitor_channel_update":
                return ChannelResult(MonitoringConfiguration.Update(args.Number("channelId"), args.Optional("alias"),
                    args.Optional("description"), args.OptionalNumber("samples")));
            case "monitor_channel_delete":
                return new { channelId = args.Number("channelId"), moved = MonitoringConfiguration.Delete(args.Number("channelId")) };
            case "monitor_variable_assign":
                MonitoringConfiguration.Assign(args.Id(), args.Number("channelId"));
                return new { id = args.Id(), channelId = args.Number("channelId") };
            case "curve_list":
                return DockableRegistry.CurveMonitorDocuments.Values.Select(v => new { window = v.Id,
                    selected = v.CurvesLayout.CurvesSource.Items.Select(x => x.Id).ToArray(),
                    curves = v.CurvesLayout.CurvesSource.Items.Select(x =>
                        new { x.Id, channelId = x.Runtime.Symbol.ChannelId }).ToArray() }).ToArray();
            case "curve_create":
                return CreateWorkspaceWindow("curve", args.Optional("tab"));
            case "curve_display":
                var curve = DockableRegistry.CurveMonitorDocuments[args.Text("window")];
                if (curve.Contains(args.Id()) != args.Flag("visible")) curve.AddOrRemoveSymbol(args.Id());
                break;
            case "device_connect":
                if (!State.CanConnectDevice) throw new InvalidOperationException("Cannot connect to the device in the current state.");
                await ConnectDeviceAsync();
                break;
            case "device_disconnect":
                await XcpService.DisconnectAsync();
                break;
            case "monitor_start":
            case "monitor_stop":
                await SetMonitoringAsync(operation == "monitor_start", OperationSource.Mcp);
                break;
            case "monitor_samples":
                var variable = MonitoringConfiguration.GetVariable(args.Id());
                var lookup = SymbolRuntimeService.MonitorSymbolRuntimesSource.Lookup(variable.Id);
                string?[] samples = [];
                if (lookup.HasValue)
                {
                    var runtime = lookup.Value;
                    int end = runtime.SampleHistory.Count;
                    int count = Math.Min(end, Math.Clamp(args.Number("limit"), 1, 2048));
                    samples = Enumerable.Range(end - count, count).Select(runtime.FormatHistoryValue).ToArray();
                }
                return new { id = variable.Id, channelId = variable.ChannelId, count = samples.Length, samples };
            case "monitor_export":
                return await DataSaveService.ExportMonitorAsync();
            default: return await InvokeProjectToolAsync(operation, args, token);
        }
        return new { status = "ok" };
    }

    private static object ChannelResult(MonitorChannel channel) =>
        new { channelId = channel.ChannelId, alias = channel.Alias, description = channel.Description, samples = channel.Samples };

    private static object SearchSymbols(string query, int offset, int limit)
    {
        return SymbolSelectionService.BuildRows(CurrentProject.Firmware)
            .Where(row => row.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                row.SourceFileName.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Skip(Math.Max(0, offset)).Take(Math.Clamp(limit, 1, 200))
            .Select(row => new { source = row.Root.SourceKey, root = row.Root.Name, address = row.Root.Address,
                path = row.Path, row.Name, row.TypeName, row.AddressHex, row.CanAdd }).ToArray();
    }

    private static UserSymbolInfo AddVariable(string source, string root, uint address, string path, bool calibration)
    {
        var matches = CurrentProject.Firmware.Symbols.Items.Where(r => r.SourceKey == source &&
            r.Name == root && r.Address == address).Take(2).ToArray();
        if (matches.Length != 1) throw new InvalidOperationException("No unique root symbol match. Run symbol_search again.");
        var symbol = matches[0];
        ulong resolved = address;
        if (path.Length != 0)
        {
            var image = FirmwareSymbolService.FindImage(CurrentProject.Firmware, symbol);
            if (image == null || symbol.Definition == null) throw new InvalidOperationException("Missing type snapshot.");
            var member = AccessPathResolver.ResolveObject(image, symbol.Definition, path);
            if (member.Status != AccessStatus.Verified) throw new ArgumentException(member.Reason);
            resolved = member.Address;
        }
        var row = new SymbolTableEntry(symbol, path, root + path, "", resolved, null);
        return SymbolSelectionService.AddConfiguredSymbol(row, calibration);
    }

    internal static async Task ConnectDeviceAsync()
    {
        await XcpService.ConnectAsync();
        foreach (var runtime in SymbolRuntimeService.CalibrateSymbolRuntimesSource.Items)
            runtime.ResetDeviceValue();
    }

    internal static async Task SetMonitoringAsync(bool start, OperationSource source)
    {
        var client = XcpService.Client ?? throw new InvalidOperationException(source == OperationSource.Mcp
            ? "Device disconnected. Call device_connect first." : Strings.NoDeviceConnection);
        if (start ? !State.CanStartMonitor : !State.CanStopMonitor)
            throw new InvalidOperationException(source == OperationSource.Mcp
                ? (start ? "Cannot start monitoring in the current state." : "Cannot stop monitoring in the current state.")
                : start ? Strings.CannotStartMonitoringNow : Strings.CannotStopMonitoringNow);
        using var transition = MonitoringConfiguration.BeginOperation();
        string operation = start ? "monitor_start" : "monitor_stop";
        try
        {
            if (start)
            {
                if (FirmwareImportCoordinator.Instance.IsBusy)
                    throw new InvalidOperationException(source == OperationSource.Mcp ? "Wait for firmware parsing to finish." : Strings.WaitForParsing);
                await client.StartDaq(SymbolRuntimeService.MonitorSymbolRuntimesSource.Items.ToArray());
            }
            else await client.StopDaq();
            DesktopAccess.Audit(source, operation, "ok").Information(Strings.LogMonitoringChanged);
        }
        catch (Exception ex)
        {
            if (source == OperationSource.Ui) DesktopAccess.Audit(source, operation, "failed").Warning(Strings.LogMonitoringChangeFailed, ex.Message);
            throw;
        }
    }
}

internal static class PipeArguments
{
    public static string Text(this JsonElement args, string name) =>
        args.GetProperty(name).GetString() ?? throw new ArgumentException(name);
    public static string? Optional(this JsonElement args, string name) =>
        args.TryGetProperty(name, out var value) ? value.GetString() : null;
    public static bool Flag(this JsonElement args, string name) => args.GetProperty(name).GetBoolean();
    public static int Number(this JsonElement args, string name) => args.GetProperty(name).GetInt32();
    public static int? OptionalNumber(this JsonElement args, string name) =>
        args.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetInt32() : null;
    public static Guid Id(this JsonElement args) => args.GetProperty("id").GetGuid();
}
