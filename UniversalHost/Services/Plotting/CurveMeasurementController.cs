using ScottPlot;
using System;
using System.Globalization;
using UniversalHost.Models.Symbols;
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
    private readonly Action<CurveMeasurementReadout> _publishReadout;
    private readonly CurveMeasurementOverlay _overlay = new();
    private CurveMeasurementReadout _readout = CurveMeasurementReadout.Empty;
    private CurveMeasurementMode _mode;
    private Pixel? _mouse;
    private double _cursorA;
    private double _cursorB;
    private Guid? _selectedId;
    private bool _initializeCursors;
    private int _dragIndex = -1;
    private double _dragOffset;

    public bool IsDragging => _dragIndex >= 0;
    public Cursor MouseCursor => _mouse is { } mouse ? GetMouseCursor(mouse) : Cursor.Arrow;
    private bool IsVertical => _mode == CurveMeasurementMode.VerticalCursors;
    private bool IsCursorMode => IsVertical || _mode == CurveMeasurementMode.HorizontalCursors;

    public CurveMeasurementController(Plot plot, Func<CurveMeasurementTarget?> getSelectedTarget,
        Action<CurveMeasurementReadout> publishReadout)
    {
        _plot = plot;
        _getSelectedTarget = getSelectedTarget;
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
        Coordinates coordinates = _plot.GetCoordinates(mouse, _overlay.Axes.XAxis, _overlay.Axes.YAxis);
        double position = index == 0 ? _cursorA : _cursorB;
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
        Coordinates coordinates = _plot.GetCoordinates(clamped.Multiply(scale), _overlay.Axes.XAxis, _overlay.Axes.YAxis);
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
        if (_selectedId != selected?.Id)
        {
            EndDrag();
            _selectedId = selected?.Id;
            _initializeCursors = IsCursorMode;
        }
        if (_mode == CurveMeasurementMode.None)
            return Publish(default, CurveMeasurementReadout.Empty);

        bool changed = false;
        if (selected != null)
        {
            changed = !ReferenceEquals(_overlay.Axes.YAxis, selected.YAxis) ||
                      !ReferenceEquals(_overlay.Axes.XAxis, selected.XAxis);
            _overlay.Axes.XAxis = selected.XAxis;
            _overlay.Axes.YAxis = selected.YAxis;
        }

        PixelRect rect = _plot.LastRender.DataRect;
        bool hasLayout = selected != null && rect.Width > 0 && rect.Height > 0;
        if (_initializeCursors && hasLayout && selected != null)
        {
            double start = IsVertical ? selected.XAxis.Min : selected.YAxis.Min;
            double end = IsVertical ? selected.XAxis.Max : selected.YAxis.Max;
            if (double.IsFinite(start) && double.IsFinite(end) && start != end)
            {
                _cursorA = start + (end - start) / 3;
                _cursorB = start + (end - start) * 2 / 3;
                _initializeCursors = false;
            }
        }

        var state = new CurveMeasurementOverlayState(selected == null || _initializeCursors ? CurveMeasurementMode.None : _mode,
            CursorA: _cursorA, CursorB: _cursorB);
        string target = selected == null ? "" : Strings.ChannelAlias(selected.ChannelId, selected.Label);
        CurveMeasurementReadout readout;
        bool hasMouse = _mouse is { } mouse && hasLayout && rect.Contains(mouse.Divide((float)_plot.ScaleFactor));
        Coordinates coordinates = hasMouse
            ? _plot.GetCoordinates(_mouse!.Value, _overlay.Axes.XAxis, _overlay.Axes.YAxis)
            : default;

        switch (_mode)
        {
            case CurveMeasurementMode.MouseCoordinates:
                if (hasMouse) state = state with { Point = coordinates };
                readout = new(Strings.PointerCoordinates, target, FormatXY("", hasMouse ? coordinates : null), "", "", "");
                break;
            case CurveMeasurementMode.NearestPoint:
                Coordinates? nearest = null;
                if (hasMouse && selected is { IsVisible: true, History.Count: > 0 })
                {
                    double xUnits = Math.Abs(selected.XAxis.GetCoordinateDistance(1 / (float)_plot.ScaleFactor, rect));
                    double yUnits = Math.Abs(selected.YAxis.GetCoordinateDistance(1 / (float)_plot.ScaleFactor, rect));
                    if (CurveMeasurementQuery.TryGetNearestPoint(selected.History, coordinates.X, coordinates.Y,
                        xUnits, yUnits, NearestPointRadius, out int index, out double value))
                    {
                        nearest = new(index, value);
                        state = state with { Point = nearest };
                    }
                }
                readout = new(Strings.NearestPoint, target,
                    FormatXY("", nearest), "", "", "");
                break;
            case CurveMeasurementMode.VerticalCursors:
                double? valueA = GetCursorValue(selected, _cursorA);
                double? valueB = GetCursorValue(selected, _cursorB);
                state = state with
                {
                    IntersectionA = valueA.HasValue ? new Coordinates(_cursorA, valueA.Value) : null,
                    IntersectionB = valueB.HasValue ? new Coordinates(_cursorB, valueB.Value) : null
                };
                readout = new(Strings.VerticalCursors, target,
                    FormatCursorXY("A", _cursorA, valueA), FormatCursorXY("B", _cursorB, valueB),
                    "ΔX (B − A) = " + Format(_initializeCursors ? null : _cursorB - _cursorA),
                    "ΔY (B − A) = " + Format(valueB - valueA));
                break;
            case CurveMeasurementMode.HorizontalCursors:
                readout = new(Strings.HorizontalCursors, target,
                    "A  Y = " + Format(_initializeCursors ? null : _cursorA),
                    "B  Y = " + Format(_initializeCursors ? null : _cursorB), "",
                    "ΔY (B − A) = " + Format(_initializeCursors ? null : _cursorB - _cursorA));
                break;
            default:
                readout = CurveMeasurementReadout.Empty;
                break;
        }

        return Publish(state, readout) || changed;
    }

    private bool Publish(CurveMeasurementOverlayState state, CurveMeasurementReadout readout)
    {
        bool changed = _overlay.State != state;
        _overlay.State = state;
        if (_readout != readout)
        {
            _readout = readout;
            _publishReadout(readout);
            changed = true;
        }
        return changed;
    }

    private double? GetCursorValue(CurveMeasurementTarget? target, double x) =>
        !_initializeCursors && target?.IsVisible == true &&
        CurveMeasurementQuery.TryGetIntersection(target.History, x, out double y) ? y : null;

    private string FormatCursorXY(string label, double x, double? y) =>
        label + "  X = " + Format(_initializeCursors ? null : x) + "\n    Y = " + Format(y);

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
