using System;
using System.Collections.Frozen;
using System.Linq;
using System.Text.Json;

namespace UniversalHost.Local;

internal enum DesktopOperation
{
    CurveCompare,
    CurveStyle,
    WindowSelect,
    CommandDisplay,
    WorkspaceReset,
    VariableCleanup,
    MonitorCapacity,
    ProjectOpen,
    ProjectNew,
    ProjectSave,
    ProjectSaveAs,
    DeviceSettings,
    DeviceUdp,
    DeviceSerial,
    SerialPorts,
    SymbolFiles,
    SymbolImport,
    SymbolRemove,
    SymbolReload,
    VariableRemove,
    VariableProperties,
    VariableBitAlias,
    WindowList,
    WindowCreate,
    WindowActivate,
    WindowRename,
    WindowClose,
    WindowDisplay,
    CurveSelect,
    CurveAutoScale,
    CalibrationPreview,
    CalibrationCommit,
    CalibrationLimits,
    CalibrationRead,
    CalibrationImport,
    CalibrationExport,
    IapStart,
    IapStatus,
    IapCancel,
    UserCommands,
    UserCommandExecute,
    FaultRecordUpload,
    LogQuery,
    LogExport,
    DesktopStatus,
    SymbolSearch,
    VariableAdd,
    VariableList,
    MonitorCollect,
    CurveList,
    CurveCreate,
    CurveDisplay,
    MonitorStart,
    MonitorStop,
    MonitorSamples,
    MonitorExport,
    DeviceConnect,
    DeviceDisconnect,
    MonitorChannelList,
    MonitorChannelAdd,
    MonitorChannelUpdate,
    MonitorChannelDelete,
    MonitorVariableAssign,
    CurveXAxisRange,
    WindowSetPosition,
    WindowSetSize,
}

internal static class DesktopOperationNames
{
    private static readonly FrozenDictionary<string, DesktopOperation> Operations =
        Enum.GetValues<DesktopOperation>().ToFrozenDictionary(Name, op => op, StringComparer.Ordinal);

    public static string Name(DesktopOperation op) => JsonNamingPolicy.SnakeCaseLower.ConvertName(op.ToString());
    public static DesktopOperation Parse(string name) => Operations.TryGetValue(name, out var operation)
        ? operation : throw new ArgumentException("Unknown desktop operation.");
}
