using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System;

namespace UniversalHost.Views.Controls;

public sealed class ConfirmButton : Button
{
    public static readonly StyledProperty<string?> LabelProperty =
        AvaloniaProperty.Register<ConfirmButton, string?>(nameof(Label));

    public static readonly StyledProperty<object?> ConfirmationContextProperty =
        AvaloniaProperty.Register<ConfirmButton, object?>(nameof(ConfirmationContext));

    private readonly DispatcherTimer _confirmationTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private IDisposable? _confirmationWidth;
    private bool _enterPressed;

    public ConfirmButton() => _confirmationTimer.Tick += (_, _) => ResetConfirmation();

    public string? Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public object? ConfirmationContext
    {
        get => GetValue(ConfirmationContextProperty);
        set => SetValue(ConfirmationContextProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            // Avalonia activates on Enter key-down, including auto-repeat.
            if (_enterPressed)
            {
                e.Handled = true;
                return;
            }
            _enterPressed = true;
        }
        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            _enterPressed = false;
        base.OnKeyUp(e);
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        _enterPressed = false;
        base.OnLostFocus(e);
    }

    protected override void OnClick()
    {
        if (!IsEffectivelyEnabled)
            return;

        if (_confirmationTimer.IsEnabled)
        {
            ResetConfirmation();
            base.OnClick();
            return;
        }

        // Keep the second click target in place when the label gets shorter.
        _confirmationWidth = SetValue(MinWidthProperty, Math.Max(MinWidth, Bounds.Width), BindingPriority.Animation);
        _confirmationTimer.Start();
        PseudoClasses.Set(":confirming", true);
        Classes.Set("accent", true);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ConfirmationContextProperty ||
            change.Property == CommandParameterProperty ||
            (change.Property == IsEffectivelyEnabledProperty && !IsEffectivelyEnabled))
            ResetConfirmation();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ResetConfirmation();
        base.OnDetachedFromVisualTree(e);
    }

    private void ResetConfirmation()
    {
        if (!_confirmationTimer.IsEnabled)
            return;

        _confirmationTimer.Stop();
        PseudoClasses.Set(":confirming", false);
        Classes.Set("accent", false);
        _confirmationWidth?.Dispose();
        _confirmationWidth = null;
    }
}
