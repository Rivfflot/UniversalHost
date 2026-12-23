using ReactiveUI;
using ReactiveUI.SourceGenerators;
using UniversalHost.Models;
using UniversalHost.Models.ProjectConfiguration;

namespace UniversalHost.ViewModels.Tools;

public partial class MonitorChannelRow : ReactiveObject
{
    public MonitorChannel? Channel { get; }

    internal MonitorChannelRow(MonitorChannel? channel)
    {
        Channel = channel;
        _pendingSamples = channel?.Samples;
        _appliedSamples = _pendingSamples;
    }

    public ushort ChannelId => Channel?.ChannelId ?? 0;
    public ushort? FilterId => Channel?.ChannelId;
    public string Label => Channel?.Label ?? Strings.AllChannels;
    internal void RefreshLabel() => this.RaisePropertyChanged(nameof(Label));
    public bool CanDelete => ChannelId != 0;

    private decimal? _appliedSamples;
    [Reactive] private decimal? _pendingSamples;
    [Reactive] private int _variableCount;
    [Reactive] private int _variableBytes;
    [Reactive] private string _frameBytes = "0";
    [Reactive] private bool _confirmDelete;

    internal void Refresh((int Count, int VariableBytes, int FrameBytes) statistics, bool serial)
    {
        if (Channel == null) return;
        this.RaisePropertyChanged(nameof(Label));
        if (_appliedSamples != Channel.Samples)
        {
            _appliedSamples = Channel.Samples;
            PendingSamples = Channel.Samples;
        }
        VariableCount = statistics.Count;
        VariableBytes = statistics.VariableBytes;
        FrameBytes = statistics.FrameBytes switch
        {
            0 => "0",
            var bytes => serial ? $"≤{bytes}" : $"{bytes}"
        };
    }
}
