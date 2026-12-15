using ReactiveUI;
using ReactiveUI.SourceGenerators;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UniversalHost.Local;
using UniversalHost.Services;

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
        try
        {
            await LocalUserFiles.SaveRecentProjectsAsync(RecentProjects);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            OperationContext.Ui("recent_projects", "failed", LogModule.Project)
                .Warning("无法更新最近工程列表 {Reason}", ex.Message);
        }
    }
}
