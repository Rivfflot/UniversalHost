using ReactiveUI;
using ReactiveUI.SourceGenerators;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UniversalHost.Local;
using UniversalHost.Services;
using UniversalHost.Services.Logging;

namespace UniversalHost.ViewModels.Documents;

public partial class StartPageViewModel : ReactiveObject
{
    private const int Limit = 8;
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    [Reactive] private string[] _recentProjects = [];

    internal async Task LoadAsync()
    {
        var paths = await LocalUserFiles.LoadRecentProjectsAsync();
        RecentProjects = paths.Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
            .Distinct(PathComparer).Take(Limit).ToArray();
    }

    internal async Task RecordAsync(string path)
    {
        RecentProjects = RecentProjects.Prepend(Path.GetFullPath(path)).Distinct(PathComparer).Take(Limit).ToArray();
        await SaveAsync();
    }

    [ReactiveCommand]
    private async Task RemoveRecentProjectAsync(string path)
    {
        RecentProjects = RecentProjects.Where(item => !PathComparer.Equals(item, path)).ToArray();
        await SaveAsync();
    }

    private readonly SemaphoreSlim _saveLock = new(1, 1);

    private async Task SaveAsync()
    {
        await _saveLock.WaitAsync();
        try
        {
            await LocalUserFiles.SaveRecentProjectsAsync(RecentProjects);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            OperationContext.Ui("recent_projects", "failed", LogModule.Project)
                .Warning(Strings.LogRecentProjectsFailed, ex.Message);
        }
        finally
        {
            _saveLock.Release();
        }
    }
}
