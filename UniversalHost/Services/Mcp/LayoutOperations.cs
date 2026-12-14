using Dock.Model.Core;
using Dock.Model.ReactiveUI.Controls;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using UniversalHost.ViewModels.Documents;
using UniversalHost.Models.Plotting;

namespace UniversalHost.Services;

internal sealed partial class DesktopOperations
{
    private static IEnumerable<IDockable> Children(IDock dock)
    {
        if (dock.VisibleDockables == null) yield break;
        foreach (var item in dock.VisibleDockables)
        {
            yield return item;
            if (item is IDock child)
                foreach (var nested in Children(child)) yield return nested;
        }
    }

    private object InvokeLayoutTool(string op, JsonElement a)
    {
        if (op == "window_list")
            return Children(main.Layout).Where(w => w is Document or Tool or DocumentDock && w.Id != "RootTabDock")
                .Select(w => new { window = w.Id, w.Title, active = (w.Owner as IDock)?.ActiveDockable == w,
                    kind = w.Context?.GetType().Name ?? w.GetType().Name }).ToArray();
        if (op == "window_create")
        {
            string id = Guid.NewGuid().ToString();
            var kind = a.Text("kind");
            if (kind == "tab")
            {
                main.Factory.CreateNewTab(main.Layout);
                return new { window = ((IDock)main.Layout.DefaultDockable!).VisibleDockables!.Last().Id };
            }
            if (kind is "iap" or "fault")
            {
                string tool = kind == "iap" ? DockableRegistry.IapToolId : DockableRegistry.FaultRecordToolId;
                main.Factory.ShowOrCreateTool(main.Layout, tool, toggleVisible: false);
                return new { window = tool };
            }
            var panel = kind switch
            {
                "grid" => main.Factory.GetOrCreateGridMonitorDocument(id),
                "curve" => main.Factory.GetOrCreateCurveMonitorDocument(id),
                "bits" => main.Factory.GetOrCreateBitsMonitorDocument(id),
                "calibration" => main.Factory.GetOrCreateGridCalibrateDocument(id),
                "commands" => main.Factory.GetOrCreateUserCommandDocument(id),
                _ => throw new ArgumentException("未知窗口类型")
            };
            main.AddPanelToTab(panel);
            return new { window = id };
        }
        if (op == "workspace_reset")
        {
            main.ResetDockLayout();
            return new { status = "ok" };
        }
        string windowId = a.Text("window");
        var w = Children(main.Layout).FirstOrDefault(d => d.Id == windowId && d is Document or Tool or DocumentDock)
            ?? throw new ArgumentException("窗口已关闭或不存在");
        if (w.Id == "RootTabDock") throw new ArgumentException("请选择工作区窗口");
        switch (op)
        {
            case "window_activate":
                if (w.Owner is DocumentDock owner) main.Factory.SetActiveDockable(owner);
                main.Factory.SetActiveDockable(w);
                break;
            case "window_rename":
                string title = a.Text("title").Trim();
                if (title.Length == 0) throw new ArgumentException("名称不能为空");
                w.Title = title;
                break;
            case "window_close":
                if (!w.CanClose) throw new InvalidOperationException("当前窗口不能关闭");
                main.Factory.CloseDockable(w);
                break;
            case "window_display":
                var id = a.Id();
                bool visible = a.Flag("visible");
                if (visible && !(w.Context is GridCalibrateViewModel ? SymbolRuntimeService.CalibrateSymbolRuntimesSource :
                    SymbolRuntimeService.MonitorSymbolRuntimesSource).KeyValues.ContainsKey(id))
                    throw new ArgumentException("找不到可显示的变量");
                switch (w.Context)
                {
                    case GridMonitorViewModel grid: if (grid.Contains(id) != visible) grid.AddOrRemoveSymbol(id); break;
                    case CurveMonitorViewModel curve: if (curve.Contains(id) != visible) curve.AddOrRemoveSymbol(id); break;
                    case BitsMonitorViewModel bits: if (bits.Contains(id) != visible) bits.AddOrRemoveSymbol(id); break;
                    case GridCalibrateViewModel cal: if (cal.Contains(id) != visible) cal.AddOrRemoveSymbol(id); break;
                    default: throw new ArgumentException("此窗口不显示变量");
                }
                break;
            case "window_select":
                var selection = a.Id();
                switch (w.Context)
                {
                    case GridMonitorViewModel grid when grid.Contains(selection):
                        grid.SelectedSymbolRuntime = SymbolRuntimeService.MonitorSymbolRuntimesSource.KeyValues[selection]; break;
                    case GridCalibrateViewModel cal when cal.Contains(selection):
                        cal.SelectedSymbolRuntime = SymbolRuntimeService.CalibrateSymbolRuntimesSource.KeyValues[selection]; break;
                    case BitsMonitorViewModel bits when bits.Contains(selection):
                        bits.SelectedBitsMonitorSymbol = bits.Layout.BitsMonitorSymbols.Single(x => x.Id == selection); break;
                    case CurveMonitorViewModel curve:
                        curve.SelectedCurveItem = curve.CurvesLayout.CurvesSource.Items.Single(i => i.Id == selection); break;
                    default: throw new ArgumentException("请选择此窗口中已显示的变量");
                }
                break;
            case "command_display":
                var commands = DockableRegistry.UserCommandDocuments[windowId];
                byte cmd = a.GetProperty("id").GetByte();
                if (commands.Contains(cmd) != a.Flag("visible")) commands.AddOrRemove(cmd);
                if (a.Flag("selected") && commands.Contains(cmd)) commands.SelectedUserCommand = Settings.UserCommandConfig.UserCommands.KeyValues[cmd];
                break;
            case "curve_compare":
                var measurement = DockableRegistry.CurveMonitorDocuments[windowId].CurvesLayout.CurvesSource.Items.Single(i => i.Id == a.Id());
                var history = measurement.Runtime.SampleHistory;
                double first = a.GetProperty("first").GetDouble(), second = a.GetProperty("second").GetDouble();
                if (!Plotting.CurveMeasurementQuery.TryGetIntersection(history, first, out var y1) ||
                    !Plotting.CurveMeasurementQuery.TryGetIntersection(history, second, out var y2))
                    throw new ArgumentException("测量位置没有有效样本");
                return new { channelId = measurement.Runtime.Symbol.ChannelId, first, second, y1, y2, deltaX = second - first, deltaY = y2 - y1 };
            case "curve_style":
                var style = DockableRegistry.CurveMonitorDocuments[windowId];
                style.CurvesLayout.CurvesSource.Items.Single(i => i.Id == a.Id()).IsVisible = a.Flag("visible");
                style.CurvesLayout.IsSharedYAxisEnabled = a.Flag("sharedAxis");
                break;
            case "curve_select":
                var vm = DockableRegistry.CurveMonitorDocuments[windowId];
                vm.SelectedCurveItem = vm.CurvesLayout.CurvesSource.Items.Single(i => i.Id == a.Id());
                break;
            case "curve_auto_scale":
                DockableRegistry.CurveMonitorDocuments[windowId].CurvesLayout.IsYAxisAutoScaleEnabled = a.Flag("enabled");
                break;
            case "curve_x_axis_range":
                var xView = DockableRegistry.CurveMonitorDocuments[windowId];
                var channel = MonitoringConfiguration.GetChannel(a.Number("channelId"));
                string action = a.Optional("action") ?? "get";
                switch (action)
                {
                    case "get":
                        xView.CapturePlotState?.Invoke();
                        break;
                    case "set":
                        var updated = CurveAxisRange.Create(a.GetProperty("minimum").GetDouble(), a.GetProperty("maximum").GetDouble())
                            ?? throw new ArgumentException("横轴范围需要有限数值，且最大值须大于最小值。");
                        xView.SetXAxisRange(channel.ChannelId, updated);
                        break;
                    case "auto":
                        xView.SetXAxisRange(channel.ChannelId, null);
                        break;
                    default:
                        throw new ArgumentException("横轴操作应为 get、set 或 auto。");
                }
                var manual = xView.CurvesLayout.GetManualXAxisRange(channel.ChannelId);
                var effective = manual ?? CurveMonitorLayout.FullXAxisRange(channel.Samples);
                return new { channelId = channel.ChannelId, minimum = effective.Min, maximum = effective.Max, auto = manual == null };
            default: throw new ArgumentException("未知操作");
        }
        return new { status = "ok" };
    }
}
