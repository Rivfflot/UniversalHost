using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UniversalHost.Models;
using UniversalHost.ProjectConverter;

namespace UniversalHost.Services.ProjectFiles;

internal static class ProjectConversionService
{
    public static async Task<ProjectConversionResult> ConvertAsync(string path, int fromVersion, CancellationToken token = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        LogService.ForModule(LogModule.Project).Information(Strings.LogConversionStarted,
            fromVersion, ProjectMetadata.CurrentFormatVersion, path);
        ProjectConversionResult result;
        try
        {
            result = await ProjectConversion.ConvertAsync(path, timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !token.IsCancellationRequested)
        {
            throw new TimeoutException(Strings.ProjectConversionTimeout);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidDataException(Strings.ConversionFailedOriginalFileRetained(ex.Message), ex);
        }

        LogService.ForModule(LogModule.Project).Information(Strings.LogConversionCompleted, result.BackupPath);
        if (result.RemovedSymbols.Count > 0)
            LogService.ForModule(LogModule.Project).Warning(Strings.LogConversionRemovals,
                result.RemovedSymbols.Count, string.Join(Environment.NewLine,
                    result.RemovedSymbols.Select(item => $"{item.Group}: {item.Name} ({item.Source})，{item.Reason}")));
        return result;
    }
}
