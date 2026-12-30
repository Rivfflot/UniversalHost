using DynamicData;
using ReactiveUI;
using ReactiveUI.SourceGenerators;
using System.Collections.Generic;
using System.Linq;
using UniversalHost.FirmwareSymbols;
using UniversalHost.Models.Symbols;
using UniversalHost.Services;

namespace UniversalHost.Models.ProjectConfiguration;

public sealed partial class FirmwareConfig : ReactiveObject
{
    public SourceList<SymbolInfo> Symbols { get; } = new();
    [Reactive] private List<FirmwareImage> _firmwareSnapshots = [];

    internal void RestoreFirmware(List<FirmwareImage> snapshots)
    {
        FirmwareSnapshots = snapshots;
        // 根符号只在固件快照中持久化；恢复内存列表不读取或重新解析固件。
        Symbols.Edit(list =>
        {
            list.Clear();
            list.AddRange(FirmwareSnapshots.SelectMany(FirmwareSymbolService.CreateRootSymbols));
        });
    }
}
