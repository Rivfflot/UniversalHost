using Avalonia;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.ReactiveUI.Controls;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using UniversalHost.Models.Plotting;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.ViewModels.Documents;

namespace UniversalHost.Services.Mcp;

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

    private DocumentDock? GetWorkspaceTab(IDockable window)
    {
        if (main.Layout.DefaultDockable is not DocumentDock tabDock) return null;
        for (var owner = window.Owner; owner is not null; owner = owner.Owner)
            if (owner.Owner == tabDock)
                return owner as DocumentDock;
        return null;
    }

    private static IMdiDocument? GetMdiWindow(IDockable window, DocumentDock? tab) =>
        tab is not null && window.Owner is DocumentDock { LayoutMode: DocumentLayoutMode.Mdi }
            ? window as IMdiDocument : null;

    private object ListWindows()
    {
        var tabDock = main.Layout.DefaultDockable as DocumentDock;
        return Children(main.Layout)
            .Where(w => w is Document or Tool or DocumentDock && w != tabDock)
            .Select(w =>
            {
                var tab = GetWorkspaceTab(w);
                var mdi = GetMdiWindow(w, tab);
                var bounds = mdi?.MdiBounds ?? default;
                var position = mdi is not null &&
                    double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) &&
                    double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height)
                    ? new { x = bounds.X, y = bounds.Y, width = bounds.Width, height = bounds.Height }
                    : null;
                return new
                {
                    window = w.Id,
                    w.Title,
                    active = (w.Owner as IDock)?.ActiveDockable == w,
                    kind = w.Context?.GetType().Name ?? w.GetType().Name,
                    isTab = w is DocumentDock && w.Owner == tabDock,
                    tab = tab?.Id,
                    tabTitle = tab?.Title,
                    position,
                    state = mdi?.MdiState.ToString()
                };
            }).ToArray();
    }

    private object CreateWorkspaceWindow(string kind, string? tabId)
    {
        if (kind == "tab")
        {
            if (tabId is not null)
                throw new ArgumentException("Omit tab when creating a tab.");
            var newTab = main.Factory.CreateNewTab(main.Layout)
                ?? throw new InvalidOperationException("Cannot create a tab in this workspace.");
            return new { window = newTab.Id };
        }

        DocumentDock? tab = null;
        if (tabId is not null)
        {
            var tabDock = main.Layout.DefaultDockable as DocumentDock;
            tab = tabDock?.VisibleDockables?.OfType<DocumentDock>().FirstOrDefault(t => t.Id == tabId)
                ?? throw new ArgumentException("Workspace tab not found. Use a tab ID from window_list.");
        }

        if (kind is "iap" or "fault")
        {
            string tool = kind == "iap" ? DockableRegistry.IapToolId : DockableRegistry.FaultRecordToolId;
            main.Factory.ShowOrCreateTool(main.Layout, tool, toggleVisible: false, workspaceTab: tab);
            return new { window = tool };
        }

        string id = Guid.NewGuid().ToString();
        var panel = kind switch
        {
            "grid" => main.Factory.GetOrCreateGridMonitorDocument(id),
            "curve" => main.Factory.GetOrCreateCurveMonitorDocument(id),
            "bits" => main.Factory.GetOrCreateBitsMonitorDocument(id),
            "calibration" => main.Factory.GetOrCreateGridCalibrateDocument(id),
            "commands" => main.Factory.GetOrCreateUserCommandDocument(id),
            _ => throw new ArgumentException("Unknown window kind.")
        };
        main.AddPanelToTab(panel, workspaceTab: tab);
        return new { window = id };
    }

    private object InvokeLayoutTool(string op, JsonElement a)
    {
        if (op == "window_list")
            return ListWindows();
        if (op == "window_create")
            return CreateWorkspaceWindow(a.Text("kind"), a.Optional("tab"));
        if (op == "workspace_reset")
        {
            main.ResetDockLayout();
            return new { status = "ok" };
        }
        string windowId = a.Text("window");
        var w = Children(main.Layout).FirstOrDefault(d => d.Id == windowId && d is Document or Tool or DocumentDock)
            ?? throw new ArgumentException("Window closed or missing. Check window_list.");
        if (w.Id == "RootTabDock") throw new ArgumentException("Select a workspace window.");
        switch (op)
        {
            case "window_activate":
                if (w.Owner is DocumentDock owner) main.Factory.SetActiveDockable(owner);
                main.Factory.SetActiveDockable(w);
                break;
            case "window_set_position":
                if (GetMdiWindow(w, GetWorkspaceTab(w)) is null)
                    throw new ArgumentException("Only workspace windows can be moved.");
                double x = a.GetProperty("x").GetDouble();
                double y = a.GetProperty("y").GetDouble();
                if (!double.IsFinite(x) || !double.IsFinite(y))
                    throw new ArgumentException("Window coordinates must be finite.");
                DockFactory.SetMdiPosition(w, new Point(x, y));
                break;
            case "window_set_size":
                var mdi = GetMdiWindow(w, GetWorkspaceTab(w))
                    ?? throw new ArgumentException("Only workspace windows can be resized.");
                double width = a.GetProperty("width").GetDouble();
                double height = a.GetProperty("height").GetDouble();
                if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
                    throw new ArgumentException("Width and height must be finite and positive.");
                if (width < w.MinWidth || width > w.MaxWidth || height < w.MinHeight || height > w.MaxHeight)
                    throw new ArgumentException("Width or height exceeds the allowed range for this window.");
                mdi.MdiState = MdiWindowState.Normal;
                var bounds = mdi.MdiBounds;
                mdi.MdiBounds = new DockRect(bounds.X, bounds.Y, width, height);
                break;
            case "window_rename":
                if (DockFactory.FixedTitle(w.Id) != null) throw new InvalidOperationException(Strings.FixedTitle);
                string title = a.Text("title").Trim();
                if (title.Length == 0) throw new ArgumentException("Title cannot be blank.");
                w.Title = title;
                break;
            case "window_close":
                if (!w.CanClose) throw new InvalidOperationException("This window cannot be closed.");
                main.Factory.CloseDockable(w);
                break;
            case "window_display":
                var id = a.Id();
                bool visible = a.Flag("visible");
                if (visible && !(w.Context is GridCalibrateViewModel ? SymbolRuntimeService.CalibrateSymbolRuntimesSource.KeyValues.ContainsKey(id) :
                    SymbolRuntimeService.MonitorSymbolRuntimesSource.KeyValues.ContainsKey(id)))
                    throw new ArgumentException("No matching variable is available for display.");
                switch (w.Context)
                {
                    case GridMonitorViewModel grid: if (grid.Contains(id) != visible) grid.AddOrRemoveSymbol(id); break;
                    case CurveMonitorViewModel curve: if (curve.Contains(id) != visible) curve.AddOrRemoveSymbol(id); break;
                    case BitsMonitorViewModel bits: if (bits.Contains(id) != visible) bits.AddOrRemoveSymbol(id); break;
                    case GridCalibrateViewModel cal: if (cal.Contains(id) != visible) cal.AddOrRemoveSymbol(id); break;
                    default: throw new ArgumentException("This window does not support variable display.");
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
                    default: throw new ArgumentException("Select a variable already displayed in this window.");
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
                    throw new ArgumentException("No valid sample at one or both measurement positions.");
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
                            ?? throw new ArgumentException("X-axis bounds must be finite with maximum greater than minimum.");
                        xView.SetXAxisRange(channel.ChannelId, updated);
                        break;
                    case "auto":
                        xView.SetXAxisRange(channel.ChannelId, null);
                        break;
                    default:
                        throw new ArgumentException("Expected get, set or auto for the X-axis action.");
                }
                var manual = xView.CurvesLayout.GetManualXAxisRange(channel.ChannelId);
                var effective = manual ?? CurveMonitorLayout.FullXAxisRange(channel.Samples);
                return new { channelId = channel.ChannelId, minimum = effective.Min, maximum = effective.Max, auto = manual == null };
            default: throw new ArgumentException("Unknown operation.");
        }
        return new { status = "ok" };
    }
}
