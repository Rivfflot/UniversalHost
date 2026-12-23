using Avalonia;
using Avalonia.Controls;
using System;

namespace UniversalHost.Views.Controls;

public sealed class ToolTipTextBlock : TextBlock
{
    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override Size MeasureOverride(Size availableSize)
    {
        // 弹窗按物理像素取整后可能略窄，预留空间避免最后一个词被挤到未测量的下一行。
        const double reserve = 2;
        var size = base.MeasureOverride(availableSize.WithWidth(Math.Max(0, availableSize.Width - reserve)));
        return size.WithWidth(size.Width + reserve);
    }
}
