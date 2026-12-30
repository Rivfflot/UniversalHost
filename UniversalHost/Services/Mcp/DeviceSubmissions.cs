using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using UniversalHost.Models.Symbols;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services.Communication;
using UniversalHost.Services.Logging;
using UniversalHost.Services.ProjectFiles;

namespace UniversalHost.Services.Mcp;

internal sealed partial class DesktopOperations
{
    private sealed record Target(GeneralConfig Project, string Path, object Symbols, long Connection, string Communication)
    {
        public static Target Capture() => new(Settings, ProjectSaveService.Instance.ProjectFilePath,
            CurrentProject.Firmware.FirmwareSnapshots, CommunicationSessionCoordinator.ConnectionGeneration,
            JsonSerializer.Serialize(new { Settings.DeviceConfig.Mode, Settings.DeviceConfig.DeviceID,
                Settings.SerialConfig, Settings.UdpConfig }));

        public void Check()
        {
            if (!State.IsProjectOpened || this != Capture())
                throw new InvalidOperationException("The project, connection, communication settings or symbols changed. Run calibration_preview again.");
        }
    }

    private sealed record PreviewValue(CalibrateSymbolRuntime Runtime, double? Min, double? Max, string OldValue);
    private sealed record CalibrationPreview(Target Target, Dictionary<Guid, string> Values, Dictionary<Guid, PreviewValue> Items);
    private readonly Dictionary<Guid, CalibrationPreview> _calibration = [];

    private static Guid Remember<T>(Dictionary<Guid, T> store, T value)
    {
        if (store.Count >= 64) store.Remove(store.Keys.First());
        var id = Guid.NewGuid();
        store.Add(id, value);
        return id;
    }

    private static XcpClient RequireConnection(OperationSource source = OperationSource.Mcp) => State.IsConnected && XcpService.Client is { } client
        ? client : throw new InvalidOperationException(source == OperationSource.Mcp ? "Device disconnected. Call device_connect first." : Strings.NoDeviceConnection);

    private object PreviewCalibration(Dictionary<Guid, string> values)
    {
        if (values.Count == 0) throw new ArgumentException("Provide at least one calibration variable.");
        var client = RequireConnection();
        var runtimes = values.Keys.Select(id => SymbolRuntimeService.CalibrateSymbolRuntimesSource.KeyValues[id]).ToArray();
        var error = CalibrationPreflight.Prepare(CurrentProject.Firmware, new(runtimes, OperationSource.Mcp, values),
            client.CalculateByteLen(1), client.DeviceStatus.ConnectRes.IsLittleEndian, out var batch);
        if (error != null) throw new ArgumentException(error);
        var preview = Remember(_calibration, new CalibrationPreview(Target.Capture(), values,
            batch.ToDictionary(x => x.Runtime.Symbol.Id, x => new PreviewValue(x.Runtime, x.Runtime.Symbol.MinValue, x.Runtime.Symbol.MaxValue, x.OldValue))));
        return new { preview, variables = batch.Select(x => new { x.Runtime.Symbol.Id, x.Runtime.Symbol.Name,
            x.Address, x.NewValue, x.OldValue, x.Runtime.Symbol.MinValue, x.Runtime.Symbol.MaxValue }).ToArray() };
    }

    private async Task<object> CommitCalibrationAsync(Guid preview)
    {
        if (!Settings.McpPermissions.WriteCalibration) throw new InvalidOperationException("Permission required to write calibration values.");
        if (!_calibration.Remove(preview, out var request)) throw new InvalidOperationException("Invalid preview. Run calibration_preview again.");
        var client = RequireConnection();
        request.Target.Check();
        foreach (var item in request.Items.Values)
        {
            var runtime = item.Runtime;
            var symbol = runtime.Symbol;
            if (!SymbolRuntimeService.CalibrateSymbolRuntimesSource.KeyValues.TryGetValue(symbol.Id, out var now)
                || now != runtime || !runtime.LayoutMatches || symbol.MinValue != item.Min || symbol.MaxValue != item.Max ||
                runtime.ValueToStringWithoutUpdate() != item.OldValue)
                throw new InvalidOperationException($"The symbol, limits or readback changed for {symbol.Name}. Run calibration_preview again.");
        }

        List<Guid> confirmed = [];
        Guid? uncertain = null;
        try
        {
            var result = await client.DownloadSymbolsAsync(new(request.Items.Values.Select(i => i.Runtime).ToArray(),
                OperationSource.Mcp, request.Values, TrackWrite: (id, acknowledged) =>
                {
                    uncertain = acknowledged ? null : id;
                    if (acknowledged) confirmed.Add(id);
                }));
            if (result.Error != null) throw new ArgumentException(result.Error);
            return new { status = "ok", written = result.Written, confirmed, unchanged = request.Values.Keys.Except(confirmed).ToArray() };
        }
        catch (Exception ex) when (confirmed.Count != 0 || uncertain.HasValue)
        {
            return new { status = "partial", confirmed, uncertain, reason = ex.Message,
                notExecuted = request.Values.Keys.Where(id => !confirmed.Contains(id) && id != uncertain).ToArray() };
        }
    }

    private static void SetLimits(Guid id, double min, double max)
    {
        if (!Settings.McpPermissions.EditLimits) throw new InvalidOperationException("Permission required to edit calibration limits.");
        if (!double.IsFinite(min) || !double.IsFinite(max) || min > max)
            throw new ArgumentException("Limits must be finite with minimum less than or equal to maximum.");
        var s = CurrentProject.Calibration.CalibratedSymbols.KeyValues[id];
        s.MinValue = min;
        s.MaxValue = max;
    }

    private async Task<object> StartFirmwareAsync(string? path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var iap = DockableRegistry.IapToolViewModel;
        if (iap.IsRunning || State.IsIapRunning)
            return new { status = "busy", message = "A firmware upgrade is already running." };

        string firmwarePath = ResolveBinPath(path ?? Settings.IapConfig.IapFilePath);
        var run = iap.StartIapAsync(OperationSource.Mcp, path == null ? null : firmwarePath);
        if (run.IsCompleted) await run;
        return new { status = "submitted" };
    }

    private static string ResolveBinPath(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".bin", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Select a .bin file in the desktop app or provide its path to iap_start.");
        return ProjectFilePathService.ResolvePath(path, CurrentPath);
    }
}
