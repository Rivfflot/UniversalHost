using Avalonia.Controls;
using Avalonia.Input;
using System;

namespace UniversalHost.Views.Tools;

public sealed class MonitorChannelNumber : NumericUpDown
{
    protected override Type StyleKeyOverride => typeof(NumericUpDown);

    public event EventHandler? ChannelNumberCommitted;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !e.Handled)
        {
            ChannelNumberCommitted?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        if (!IsKeyboardFocusWithin)
            ChannelNumberCommitted?.Invoke(this, EventArgs.Empty);

        base.OnLostFocus(e);
    }
}
