using DynamicData;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Reactive.Linq;
using System.Threading;
using UniversalHost.Models.ProjectConfiguration;

namespace UniversalHost.Services.ProjectFiles;

[Flags]
internal enum ProjectPart
{
    General = 1,
    Firmware = 2,
    Monitoring = 4,
    Calibration = 8,
    All = General | Firmware | Monitoring | Calibration
}

internal static class AppSettingsReactiveObjectExtensions
{
    internal static IDisposable SubscribeToAllChanges(
        this ProjectData root, Action<ProjectPart> markChanged, Action save)
    {
        // 忽略订阅时同步发出的集合快照。先记录变化，再防抖，以便手动保存立即看到所有修改。
        var initialized = false;
        var subscription = Observable.Merge(GetAllChanges(root))
            .Where(_ => Volatile.Read(ref initialized))
            .Do(markChanged)
            .Throttle(TimeSpan.FromSeconds(1))
            .Subscribe(_ => save());
        Volatile.Write(ref initialized, true);
        return subscription;
    }

    private static IEnumerable<IObservable<ProjectPart>> GetAllChanges(ProjectData project)
    {
        var settings = project.General;
        yield return project.Firmware.Changed.Select(_ => ProjectPart.Firmware);
        yield return ObserveCache(project.Calibration.CalibratedSymbols, ProjectPart.Calibration);
        yield return project.Monitoring.Committed.Select(_ => ProjectPart.Monitoring);

        yield return settings.DeviceConfig.SymbolFilePaths.Connect().Select(_ => ProjectPart.General);
        yield return ObserveCache(settings.UserCommandConfig.UserCommands, ProjectPart.General);
        ReactiveObject[] sections = [settings, settings.DeviceConfig, settings.UdpConfig, settings.SerialConfig,
            settings.IapConfig, settings.LogConfig, settings.McpPermissions, settings.UserCommandConfig];
        foreach (var section in sections)
            yield return section.Changed.Select(_ => ProjectPart.General);
    }

    // 集合变更和成员变更共用一次连接，移除成员时由 MergeMany 释放订阅。
    private static IObservable<ProjectPart> ObserveCache<T, TKey>(ISourceCache<T, TKey> cache, ProjectPart part)
        where T : ReactiveObject
        where TKey : notnull =>
        cache.Connect().Publish(changes => Observable.Merge(
            changes.Select(_ => part),
            changes.MergeMany(item => item.Changed.Select(_ => part))));
}
