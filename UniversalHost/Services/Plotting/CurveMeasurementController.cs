using ScottPlot;
using System;
using System.Collections.Generic;
using System.Globalization;
using UniversalHost.Models;
using UniversalHost.Models.Plotting;

namespace UniversalHost.Services.Plotting;

internal sealed record CurveMeasurementTarget(Guid Id, ushort ChannelId, SampleHistoryBuffer History,
    IXAxis XAxis, IYAxis YAxis, string Label, bool IsVisible);

/// <summary>管理临时测量位置和读数，鼠标捕获与控件输入路由由视图处理。</summary>
internal sealed class CurveMeasurementController : IDisposable
{
    private const double NearestPointRadius = 12;
    private const float DragRadius = 6;
    private readonly Plot _plot;
    private readonly Func<CurveMeasurementTarget?> _getSelectedTarget;
    private readonly Func<CurveMeasurementTarget?> _getReferenceTarget;
    private readonly Func<Guid, CurveMeasurementTarget?> _findTarget;
    private readonly Action<CurveMeasurementReadout> _publishReadout;
    private readonly CurveMeasurementOverlay _overlay = new();
    private CurveMeasurementReadout _readout = CurveMeasurementReadout.Empty;
    private CurveMeasurementMode _mode;
    private Pixel? _mouse;
    private double _cursorA;
    private double _cursorB;
    private readonly Guid?[] _cursorTargets = new Guid?[2];
    private bool _initializeCursors;
    private int _dragIndex = -1;
    private double _dragOffset;

    public bool IsDragging => _dragIndex >= 0;
    public Cursor MouseCursor => _mouse is { } mouse ? GetMouseCursor(mouse) : Cursor.Arrow;
    private bool IsVertical => _mode == CurveMeasurementMode.VerticalCursors;
    private bool IsCursorMode => IsVertical || _mode == CurveMeasurementMode.HorizontalCursors;

    public CurveMeasurementController(Plot plot, Func<CurveMeasurementTarget?> getSelectedTarget,
        Func<CurveMeasurementTarget?> getReferenceTarget, Func<Guid, CurveMeasurementTarget?> findTarget,
        Action<CurveMeasurementReadout> publishReadout)
    {
        _plot = plot;
        _getSelectedTarget = getSelectedTarget;
        _getReferenceTarget = getReferenceTarget;
        _findTarget = findTarget;
        _publishReadout = publishReadout;
        _overlay.Axes.XAxis = plot.Axes.Bottom;
        _overlay.Axes.YAxis = plot.Axes.Left;
        plot.Add.Plottable(_overlay);
    }

    public void SetMode(CurveMeasurementMode mode)
    {
        if (_mode == mode) return;
        EndDrag();
        _mode = mode;
        _initializeCursors = IsCursorMode;
        Update();
    }

    public bool PointerMoved(Pixel mouse)
    {
        _mouse = mouse;
        if (IsDragging) MoveDraggedCursor(mouse);
        return Update();
    }

    public bool PointerExited()
    {
        _mouse = null;
        return Update();
    }

    public bool TryBeginDrag(Pixel mouse)
    {
        Update();
        int index = HitTest(mouse);
        if (index < 0) return false;

        _dragIndex = index;
        _mouse = mouse;
        PixelRect rect = _plot.LastRender.DataRect;
        float cursorPixel = _overlay.GetCursorPixel(index, rect);
        bool visible = IsVertical ? rect.ContainsX(cursorPixel) : rect.ContainsY(cursorPixel);
        var target = _getReferenceTarget();
        var xAxis = target?.XAxis ?? _overlay.Axes.XAxis;
        Coordinates coordinates = _plot.GetCoordinates(mouse, xAxis, _overlay.Axes.YAxis);
        double position = IsVertical
            ? xAxis.GetCoordinate(cursorPixel, rect)
            : index == 0 ? _cursorA : _cursorB;
        if (IsVertical) _cursorTargets[index] = target?.Id;
        // 在线上拖动保留点击偏移；边缘手柄则将视野外光标带回鼠标位置。
        _dragOffset = visible ? position - (IsVertical ? coordinates.X : coordinates.Y) : 0;
        MoveDraggedCursor(mouse);
        Update();
        return true;
    }

