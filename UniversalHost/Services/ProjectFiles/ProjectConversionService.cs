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
        LogService.ForModule(LogModule.Project).Information("开始转换工程格式 {FromVersion} → {ToVersion}: {ProjectPath}",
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

        LogService.ForModule(LogModule.Project).Information("工程转换完成，原文件备份: {BackupPath}", result.BackupPath);
        if (result.RemovedSymbols.Count > 0)
            LogService.ForModule(LogModule.Project).Warning("工程转换删除 {Count} 个无法匹配的变量: {RemovedSymbols}",
                result.RemovedSymbols.Count, string.Join(Environment.NewLine,
                    result.RemovedSymbols.Select(item => $"{item.Group}: {item.Name} ({item.Source})，{item.Reason}")));
        return result;
    }
}
