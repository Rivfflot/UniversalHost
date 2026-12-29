using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UniversalHost.Models.Symbols;
using UniversalHost.Services.Communication;
using UniversalHost.FirmwareSymbols;

namespace UniversalHost.Services;

internal static class CalibrationUpload
{
    public static async Task RunAsync(IEnumerable<CalibrateSymbolRuntime> symbols)
    {
        // 等待设备响应期间，界面仍可增删变量。
        var items = symbols.ToArray();
        int uploaded = 0;

        void ShowFailure(int failed, string reason, NotificationType type)
        {
            var summary = Strings.UploadSummary(uploaded, failed, items.Length - uploaded - failed);
            NotificationService.Show(Strings.CalibrationUploadFailed, $"{summary}\n{reason}", type);
        }

        if (items.Length == 0)
        {
            ShowFailure(0, Strings.NoVariablesToUpload, NotificationType.Warning);
            return;
        }

        var unknown = items.Where(item => item.Symbol.DataType == ScalarType.Unknown).ToArray();
        if (unknown.Length > 0)
        {
            var names = string.Join(", ", unknown.Select(item => $"{item.Symbol.Name}({item.Symbol.Alias})"));
            ShowFailure(unknown.Length, Strings.VariablesWithUnknownType(unknown.Length, names), NotificationType.Warning);
            return;
        }

        var client = XcpService.Client;
        if (client == null)
        {
            ShowFailure(0, Strings.DeviceDisconnected, NotificationType.Error);
            return;
        }

        foreach (var item in items)
        {
            try
            {
                await client.UploadSymbol(item);
                uploaded++;
            }
            catch (Exception ex)
            {
                ShowFailure(1, ex.Message, NotificationType.Error);
                return;
            }
        }
        NotificationService.Show(Strings.CalibrationUploadComplete,
            Strings.UploadSummary(uploaded, 0, 0), NotificationType.Success);
    }
}