    public void EndDrag() => _dragIndex = -1;

    public Cursor GetMouseCursor(Pixel mouse) => IsDragging || HitTest(mouse) >= 0
        ? (IsVertical ? Cursor.SizeWestEast : Cursor.SizeNorthSouth)
        : Cursor.Arrow;

    private int HitTest(Pixel mouse)
    {
        if (!IsCursorMode || _initializeCursors) return -1;
        Pixel pixel = mouse.Divide((float)_plot.ScaleFactor);
        PixelRect rect = _plot.LastRender.DataRect;
        if (!rect.Contains(pixel)) return -1;
        float handleRadius = 12 / (float)_plot.ScaleFactor;
        for (int i = 0; i < 2; i++)
        {
            Pixel handle = _overlay.GetHandlePixel(i, rect);
            float dx = handle.X - pixel.X;
            float dy = handle.Y - pixel.Y;
            if (dx * dx + dy * dy <= handleRadius * handleRadius) return i;
        }

        int nearest = -1;
        float distance = DragRadius / (float)_plot.ScaleFactor;
        for (int i = 0; i < 2; i++)
        {
            float cursorPixel = _overlay.GetCursorPixel(i, rect);
            bool visible = IsVertical ? rect.ContainsX(cursorPixel) : rect.ContainsY(cursorPixel);
            float candidate = Math.Abs(cursorPixel - (IsVertical ? pixel.X : pixel.Y));
            if (visible && candidate <= distance)
            {
                nearest = i;
                distance = candidate;
            }
        }
        return nearest;
    }

    private void MoveDraggedCursor(Pixel mouse)
    {
        PixelRect rect = _plot.LastRender.DataRect;
        float scale = (float)_plot.ScaleFactor;
        Pixel clamped = new(Math.Clamp(mouse.X / scale, rect.Left, rect.Right),
            Math.Clamp(mouse.Y / scale, rect.Top, rect.Bottom));
        var xAxis = IsVertical ? CursorTarget(_dragIndex)?.XAxis ?? _overlay.Axes.XAxis : _overlay.Axes.XAxis;
        Coordinates coordinates = _plot.GetCoordinates(clamped.Multiply(scale), xAxis, _overlay.Axes.YAxis);
        double position = (IsVertical ? coordinates.X : coordinates.Y) + _dragOffset;
        if (!double.IsFinite(position)) return;
        if (_dragIndex == 0) _cursorA = position;
        else _cursorB = position;
    }

    public void BringToFront() => _plot.MoveToTop(_overlay);

