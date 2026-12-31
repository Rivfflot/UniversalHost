using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Avalonia;
using Dock.Model.Core;
using Dock.Model.ReactiveUI;
using Dock.Model.ReactiveUI.Controls;
using System;
using System.Collections.Generic;
using System.Linq;
using UniversalHost.Services;
using UniversalHost.ViewModels.Documents;
using UniversalHost.ViewModels.Tools;
namespace UniversalHost;

public class DockFactory : Factory
{
    internal const string RootTabId = "RootTabDock";

    public DockFactory()
    {
        HideToolsOnClose = true;
    }
    public override IRootDock CreateLayout() => CreateLayout(CreateTab());

    public StartPageViewModel StartPage { get; } = new();

    internal IRootDock CreateStartLayout() => CreateLayout(new Document
    {
        Id = "StartPage",
        Title = Strings.StartPage,
        CanClose = false,
        CanDrag = false,
        CanFloat = false,
        CanPin = false,
        Context = (object)StartPage
    });

    private IRootDock CreateLayout(IDockable defaultTab)
    {
        var tabDock = new DocumentDock
        {
            Id = RootTabId,
            VisibleDockables = CreateList<IDockable>(defaultTab),
            ActiveDockable = defaultTab,
            CanClose = false,
            CanFloat = false,
            CanCreateDocument = false,
            CanDrag = false,
            CanPin = false,
            CanDrop = false,
            CanDockAsDocument = false,
            CanCloseLastDockable = false,
            EmptyContent = null,
        };

        return new RootDock
        {
            VisibleDockables = CreateList<IDockable>
            (
                tabDock
            ),
            DefaultDockable = tabDock,
            ActiveDockable = defaultTab
        };
    }
    private DocumentDock CreateTab()
    {
        return new DocumentDock
        {
            // 允许接收单个窗口，禁止将整页拖入其他工作区。
            AllowedDockOperations = DockOperationMask.None,
            AllowedDropOperations = DockOperationMask.Fill,
            Id = Guid.NewGuid().ToString(),
            Title = Strings.Tab,
            VisibleDockables = CreateList<IDockable>(new DockDock
            {
                Title = "__placeholder__",
            }),
            ActiveDockable = null,
            LayoutMode = DocumentLayoutMode.Mdi,
            CanFloat = false,
            EmptyContent = null,
        };
    }
    public DocumentDock? CreateNewTab(IRootDock layout)
    {
        if (layout.DefaultDockable is not DocumentDock tabDock) return null;
        var newTab = CreateTab();
        AddDockable(tabDock, newTab);
        return newTab;
    }
    /// <summary>
    /// 打开面板时切换到工作区标签页，必要时创建工作区。
    /// </summary>
    /// <param name="layout">rootdock</param>
    /// <returns>输入错误或不存在为null。激活的或第一个TAB layout。</returns>
    public DocumentDock? ActivateWorkspaceTab(IRootDock layout)
    {
        if (layout.DefaultDockable is not DocumentDock tabDock) return null;
        if (tabDock.ActiveDockable is DocumentDock activeTab) return activeTab;

        var workspace = tabDock.VisibleDockables?.OfType<DocumentDock>().FirstOrDefault();
        if (workspace is null)
        {
            workspace = CreateTab();
            AddDockable(tabDock, workspace);
        }
        SetActiveDockable(workspace);
        return workspace;
    }

