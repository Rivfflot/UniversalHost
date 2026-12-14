using ScottPlot;
using ScottPlot.Plottables;
using System;
using System.Collections.Generic;

namespace UniversalHost.Services.Plotting;

internal sealed class CurveScanLineLabels : IPlottable
{
    private const float RowHeight = 18;
    private const float LabelPadding = 2;
    private readonly List<(VerticalLine Line, LabelStyle Label)> _labels = [];
    private readonly List<(int Row, float Left, float Right)> _occupied = [];

    public bool IsVisible { get; set; } = true;
    public IAxes Axes { get; set; } = new Axes();
    public IEnumerable<LegendItem> LegendItems => LegendItem.None;
    public AxisLimits GetAxisLimits() => AxisLimits.NoLimits;

    public void Add(ushort channelId, VerticalLine line) =>
        _labels.Add((line, new LabelStyle
        {
            Text = channelId.ToString(),
            Alignment = Alignment.UpperCenter,
            ForeColor = Colors.White,
            BackgroundColor = new Color("#A71D31"),
            FontSize = 11,
            Bold = true,
            PixelPadding = new(LabelPadding)
        }));

    public void Remove(VerticalLine line) => _labels.RemoveAll(item => ReferenceEquals(item.Line, line));

    public void Render(RenderPack rp)
    {
        _occupied.Clear();
        var rect = rp.DataRect;
        foreach (var (line, label) in _labels)
        {
            if (!line.IsVisible) continue;
            float x = line.Axes.XAxis.GetPixel(line.X, rect);
            if (!float.IsFinite(x) || !rect.ContainsX(x)) continue;

            float halfWidth = label.Measure(rp.Paint).Width / 2 + LabelPadding + 1;
            if (halfWidth * 2 > rect.Width) continue;
            x = Math.Clamp(x, rect.Left + halfWidth, rect.Right - halfWidth);
            float left = x - halfWidth, right = x + halfWidth;
            int row = 0;
            // 同一屏幕位置的扫描线共用 X 像素，编号逐行向下排开。
            while (IsOccupied(row, left, right))
                row++;
            float y = rect.Top + 2 + row * RowHeight;
            if (y + RowHeight > rect.Bottom) continue;
            _occupied.Add((row, left, right));
            label.Render(rp.Canvas, new Pixel(x, y), rp.Paint);
        }
    }

    private bool IsOccupied(int row, float left, float right)
    {
        foreach (var bounds in _occupied)
            if (bounds.Row == row && bounds.Left < right && bounds.Right > left)
                return true;
        return false;
    }
}
