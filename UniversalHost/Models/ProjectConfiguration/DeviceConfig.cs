using DynamicData;
using ReactiveUI;
using ReactiveUI.SourceGenerators;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace UniversalHost.Models.ProjectConfiguration;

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
