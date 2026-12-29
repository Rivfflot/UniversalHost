using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UniversalHost.Models.Symbols;
using UniversalHost.Services.Communication;
using UniversalHost.Services.Logging;
using UniversalHost.FirmwareSymbols;

namespace UniversalHost.Services;

internal sealed record CalibrationDownloadRequest(
    IReadOnlyList<CalibrateSymbolRuntime> Symbols,
    OperationSource Source,
    IReadOnlyDictionary<Guid, string>? Values = null,
    CalibrationDownload? Progress = null,
    Action<Guid, bool>? TrackWrite = null);

internal readonly record struct CalibrationResult(int Written, string? Error = null);

internal sealed class CalibrationDownload(int total)
{
    public int Written { get; set; }
    public int Unchanged { get; set; }
    public int Failed { get; set; }
    private string Summary => Strings.DownloadSummary(Written, Unchanged, Failed,
        total - Written - Unchanged - Failed);

    public static async Task RunAsync(IEnumerable<CalibrateSymbolRuntime> symbols)
    {
        var items = symbols.Where(item => !string.IsNullOrWhiteSpace(item.ValueString)).ToArray();
        var progress = new CalibrationDownload(items.Length);
        if (items.Length == 0)
        {
            NotificationService.Show(Strings.CalibrationDownloadFailed,
                $"{progress.Summary}\n{Strings.NoVariablesToDownload}", NotificationType.Warning);
            return;
        }

        var unknown = items.Where(item => item.Symbol.DataType == ScalarType.Unknown).ToArray();
        if (unknown.Length > 0)
        {
            progress.Failed = unknown.Length;
            var names = string.Join(", ", unknown.Select(item => $"{item.Symbol.Name}({item.Symbol.Alias})"));
            NotificationService.Show(Strings.CalibrationError,
                $"{progress.Summary}\n{Strings.UnknownVariableType(names)}", NotificationType.Warning);
            return;
        }

        try
        {
            var client = XcpService.Client ?? throw new InvalidOperationException(Strings.DeviceDisconnected);
            var result = await client.DownloadSymbolsAsync(new(items, OperationSource.Ui, Progress: progress));
            if (result.Error != null)
            {
                NotificationService.Show(Strings.CalibrationError, $"{progress.Summary}\n{result.Error}", NotificationType.Warning);
                return;
            }
        }
        catch (Exception ex)
        {
            NotificationService.Show(Strings.CalibrationError, $"{progress.Summary}\n{ex.Message}", NotificationType.Error);
            return;
        }
        NotificationService.Show(Strings.CalibrationComplete, progress.Summary, NotificationType.Success);
    }
}
