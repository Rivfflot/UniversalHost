# AGENTS.md

## 项目概况

- 本仓库是基于 Avalonia、ReactiveUI 和 Dock.Avalonia 的 C# 桌面上位机，目标框架为 .NET 10。
- 桌面应用位于 `UniversalHost/UniversalHost.csproj`，工程转换类库位于 `UniversalHost.ProjectConverter/`，解决方案文件为 `UniversalHost.slnx`。
- 面向用户的说明在根目录 `README.md`；版本号变更记录在根目录 `ChangeLog.md`。详细说明集中在 `docs/`：操作说明见 `docs/使用说明.md`，快捷键见 `docs/快捷键.md`，IAP 协议见 `docs/IAP协议.md`，故障录波格式见 `docs/故障录波结构体定义.md`。修改协议前，先查看对应 Markdown 文档以及相关协议实现。

## 代码结构

- `UniversalHost/Views/`：Avalonia XAML 界面及少量界面代码。
- `UniversalHost/ViewModels/`：ReactiveUI 视图模型；优先沿用现有绑定和 ReactiveUI 源代码生成器的模式。
- `UniversalHost/Services/`：通信、项目保存、符号运行时、日志和通知等服务。
- `UniversalHost/Models/`：项目设置、协议数据结构、符号和运行时模型。
- `UniversalHost.FirmwareSymbols/`：独立 .NET 10 固件解析类库，不依赖界面或应用设置。主程序和工程转换器通过 FirmwareParser.ParseAsync 在主程序后台线程解析固件。
- `UniversalHost.ProjectConverter/`：直接引用 UniversalHost.Localization 和 UniversalHost.FirmwareSymbols 的独立类库，按相邻格式版本逐步迁移；主程序检查版本后在后台线程调用 ProjectConversion.ConvertAsync，超时 30 秒时请求取消。格式契约在 `UniversalHost.ProjectConverter/ProjectMetadata.cs`，程序版本统一在 `build/Versions.props`。
- `tests/`：临时验证程序和固件样本，不加入 Git；验证后删除本次创建的测试程序及产物。
- 新功能应放在职责对应的目录中；避免把协议、业务流程或持久化逻辑塞进视图代码。

## 修改约定

- 不要给仓库、构建输出或发布产物添加 Windows 低完整性标签（Low Mandatory Level）；保持文件和目录原有的完整性级别。
- 保持 `Nullable` 启用，并遵循相邻文件已有的命名、格式和命名空间风格；新增依赖前先确认现有包不能满足需求。
- C# 文件的命名空间必须与所在文件夹层级对应，以项目的根命名空间为前缀，按顺序追加相对于项目目录的各级文件夹名。例如，`UniversalHost/Views/Controls/MarkdownDocumentView.cs` 的命名空间为 `UniversalHost.Views.Controls`。仓库根目录下的 `shared/` 及其子目录暂不受此约束。
- 界面耗时工作和通信使用异步流程，避免阻塞 UI 线程；遵循现有资源释放、取消和订阅清理方式。
- XCP/IAP 的帧格式、字节序、地址计算、CRC、超时、重试和阶段顺序都属于设备通信契约。修改前检查 `Models/Communication/XcpProtocol.cs`、`Models/Communication/IapProtocol.cs` 及 `Services/Communication/` 中对应实现，不要凭推测改变线上行为。
- 项目文件是 ZIP 容器，当前格式为 4，最低兼容含元数据的格式 1。低版本由工程转换类库逐步升级，格式 1 的符号迁移需要原固件，格式 2 到 3 只迁移监控配置，格式 3 到 4 按监控和标定列表分离变量属性并补齐缺失的标定步进设置。成功后原子替换并备份原文件；迁移实现见 `UniversalHost.ProjectConverter/Migrations/`。打开当前格式工程只恢复保存内容，不解析固件、不触发保存。
- 仅在版本号变更时更新根目录 `ChangeLog.md`，按版本号记录；不再记录逐日功能开发历史。
- `docs/使用说明.md` 和 `docs/快捷键.md` 面向不懂编程的上位机操作人员。只写操作前提、界面入口、操作步骤、结果及必要的异常处理，使用与界面一致的名称，保持简洁清晰；不要加入代码、协议、数据结构、算法或工程实现细节。功能操作变化时同步核对并更新这两份文档，技术细节另放开发或协议文档。

## 构建

在仓库根目录执行：

```powershell
dotnet build UniversalHost.slnx --configuration Debug
```

应用构建/发布仅需 .NET 10 SDK，主程序和 Agent 使用默认 .NET apphost，同级放置。默认多文件发布，共用 DLL 只保留一份。指定 `PublishSingleFile=true` 时各程序分别打包，非托管 DLL 与可执行文件同级。测试程序临时创建于 `tests/`，验证后删除，不纳入解决方案或 Git。

项目启用了 Avalonia 编译绑定，XAML 绑定修改应符合现有编译绑定要求。测试相关文件放在 `tests/` 内。发布时执行 `build/Verify-SymbolPackage.ps1`；跨主机打包 Unix 产物使用 `build/Package-Release.ps1` 保留可执行权限。静态架构检查不能替代对应平台运行验证。
