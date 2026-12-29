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
internal enum MonitorConfigChange
{
    Settings = 1,
    Acquisition = 2,
    Capacity = 4,
    Channels = 8
}

public class MonitorConfig : ReactiveObject
{
    private int _editDepth;
    private MonitorConfigChange _pendingChanges;
    [JsonIgnore] internal object SyncRoot { get; } = new();
    private readonly Subject<MonitorConfigChange> _committed = new();
    internal IObservable<MonitorConfigChange> Committed => _committed;

    [JsonIgnore]
    public SourceCache<MonitorChannel, ushort> Channels { get; } = new(channel => channel.ChannelId);

    [JsonRequired, JsonPropertyName("Channels")]
    public List<MonitorChannel> ChannelsStorage
    {
        get => Channels.Items.OrderBy(channel => channel.ChannelId).ToList();
        set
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
            Channels.Edit(cache =>
            {
                cache.Clear();
                cache.AddOrUpdate(value);
            });
        }
    }

    public MonitorConfig()
    {
        Channels.AddOrUpdate(new MonitorChannel { ChannelId = 0 });
        Channels.Connect().Subscribe(_ => Track(MonitorConfigChange.Channels));
        Channels.Connect().MergeMany(channel => channel.Changed)
            .Subscribe(change => Track(change.PropertyName == nameof(MonitorChannel.Samples)
                ? MonitorConfigChange.Capacity : MonitorConfigChange.Channels));
        MonitoredSymbols.Connect().Subscribe(_ => Track(MonitorConfigChange.Acquisition));
        MonitoredSymbols.Connect().MergeMany(symbol => symbol.Changed)
            .Subscribe(change => Track(change.PropertyName is nameof(MonitorSymbolInfo.IsMonitored) or nameof(MonitorSymbolInfo.ChannelId)
                || UserSymbolInfo.AffectsLayout(change.PropertyName)
                ? MonitorConfigChange.Acquisition : MonitorConfigChange.Settings));
    }

    internal int ResetMissingChannelAssignments()
    {
        int count = 0;
        foreach (var symbol in MonitoredSymbols.Items)
        {
            if (Channels.Lookup(symbol.ChannelId).HasValue) continue;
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

    private void Track(MonitorConfigChange change)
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

    [JsonIgnore]
    public SourceCache<MonitorSymbolInfo, Guid> MonitoredSymbols { get; } =
                                                 new SourceCache<MonitorSymbolInfo, Guid>(x => x.Id);
    [JsonPropertyName("MonitoredSymbols")] // 确保 JSON 中的名称保持不变
    public List<MonitorSymbolInfo> MonitoredSymbolsStorage
    {
        get => MonitoredSymbols.Items.ToList(); // 保存时
        set//读取
        {
            MonitoredSymbols.Edit(updater =>
            {
                updater.Clear();

                if (value is null)
                    return;

                updater.AddOrUpdate(value);
            });
        }
    }
    public int RemoveDuplicateSymbols() => MonitoredSymbols.RemoveDuplicatesByAccess();
}

public partial class CalibrateConfig : ReactiveObject
{
    [JsonIgnore]
    public SourceCache<CalibrateSymbolInfo, Guid> CalibratedSymbols { get; } =
                                                 new SourceCache<CalibrateSymbolInfo, Guid>(x => x.Id);
    [JsonPropertyName("CalibratedSymbols")] // 确保 JSON 中的名称保持不变
    public List<CalibrateSymbolInfo> CalibratedSymbolsStorage
    {
        get => CalibratedSymbols.Items.ToList(); // 保存时
        set//读取
        {
            CalibratedSymbols.Edit(updater =>
            {
                updater.Clear();

                if (value is null)
                    return;

                updater.AddOrUpdate(value);
            });
        }
    }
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
