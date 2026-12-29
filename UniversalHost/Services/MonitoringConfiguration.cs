using DynamicData;
using System;
using System.Collections.Generic;
using System.Linq;
using UniversalHost.Models;
using UniversalHost.Models.Communication;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services.ProjectFiles;
using UniversalHost.Models.Symbols;

namespace UniversalHost.Services;

internal static class MonitoringConfiguration
{
    internal static MonitorConfig Current => ProjectSaveService.Instance.Settings.MonitorConfig;

    internal static IDisposable BeginOperation()
    {
        var state = GlobalStatus.Instance;
        if (state.IsMonitorBusy)
            throw new InvalidOperationException(Strings.WaitForTheCurrentMonitoringOperation);
        state.IsMonitorBusy = true;
        return System.Reactive.Disposables.Disposable.Create(() => state.IsMonitorBusy = false);
    }

    internal static void EnsureEditable()
    {
        FirmwareSymbolService.EnsureSymbolEditable();
        if (FirmwareImportCoordinator.Instance.IsBusy)
            throw new InvalidOperationException(Strings.WaitForParsing);
    }

    internal static void Edit(Action action)
    {
        EnsureEditable();
        Current.Edit(action);
    }

    private static ushort ValidateId(int id) => id is >= 0 and <= ushort.MaxValue
        ? (ushort)id : throw new ArgumentException(Strings.ChannelIDIsOutsideTheRange(id, ushort.MaxValue));

    private static int ValidateSamples(int samples) => samples is >= 1 and <= ProjectMetadata.MaximumMonitorSamples
        ? samples : throw new ArgumentException(Strings.HistoryLengthIsOutsideTheRange(samples, ProjectMetadata.MaximumMonitorSamples));

    internal static MonitorChannel GetChannel(int id)
    {
        var channel = Current.Channels.Lookup(ValidateId(id));
        return channel.HasValue ? channel.Value : throw new ArgumentException(Strings.ChannelDoesNotExist(id));
    }

    internal static MonitorChannel Add(int id, string? alias = null, string? description = null, int? samples = null)
    {
        var channel = new MonitorChannel
        {
            ChannelId = ValidateId(id),
            Alias = alias ?? "",
            Description = description ?? "",
            Samples = ValidateSamples(samples ?? ProjectMetadata.DefaultMonitorSamples)
        };
        Edit(() =>
        {
            if (Current.Channels.Lookup(channel.ChannelId).HasValue)
                throw new ArgumentException(Strings.ChannelAlreadyExists(id));
            Current.Channels.AddOrUpdate(channel);
        });
        return channel;
    }

    internal static MonitorChannel Update(int id, string? alias = null, string? description = null, int? samples = null)
    {
        var channel = GetChannel(id);
        if (samples.HasValue) ValidateSamples(samples.Value);
        Edit(() =>
        {
            if (alias != null) channel.Alias = alias;
            if (description != null) channel.Description = description;
            if (samples.HasValue) channel.Samples = samples.Value;
        });
        return channel;
    }

    internal static Guid[] Delete(int id)
    {
        if (id == 0) throw new ArgumentException(Strings.CannotRemoveChannel0);
        var channel = GetChannel(id);
        List<Guid> moved = [];
        Edit(() =>
        {
            foreach (var symbol in Current.MonitoredSymbols.Items)
            {
                if (symbol.ChannelId != channel.ChannelId) continue;
                moved.Add(symbol.Id);
                symbol.IsMonitored = false;
                symbol.ChannelId = 0;
            }
            Current.Channels.RemoveKey(channel.ChannelId);
        });
        return moved.ToArray();
    }

    internal static MonitorSymbolInfo GetVariable(Guid id)
    {
        var symbol = Current.MonitoredSymbols.Lookup(id);
        return symbol.HasValue ? symbol.Value : throw new ArgumentException(Strings.MonitoredVariableNotFound(id));
    }

    internal static void Assign(Guid id, int channelId) =>
        Edit(() => GetVariable(id).ChannelId = GetChannel(channelId).ChannelId);

    internal static void SetEnabled(IEnumerable<MonitorSymbolInfo> symbols, bool enabled) =>
        Edit(() =>
        {
            foreach (var symbol in symbols)
                symbol.IsMonitored = enabled;
        });

    internal static void AddVariable(MonitorSymbolInfo symbol) => Edit(() =>
    {
        symbol.ChannelId = 0;
        symbol.IsMonitored = true;
        Current.MonitoredSymbols.AddOrUpdate(symbol);
    });

    internal static Func<MonitorSymbolInfo, bool> VariableFilter(int? channelId, string? query)
    {
        var search = UserSymbolInfo.CreateUserSymbolInfoSearchFilter(query);
        return symbol => (channelId == null || symbol.ChannelId == channelId) && search(symbol);
    }

    internal static Dictionary<ushort, (int Count, int VariableBytes, int FrameBytes)> StatisticsByChannel()
    {
        var settings = ProjectSaveService.Instance.Settings;
        bool serial = settings.DeviceConfig.Mode == CommunicationMode.Serial;
        return settings.MonitorConfig.MonitoredSymbols.Items.Where(symbol => symbol.IsMonitored)
            .GroupBy(symbol => symbol.ChannelId).ToDictionary(group => group.Key,
                group => XcpDaqLayout.Measure(group.Select(symbol => symbol.ValueWidth), serial));
    }
}