    /// <summary>采样、选择或坐标轴变化时更新；返回测量层或读数是否发生变化。</summary>
    public bool Update()
    {
        if (_mode == CurveMeasurementMode.None && _readout == CurveMeasurementReadout.Empty)
            return false;

        CurveMeasurementTarget? selected = _getSelectedTarget();
        CurveMeasurementTarget? reference = selected ?? _getReferenceTarget();
        IYAxis yAxis = reference?.YAxis ?? _plot.Axes.Left;
        IXAxis xAxis = reference?.XAxis ?? _plot.Axes.Bottom;
        bool changed = !ReferenceEquals(_overlay.Axes.YAxis, yAxis) || !ReferenceEquals(_overlay.Axes.XAxis, xAxis);
        _overlay.Axes.XAxis = xAxis;
        _overlay.Axes.YAxis = yAxis;

        PixelRect rect = _plot.LastRender.DataRect;
        bool hasLayout = rect.Width > 0 && rect.Height > 0;
        if (_initializeCursors && hasLayout)
        {
            double start = IsVertical ? xAxis.Min : yAxis.Min;
            double end = IsVertical ? xAxis.Max : yAxis.Max;
            if (double.IsFinite(start) && double.IsFinite(end) && start != end)
            {
                _cursorA = start + (end - start) / 3;
                _cursorB = start + (end - start) * 2 / 3;
                _cursorTargets[0] = _cursorTargets[1] = reference?.Id;
                _initializeCursors = false;
            }
        }

        var state = new CurveMeasurementOverlayState(_initializeCursors ? CurveMeasurementMode.None : _mode,
            CursorA: _cursorA, CursorB: _cursorB);
        string target = reference == null ? "" : Strings.ChannelAlias(reference.ChannelId, reference.Label);
        CurveMeasurementReadout readout;
        bool hasMouse = _mouse is { } mouse && hasLayout && rect.Contains(mouse.Divide((float)_plot.ScaleFactor));
        Coordinates coordinates = hasMouse
            ? _plot.GetCoordinates(_mouse!.Value, _overlay.Axes.XAxis, yAxis)
            : default;

        switch (_mode)
        {
            case CurveMeasurementMode.MouseCoordinates:
                if (hasMouse) state = state with { Point = coordinates };
                readout = new(Strings.PointerCoordinates, target, FormatXY("", hasMouse ? coordinates : null), "", "", "",
                    hasMouse ? "" : Strings.MoveThePointerOverThePlot);
                break;
            case CurveMeasurementMode.NearestPoint:
                string nearestStatus = GetSelectedTargetStatus(selected);
                Coordinates? nearest = null;
                if (nearestStatus.Length == 0 && hasMouse)
                {
                    double xUnits = Math.Abs(selected!.XAxis.GetCoordinateDistance(1 / (float)_plot.ScaleFactor, rect));
                    double yUnits = Math.Abs(selected!.YAxis.GetCoordinateDistance(1 / (float)_plot.ScaleFactor, rect));
                    if (CurveMeasurementQuery.TryGetNearestPoint(selected.History, coordinates.X, coordinates.Y,
                        xUnits, yUnits, NearestPointRadius, out int index, out double value))
                    {
                        nearest = new(index, value);
                        state = state with { Point = nearest };
                    }
                    else nearestStatus = Strings.NoSamplesNearThePointer;
                }
                else if (nearestStatus.Length == 0) nearestStatus = Strings.MoveCloserToTheSelectedCurve;
                readout = new(Strings.NearestPoint, selected == null ? "" : Strings.ChannelAlias(selected.ChannelId, selected.Label),
                    FormatXY("", nearest), "", "", "", nearestStatus);
                break;
            case CurveMeasurementMode.VerticalCursors:
                var targetA = CursorTarget(0);
                var targetB = CursorTarget(1);
                double? valueA = GetCursorValue(targetA, _cursorA);
                double? valueB = GetCursorValue(targetB, _cursorB);
                double displayA = ToOverlayX(targetA, _cursorA, rect);
                double displayB = ToOverlayX(targetB, _cursorB, rect);
                state = state with
                {
                    CursorA = displayA, CursorB = displayB,
                    IntersectionA = GetOverlayPoint(targetA, displayA, valueA, rect),
                    IntersectionB = GetOverlayPoint(targetB, displayB, valueB, rect)
                };
                bool sameChannel = targetA != null && targetA.ChannelId == targetB?.ChannelId;
                string verticalStatus = targetA == null && targetB == null ? Strings.SelectACurveOnTheLeft
                    : valueA == null || valueB == null ? Strings.SomeCursorsHaveNoValidIntersection : "";
                readout = new(Strings.VerticalCursors, "",
                    FormatCursorXY("A", targetA, _cursorA, valueA), FormatCursorXY("B", targetB, _cursorB, valueB),
                    sameChannel ? "ΔX (B − A) = " + Format(_initializeCursors ? null : _cursorB - _cursorA) : "",
                    targetA?.Id == targetB?.Id && valueA.HasValue && valueB.HasValue
                        ? "ΔY (B − A) = " + Format(valueB.Value - valueA.Value) : "",
                    AppendViewportStatus(verticalStatus, rect, state));
                break;
            case CurveMeasurementMode.HorizontalCursors:
                readout = new(Strings.HorizontalCursors, target,
                    "A  Y = " + Format(_initializeCursors ? null : _cursorA),
                    "B  Y = " + Format(_initializeCursors ? null : _cursorB), "",
                    "ΔY (B − A) = " + Format(_initializeCursors ? null : _cursorB - _cursorA),
                    AppendViewportStatus("", rect, state));
                break;
            default:
                readout = CurveMeasurementReadout.Empty;
                break;
        }

        changed |= _overlay.State != state;
        _overlay.State = state;
        if (_readout != readout)
        {
            _readout = readout;
            _publishReadout(readout);
            changed = true;
        }
        return changed;
    }

