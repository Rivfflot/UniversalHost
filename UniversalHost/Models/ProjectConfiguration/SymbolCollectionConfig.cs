using DynamicData;
using ReactiveUI;
using ReactiveUI.SourceGenerators;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Text.Json.Serialization;
using UniversalHost.Models.Symbols;

namespace UniversalHost.Models.ProjectConfiguration;

public sealed partial class MonitorChannel : ReactiveObject
{
    [JsonRequired] public ushort ChannelId { get; init; }
    [Reactive] private string _alias = "";
    [Reactive] private string _description = "";
    [Reactive] private int _samples = ProjectMetadata.DefaultMonitorSamples;

    [JsonIgnore] public string Label => string.IsNullOrWhiteSpace(Alias) ? Strings.ChannelNumber(ChannelId) : Strings.ChannelAlias(ChannelId, Alias);
}

[Flags]
internal enum MonitoringConfigChange
{
    Settings = 1,
    Acquisition = 2,
    Capacity = 4,
    Channels = 8
}

public sealed class MonitoringConfig
{
    private int _editDepth;
    private MonitoringConfigChange _pendingChanges;
    internal object SyncRoot { get; } = new();
    private readonly Subject<MonitoringConfigChange> _committed = new();
    internal IObservable<MonitoringConfigChange> Committed => _committed;

    internal SourceCache<MonitorChannel, ushort> ChannelCache { get; } = new(channel => channel.ChannelId);
    internal SourceCache<MonitorSymbolInfo, Guid> SymbolCache { get; } = new(symbol => symbol.Id);

    [JsonRequired]
    public IReadOnlyCollection<MonitorChannel> Channels
    {
        get => ChannelCache.Items.OrderBy(channel => channel.ChannelId).ToArray();
        init
        {
            if (value is null || value.Any(channel => channel is null))
                throw new InvalidDataException(Strings.InvalidChannelList);
            var ids = new HashSet<ushort>();
            foreach (var channel in value)
            {
                if (!ids.Add(channel.ChannelId))
                    throw new InvalidDataException(Strings.DuplicateChannelID(channel.ChannelId));
                if (channel.Samples is < 1 or > ProjectMetadata.MaximumMonitorSamples)
                    throw new InvalidDataException(Strings.InvalidHistoryLengthForChannelExpected(channel.ChannelId, channel.Samples, ProjectMetadata.MaximumMonitorSamples));
            }
            if (!ids.Contains(0))
                throw new InvalidDataException(Strings.Channel0IsMissing);
            ChannelCache.Edit(cache =>
            {
                cache.Clear();
                cache.AddOrUpdate(value);
            });
        }
    }

    [JsonRequired]
    public IReadOnlyCollection<MonitorSymbolInfo> MonitoredSymbols
    {
        get => SymbolCache.Items;
        init => SymbolCache.AddOrUpdate(value ?? throw new InvalidDataException(Strings.InvalidMonitorVariable));
    }

    public MonitoringConfig()
    {
        ChannelCache.AddOrUpdate(new MonitorChannel { ChannelId = 0 });
        ChannelCache.Connect().Subscribe(_ => Track(MonitoringConfigChange.Channels));
        ChannelCache.Connect().MergeMany(channel => channel.Changed)
            .Subscribe(change => Track(change.PropertyName == nameof(MonitorChannel.Samples)
                ? MonitoringConfigChange.Capacity : MonitoringConfigChange.Channels));
        SymbolCache.Connect().Subscribe(_ => Track(MonitoringConfigChange.Acquisition));
        SymbolCache.Connect().MergeMany(symbol => symbol.Changed)
            .Subscribe(change => Track(change.PropertyName is nameof(MonitorSymbolInfo.IsMonitored) or nameof(MonitorSymbolInfo.ChannelId)
                || UserSymbolInfo.AffectsLayout(change.PropertyName)
                ? MonitoringConfigChange.Acquisition : MonitoringConfigChange.Settings));
    }

    internal int ResetMissingChannelAssignments()
    {
        int count = 0;
        foreach (var symbol in SymbolCache.Items)
        {
            if (ChannelCache.Lookup(symbol.ChannelId).HasValue) continue;
            symbol.ChannelId = 0;
            count++;
        }
        return count;
    }

    internal void Edit(Action action)
    {
        lock (SyncRoot)
        {
            _editDepth++;
            try { action(); }
            finally
            {
                if (--_editDepth == 0 && _pendingChanges != 0)
                    Commit();
            }
        }
    }

    private void Track(MonitoringConfigChange change)
    {
        _pendingChanges |= change;
        if (_editDepth == 0)
            Commit();
    }

    private void Commit()
    {
        var changes = _pendingChanges;
        _pendingChanges = 0;
        _committed.OnNext(changes);
    }

    public int RemoveDuplicateSymbols() => SymbolCache.RemoveDuplicatesByAccess();
}

public sealed class CalibrationConfig
{
    public SourceCache<CalibrateSymbolInfo, Guid> CalibratedSymbols { get; } =
                                                 new SourceCache<CalibrateSymbolInfo, Guid>(x => x.Id);

    public int RemoveDuplicateSymbols() => CalibratedSymbols.RemoveDuplicatesByAccess();
}

internal static class SymbolCollectionExtensions
{
    internal static int RemoveDuplicatesByAccess<TSymbol>(this SourceCache<TSymbol, Guid> symbols)
        where TSymbol : UserSymbolInfo
    {
        var duplicates = symbols.Items
            .GroupBy(x => (x.SourceKey,
                x.Definition?.LinkageName ?? x.RootName,
                x.Address, x.Mode, x.MemberPath, x.Offset, x.DataType, x.StorageBits))
            .SelectMany(g => g.Skip(1))
            .ToArray();
        symbols.Remove(duplicates);
        return duplicates.Length;
    }
}
