using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UniversalHost.Models;
using UniversalHost.Services.Communication;
using UniversalHost.Symbols;

namespace UniversalHost.Services;

internal sealed class CalibrationDownload(int total)
{
    public int Written { get; set; }
    public int Unchanged { get; set; }
    public int Failed { get; set; }
    private string Summary => Strings.DownloadSummary(Written, Unchanged, Failed,
        total - Written - Unchanged - Failed);

    public static async Task RunAsync(IEnumerable<SymbolRuntime> symbols)
    {
        var items = symbols.ToArray();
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
            await client.DownloadSymbols(items, progress);
        }
        catch (Exception ex)
        {
            NotificationService.Show(Strings.CalibrationError, $"{progress.Summary}\n{ex.Message}", NotificationType.Error);
            return;
        }
        NotificationService.Show(Strings.CalibrationComplete, progress.Summary, NotificationType.Success);
    }
}
