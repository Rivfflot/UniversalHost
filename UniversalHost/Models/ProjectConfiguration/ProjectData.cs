using ReactiveUI;
using ReactiveUI.SourceGenerators;
using UniversalHost.FirmwareSymbols;

namespace UniversalHost.Models.ProjectConfiguration;

// 四个分区分别对应工程中的四个 JSON 条目，按需独立读写。
public sealed class ProjectData
{
    public GeneralConfig General { get; init; } = new();
    public FirmwareConfig Firmware { get; } = new();
    public MonitoringConfig Monitoring { get; init; } = new();
    public CalibrationConfig Calibration { get; } = new();
}

public sealed partial class FirmwareConfig : ReactiveObject
{
    [Reactive] private FirmwareImage[] _firmwareSnapshots = [];
}