    public Document GetOrCreateGridMonitorDocument(string id)
    {
        return new Document
        {
            Id = id,
            Title = Strings.TableMonitor,
            CanClose = true,
            CanFloat = false,
            CanPin = true,
            MdiBounds = new DockRect(0, 0, 360, 240),
            // Context 仅供运行时绑定；转为 object，避免 Dock 生成器注册整个视图模型。
            Context = (object)DockableRegistry.GetOrCreateGridMonitorViewModel(id)
        };
    }
    public Document GetOrCreateCurveMonitorDocument(string id)
    {
        return new Document
        {
            Id = id,
            Title = Strings.CurveMonitor,
            CanClose = true,
            CanFloat = false,
            CanPin = true,
            MdiBounds = new DockRect(0, 0, 500, 400),
            Context = (object)DockableRegistry.GetOrCreateCurveMonitorViewModel(id)
        };
    }
    public Document GetOrCreateBitsMonitorDocument(string id)
    {
        return new Document
        {
            Id = id,
            Title = Strings.BitMonitor,
            CanClose = true,
            CanFloat = false,
            CanPin = true,
            MdiBounds = new DockRect(0, 0, 160, 360),
            MinWidth = 160,
            Context = (object)DockableRegistry.GetOrCreateBitsMonitorViewModel(id)
        };
    }
    public Document GetOrCreateGridCalibrateDocument(string id)
    {
        return new Document
        {
            Id = id,
            Title = Strings.CalibrationTable,
            CanClose = true,
            CanFloat = false,
            CanPin = true,
            MdiBounds = new DockRect(0, 0, 360, 240),
            Context = (object)DockableRegistry.GetOrCreateGridCalibrateViewModel(id)
        };
    }
    public Document GetOrCreateUserCommandDocument(string id)
    {
        return new Document
        {
            Id = id,
            Title = Strings.Commands,
            CanClose = true,
            CanFloat = false,
            CanPin = true,
            MdiBounds = new DockRect(0, 0, 200, 200),
            Context = (object)DockableRegistry.GetOrCreateUserCommandViewModel(id)
        };
    }
    private static Tool CreateSettingsTool()
    {
        return new Tool
        {
            Id = DockableRegistry.SettingsToolId,
            Title = Strings.Settings,
            CanClose = true,
            CanDrag = false,
            CanFloat = false,
            CanPin = false,
            Context = (object)SettingViewModel.Instance
        };
    }

    private static Tool CreateIapTool()
    {
        var tool = new Tool
        {
            Id = DockableRegistry.IapToolId,
            Title = Strings.FirmwareUpdate,
            CanClose = true,
            CanFloat = false,
            CanPin = true,
            MdiBounds = default,
            Context = (object)DockableRegistry.IapToolViewModel
        };
        ApplyToolSize(tool);
        return tool;
    }

    private static Tool CreateFaultRecordTool()
    {
        var tool = new Tool
        {
            Id = DockableRegistry.FaultRecordToolId,
            Title = Strings.FaultRecorder,
            CanClose = true,
            CanFloat = false,
            CanPin = true,
            MdiBounds = default,
            Context = (object)DockableRegistry.FaultRecordViewModel
        };
        ApplyToolSize(tool);
        return tool;
    }

    private static void ApplyToolSize(IDockable dockable)
    {
        if (dockable is not Tool tool) return;

        double minWidth;
        double height;
        switch (tool.Id)
        {
            case DockableRegistry.IapToolId:
                minWidth = 360;
                height = 135;
                break;
            case DockableRegistry.FaultRecordToolId:
                minWidth = 260;
                height = 100;
                break;
            default:
                return;
        }

        // 固定工具的尺寸由当前界面决定，工程只保留位置和可用的宽度。
        var bounds = tool.MdiBounds;
        tool.MinWidth = minWidth;
        tool.MinHeight = height;
        tool.MaxHeight = height;
        tool.MdiBounds = new DockRect(bounds.X, bounds.Y, Math.Max(bounds.Width, minWidth), height);
    }

    internal static string? FixedTitle(string? id) => id switch
    {
        "StartPage" => Strings.StartPage,
        DockableRegistry.SettingsToolId => Strings.Settings,
        DockableRegistry.IapToolId => Strings.FirmwareUpdate,
        DockableRegistry.FaultRecordToolId => Strings.FaultRecorder,
        _ => null
    };

    internal void RefreshTitles(IRootDock layout)
    {
        foreach (string id in new[] { "StartPage", DockableRegistry.SettingsToolId,
                     DockableRegistry.IapToolId, DockableRegistry.FaultRecordToolId })
        {
            var item = FindDockable(layout, d => d.Id == id)
                ?? layout.HiddenDockables?.FirstOrDefault(d => d.Id == id);
            if (item != null) item.Title = FixedTitle(id)!;
        }
    }

    public override void InitDockable(IDockable dockable, IDockable? owner)
    {
        if (FixedTitle(dockable.Id) is { } title) dockable.Title = title;
        ApplyToolSize(dockable);
        base.InitDockable(dockable, owner);
    }

