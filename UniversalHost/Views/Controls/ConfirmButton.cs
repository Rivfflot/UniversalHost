using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using System;

namespace UniversalHost.Views.Controls;

internal sealed class ConfirmationBehavior
{
    private readonly Control _owner;
    private readonly Action<bool> _setConfirming;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private IDisposable? _width;
    private bool _enterPressed;

    public ConfirmationBehavior(Control owner, Action<bool> setConfirming)
    {
        _owner = owner;
        _setConfirming = setConfirming;
        _timer.Tick += (_, _) => Reset();
        owner.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        owner.AddHandler(InputElement.KeyUpEvent, OnKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        owner.LostFocus += (_, _) => _enterPressed = false;
        owner.DetachedFromVisualTree += (_, _) =>
        {
            _enterPressed = false;
            Reset();
        };
        owner.PropertyChanged += (_, change) =>
        {
            if (change.Property == InputElement.IsEffectivelyEnabledProperty && !owner.IsEffectivelyEnabled)
                Reset();
        };
    }

    public bool TryConfirm()
    {
        if (!_owner.IsEffectivelyEnabled)
            return false;

        if (_timer.IsEnabled)
        {
            Reset();
            return true;
        }

        // Keep the second click target in place when the label gets shorter.
        _width = _owner.SetValue(Control.MinWidthProperty, Math.Max(_owner.MinWidth, _owner.Bounds.Width), BindingPriority.Animation);
        _timer.Start();
        _setConfirming(true);
        return false;
    }

    public void Reset()
    {
        if (!_timer.IsEnabled)
            return;

        _timer.Stop();
        _setConfirming(false);
        _width?.Dispose();
        _width = null;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // Ignore Enter auto-repeat before the control handles the key.
        if (e.Key != Key.Enter)
            return;

        if (_enterPressed)
            e.Handled = true;
        _enterPressed = true;
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            _enterPressed = false;
    }
}

public sealed class ConfirmButton : Button
{
    public static readonly StyledProperty<string?> LabelProperty =
        AvaloniaProperty.Register<ConfirmButton, string?>(nameof(Label));

    public static readonly StyledProperty<object?> ConfirmationContextProperty =
        AvaloniaProperty.Register<ConfirmButton, object?>(nameof(ConfirmationContext));

    private readonly ConfirmationBehavior _confirmation;

    public ConfirmButton()
    {
        _confirmation = new ConfirmationBehavior(this, confirming =>
        {
            PseudoClasses.Set(":confirming", confirming);
            Classes.Set("accent", confirming);
        });
        PropertyChanged += (_, change) =>
        {
            if (change.Property == ConfirmationContextProperty || change.Property == CommandParameterProperty)
                _confirmation.Reset();
        };
    }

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

    protected override void OnClick()
    {
        if (_confirmation.TryConfirm())
            base.OnClick();
    }
}

public sealed class ConfirmMenuItem : MenuItem
{
    private readonly ConfirmationBehavior _confirmation;
    private IDisposable? _header;
    private MenuBase? _menu;
    private MenuItem? _parentItem;

    public ConfirmMenuItem()
    {
        StaysOpenOnClick = true;
        _confirmation = new ConfirmationBehavior(this, SetConfirming);
        PropertyChanged += (_, change) =>
        {
            if (change.Property == DataContextProperty || change.Property == CommandProperty ||
                (change.Property == IsSelectedProperty && !IsSelected))
                _confirmation.Reset();
        };
    }

    protected override Type StyleKeyOverride => typeof(MenuItem);

    protected override void OnClick(RoutedEventArgs e)
    {
        var menu = _menu;
        if (!_confirmation.TryConfirm())
        {
            e.Handled = true;
            return;
        }

        base.OnClick(e);
        menu?.Close();
    }

    private void SetConfirming(bool confirming)
    {
        PseudoClasses.Set(":confirming", confirming);
        if (confirming)
        {
            _menu = this.FindLogicalAncestorOfType<MenuBase>();
            if (_menu != null)
                _menu.Closed += MenuClosed;
            _parentItem = Parent as MenuItem;
            if (_parentItem != null)
                _parentItem.PropertyChanged += ParentItemChanged;
            _header = SetValue(HeaderProperty, this.FindResource("L.Confirm"), BindingPriority.Animation);
            return;
        }

        if (_menu != null)
            _menu.Closed -= MenuClosed;
        if (_parentItem != null)
            _parentItem.PropertyChanged -= ParentItemChanged;
        _menu = null;
        _parentItem = null;
        _header?.Dispose();
        _header = null;
    }

    private void MenuClosed(object? sender, RoutedEventArgs e) => _confirmation.Reset();

    private void ParentItemChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsSubMenuOpenProperty && e.NewValue is false)
            _confirmation.Reset();
    }
}
