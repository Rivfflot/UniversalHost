using ReactiveUI.SourceGenerators;

namespace UniversalHost.Models.Symbols;

public sealed partial class MonitorSymbolInfo : UserSymbolInfo
{
    [Reactive] private bool _isMonitored = false;
    [Reactive] private ushort _channelId;
}
