using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using UniversalHost.Models;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services.Communication;
using UniversalHost.Services.Logging;
using UniversalHost.Services.ProjectFiles;

namespace UniversalHost.Services.Mcp;

internal sealed partial class DesktopOperations
{
    private sealed record Target(ProjectSettings Project, string Path, object Symbols, long Connection, string Communication)
    {
        public static Target Capture() => new(Settings, ProjectSaveService.Instance.ProjectFilePath,
            Settings.DeviceConfig.FirmwareSnapshots, CommunicationSessionCoordinator.ConnectionGeneration,
            JsonSerializer.Serialize(new { Settings.DeviceConfig.Mode, Settings.DeviceConfig.DeviceID,
                Settings.SerialConfig, Settings.UdpConfig }));

        public void Check()
        {
            if (!State.IsProjectOpened || this != Capture())
                throw new InvalidOperationException("工程、设备连接、通信设置或符号已变化，请重新预览");
        }
    }

    private sealed record PreviewValue(SymbolRuntime Runtime, double? Min, double? Max, string OldValue);
    private sealed record CalibrationPreview(Target Target, Dictionary<Guid, string> Values, Dictionary<Guid, PreviewValue> Items);
    private readonly Dictionary<Guid, CalibrationPreview> _calibration = [];

    private static Guid Remember<T>(Dictionary<Guid, T> store, T value)
    {
        if (store.Count >= 64) store.Remove(store.Keys.First());
        var id = Guid.NewGuid();
        store.Add(id, value);
        return id;
    }

    private static XcpClient Connected => State.IsConnected && XcpService.Client is { } client
        ? client : throw new InvalidOperationException("未连接设备");

    private object PreviewCalibration(Dictionary<Guid, string> values)
    {
        if (values.Count == 0) throw new ArgumentException("请选择标定变量");
        var client = Connected;
        var runtimes = values.Keys.Select(id => SymbolRuntimeService.CalibrateSymbolRuntimesSource.KeyValues[id]).ToArray();
        var batch = CalibrationPreflight.Prepare(Settings.DeviceConfig, runtimes, client.CalculateByteLen(1),
            client.DeviceStatus.ConnectRes.IsLittleEndian, values);
        var preview = Remember(_calibration, new CalibrationPreview(Target.Capture(), values,
            batch.ToDictionary(x => x.Runtime.Symbol.Id, x => new PreviewValue(x.Runtime, x.Runtime.Symbol.MinValue, x.Runtime.Symbol.MaxValue, x.OldValue))));
        return new { preview, variables = batch.Select(x => new { x.Runtime.Symbol.Id, x.Runtime.Symbol.Name,
            x.Address, x.NewValue, x.OldValue, x.Runtime.Symbol.MinValue, x.Runtime.Symbol.MaxValue }).ToArray() };
    }

    private async Task<object> CommitCalibrationAsync(Guid preview)
    {
        if (!Settings.McpPermissions.WriteCalibration) throw new InvalidOperationException("缺少权限：标定 · 允许下发");
        if (!_calibration.Remove(preview, out var request)) throw new InvalidOperationException("预览无效，请重新预览");
        var client = Connected;
        request.Target.Check();
        foreach (var item in request.Items.Values)
        {
            var runtime = item.Runtime;
            var symbol = runtime.Symbol;
            if (!SymbolRuntimeService.CalibrateSymbolRuntimesSource.KeyValues.TryGetValue(symbol.Id, out var now)
                || now != runtime || !runtime.LayoutMatches || symbol.MinValue != item.Min || symbol.MaxValue != item.Max ||
                runtime.ValueToStringWithoutUpdate() != item.OldValue)
                throw new InvalidOperationException($"{symbol.Name} 的符号、上下限或读回值已变化，请重新预览");
        }

        List<Guid> confirmed = [];
        Guid? uncertain = null;
        try
        {
            int written = await client.DownloadSymbols(request.Items.Values.Select(i => i.Runtime), request.Values, (id, acknowledged) =>
            {
                uncertain = acknowledged ? null : id;
                if (acknowledged) confirmed.Add(id);
            });
            return new { status = "ok", written, confirmed, unchanged = request.Values.Keys.Except(confirmed).ToArray() };
        }
        catch (Exception ex) when (confirmed.Count != 0 || uncertain.HasValue)
        {
            return new { status = "partial", confirmed, uncertain, reason = ex.Message,
                notExecuted = request.Values.Keys.Where(id => !confirmed.Contains(id) && id != uncertain).ToArray() };
        }
    }

    private static void SetLimits(Guid id, double min, double max)
    {
        if (!Settings.McpPermissions.EditLimits) throw new InvalidOperationException("缺少权限：标定 · 允许修改上下限");
        if (!double.IsFinite(min) || !double.IsFinite(max) || min > max)
            throw new ArgumentException("需要有效的上下限，且下限不能超过上限");
        var s = Settings.CalibrateConfig.CalibratedSymbols.KeyValues[id];
        s.MinValue = min;
        s.MaxValue = max;
    }

    private async Task<object> StartFirmwareAsync(string? path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var iap = DockableRegistry.IapToolViewModel;
        if (iap.IsRunning || State.IsIapRunning)
            return new { status = "busy", message = "IAP 忙" };

        string firmwarePath = ResolveBinPath(path ?? Settings.IapConfig.IapFilePath);
        var run = iap.StartIapAsync(OperationSource.Mcp, path == null ? null : firmwarePath);
        if (run.IsCompleted) await run;
        return new { status = "submitted" };
    }

    private static string ResolveBinPath(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".bin", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请先在「在线升级」中选择 .bin 文件，或在调用时指定 .bin 路径");
        return ProjectFilePathService.ResolvePath(path, CurrentPath);
    }
}