    public override void InitLayout(IDockable layout)
    {
        DockableLocator = new Dictionary<string, Func<IDockable?>>
        {
            [DockableRegistry.IapToolId] = () => CreateIapTool(),
            [DockableRegistry.FaultRecordToolId] = () => CreateFaultRecordTool(),
        };

        HostWindowLocator = new Dictionary<string, Func<IHostWindow?>>
        {
            [nameof(IDockWindow)] = () => new HostWindow()
        };

        if (layout is IRootDock l && l.DefaultDockable is DocumentDock d)
        {

            d.EmptyContent = string.Empty;
            if (d.VisibleDockables != null)
            {
                foreach (var item in d.VisibleDockables)
                {
                    if (item is DocumentDock tab)
                    {
                        tab.AllowedDockOperations = DockOperationMask.None;
                        tab.EmptyContent = null;
                    }
                }
            }
        }

        base.InitLayout(layout);

        DockableRegistry.RestoreContexts(layout);
    }
    public override void OnDockableClosed(IDockable? dockable)
    {
        // 关闭整个工作区时 Dock 不会逐个报告内部文档关闭。移动窗口不会走此路径。
        if (dockable is DocumentDock { LayoutMode: DocumentLayoutMode.Mdi } tab)
            foreach (var document in (tab.VisibleDockables ?? []).OfType<Document>())
                ReleaseDocument(document);
        else if (dockable is Document doc)
            ReleaseDocument(doc);
        base.OnDockableClosed(dockable);
    }

    private static void ReleaseDocument(Document doc)
    {
        IDisposable? removed = doc.Context switch
        {
            GridMonitorViewModel vm when DockableRegistry.GridMonitorDocuments.Remove(vm.Id) => vm,
            CurveMonitorViewModel vm when DockableRegistry.CurveMonitorDocuments.Remove(vm.Id) => vm,
            GridCalibrateViewModel vm when DockableRegistry.GridCalibrateDocuments.Remove(vm.Id) => vm,
            UserCommandViewModel vm when DockableRegistry.UserCommandDocuments.Remove(vm.Id) => vm,
            BitsMonitorViewModel vm when DockableRegistry.BitsMonitorDocuments.Remove(vm.Id) => vm,
            _ => null
        };
        removed?.Dispose();
    }

    internal static void SetMdiPosition(IDockable dockable, Point? position)
    {
        if (dockable is IMdiDocument document && position is { } point)
        {
            if (document.MdiState != MdiWindowState.Normal)
                document.MdiState = MdiWindowState.Normal;
            var bounds = document.MdiBounds;
            document.MdiBounds = new DockRect(point.X, point.Y, bounds.Width, bounds.Height);
        }
    }

    public void ShowOrCreateTool(IRootDock layout, string id, Point? position = null, bool toggleVisible = true,
        DocumentDock? workspaceTab = null)
    {
        var isSettings = id == DockableRegistry.SettingsToolId;
        var targetDock = isSettings ? layout.DefaultDockable as DocumentDock : workspaceTab ?? ActivateWorkspaceTab(layout);
        if (targetDock is null) return;
        if (!isSettings && workspaceTab is not null)
            SetActiveDockable(workspaceTab);

        var tool = isSettings
            ? targetDock.VisibleDockables?.FirstOrDefault(item => item.Id == id)
            : FindDockable(layout, item => item.Id == id);
        tool ??= layout.HiddenDockables?.FirstOrDefault(item => item.Id == id);

        if (tool is null)
        {
            tool = id switch
            {
                DockableRegistry.SettingsToolId => CreateSettingsTool(),
                DockableRegistry.IapToolId => CreateIapTool(),
                DockableRegistry.FaultRecordToolId => CreateFaultRecordTool(),
                _ => null
            };
            if (tool is null) return;
        }
        else if (tool.Owner is IDock parentDock && parentDock.VisibleDockables?.Contains(tool) == true)
        {
            if (toggleVisible && !isSettings && position is null)
            {
                HideDockable(tool);
                return;
            }
        }
        else
        {
            RestoreDockable(tool);
        }

        ApplyToolSize(tool);
        if (!isSettings)
            SetMdiPosition(tool, position);

        if (tool.Owner is not IDock owner || owner.VisibleDockables?.Contains(tool) != true)
            AddDockable(targetDock, tool);
        else if (owner != targetDock)
            MoveDockable(owner, targetDock, tool, null);
        SetActiveDockable(tool);
    }
}