    private CurveMeasurementTarget? CursorTarget(int index) =>
        _cursorTargets[index] is { } id ? _findTarget(id) : _getReferenceTarget();

    private double? GetCursorValue(CurveMeasurementTarget? target, double x) =>
        !_initializeCursors && target is { IsVisible: true } &&
        CurveMeasurementQuery.TryGetIntersection(target.History, x, out double y) ? y : null;

    private double ToOverlayX(CurveMeasurementTarget? target, double x, PixelRect rect) =>
        target == null || ReferenceEquals(target.XAxis, _overlay.Axes.XAxis) || rect.Width <= 0
            ? x : _overlay.Axes.XAxis.GetCoordinate(target.XAxis.GetPixel(x, rect), rect);

    private Coordinates? GetOverlayPoint(CurveMeasurementTarget? target, double x, double? y, PixelRect rect)
    {
        if (target == null || y is not { } value) return null;
        return new(x, ReferenceEquals(target.YAxis, _overlay.Axes.YAxis) || rect.Height <= 0
            ? value : _overlay.Axes.YAxis.GetCoordinate(target.YAxis.GetPixel(value, rect), rect));
    }

    private string FormatCursorXY(string label, CurveMeasurementTarget? target, double x, double? y) =>
        label + (target == null ? "" : Strings.ChannelSuffix(target.ChannelId)) +
        "  X = " + Format(_initializeCursors || target == null ? null : x) + "\n    Y = " + Format(y);

    private string AppendViewportStatus(string status, PixelRect rect, CurveMeasurementOverlayState state)
    {
        if (_initializeCursors) return Strings.WaitingForPlotToInitializeCursors;
        List<string> messages = [];
        if (status.Length > 0) messages.Add(status);
        IAxis axis = IsVertical ? _overlay.Axes.XAxis : _overlay.Axes.YAxis;
        for (int i = 0; i < 2; i++)
        {
            double position = i == 0 ? state.CursorA : state.CursorB;
            if (position >= Math.Min(axis.Min, axis.Max) && position <= Math.Max(axis.Min, axis.Max)) continue;
            float pixel = axis.GetPixel(position, rect);
            string edge = IsVertical ? (pixel < rect.Left ? Strings.Left : Strings.Right) : (pixel < rect.Top ? Strings.Top : Strings.Bottom);
            messages.Add(Strings.CursorOutsidePlot(i == 0 ? "A" : "B", edge));
        }
        return string.Join("；", messages);
    }

    private static string GetSelectedTargetStatus(CurveMeasurementTarget? target) => target switch
    {
        null => Strings.SelectACurveOnTheLeft,
        { IsVisible: false } => Strings.SelectedCurveHidden,
        { History.Count: 0 } => Strings.NoSamplesForThisCurve,
        _ => "",
    };

    private static string FormatXY(string label, Coordinates? point) =>
        label + "X = " + Format(point?.X) + "\nY = " + Format(point?.Y);

    private static string Format(double? value) => value is { } number && double.IsFinite(number)
        ? number.ToString("G7", CultureInfo.CurrentCulture) : "—";

    public void Dispose()
    {
        EndDrag();
        _plot.Remove(_overlay);
        _publishReadout(CurveMeasurementReadout.Empty);
    }
}
