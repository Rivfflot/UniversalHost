using DynamicData;
using ReactiveUI;
using ReactiveUI.SourceGenerators;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace UniversalHost.Models.ProjectConfiguration;

public partial class GeneralConfig : ReactiveObject
{
    [Reactive] private McpPermissions _mcpPermissions = new();
    // 通用设置
    [Reactive] private DeviceConfig _deviceConfig = new();
    // UDP相关设置
    [Reactive] private UdpConfig _udpConfig = new();
    // 串口相关设置
    [Reactive] private SerialConfig _serialConfig = new();
    [Reactive] private UserCommandConfig _userCommandConfig = new();
    [Reactive] private IapConfig _iapConfig = new();
    [Reactive] private LogConfig _logConfig = new();
}

public partial class DeviceConfig : ReactiveObject
{
    [Reactive] private CommunicationMode _mode = CommunicationMode.UDP;
    [Reactive] private byte _deviceID = 0x00;
    [JsonIgnore] public SourceList<string> SymbolFilePaths { get; } = new();
    [JsonPropertyName("SymbolFilePaths")] // 确保 JSON 中的名称保持不变
    public List<string> SymbolFilePathsStorage
    {
        get => SymbolFilePaths.Items.ToList(); // 保存时：从 SourceList 转换到 List
        set // 读取时：用 List 的数据填充 SourceList
        {
            SymbolFilePaths.Edit(list =>
            {
                list.Clear();
                list.AddRange(value);
            });
        }
    }
}

public partial class LogConfig : ReactiveObject
{

    [Reactive] private bool _logEnabled = true;
    [Reactive] private bool _logWriteToFileEnabled = true;
    [Reactive] private Serilog.Events.LogEventLevel _logEventLevelSetting = Serilog.Events.LogEventLevel.Information;
}

public partial class McpPermissions : ReactiveObject
{
    [Reactive] private bool _startIap;
    [Reactive] private bool _writeCalibration;
    [Reactive] private bool _editLimits;
    [Reactive] private bool _runUserCommand;
}
