using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using UniversalHost.ViewModels.Documents;

namespace UniversalHost.Views.Controls;

/// <summary>每个状态字统一绘制，所有位共用一个别名编辑框。</summary>
public sealed class BitColumnPanel : Decorator
{
    private const int Rows = 16;
    private const double AliasWidth = 110;
    private readonly Dictionary<string, TextLayout> _texts = [];
    private BitsMonitorLayout.BitsMonitorSymbol? _symbol;
    private int _editing = -1;
    private double _height;
    private TextBox Editor => (TextBox)Child!;
    private double NameWidth => ShowName ? 36 : 0;
    private double ColumnWidth => NameWidth + (ShowAlias ? AliasWidth : 0) + (ShowValue ? 10 : 0) + 1;

    public static readonly StyledProperty<bool> ShowNameProperty =
        AvaloniaProperty.Register<BitColumnPanel, bool>(nameof(ShowName));
    public static readonly StyledProperty<bool> ShowAliasProperty =
        AvaloniaProperty.Register<BitColumnPanel, bool>(nameof(ShowAlias));
    public static readonly StyledProperty<bool> ShowValueProperty =
        AvaloniaProperty.Register<BitColumnPanel, bool>(nameof(ShowValue));
    public static readonly StyledProperty<IBrush?> BorderBrushProperty =
        Border.BorderBrushProperty.AddOwner<BitColumnPanel>();

    public bool ShowName { get => GetValue(ShowNameProperty); set => SetValue(ShowNameProperty, value); }
    public bool ShowAlias { get => GetValue(ShowAliasProperty); set => SetValue(ShowAliasProperty, value); }
    public bool ShowValue { get => GetValue(ShowValueProperty); set => SetValue(ShowValueProperty, value); }
    public IBrush? BorderBrush { get => GetValue(BorderBrushProperty); set => SetValue(BorderBrushProperty, value); }

    static BitColumnPanel()
    {
        AffectsMeasure<BitColumnPanel>(ShowNameProperty, ShowAliasProperty, ShowValueProperty);
        AffectsRender<BitColumnPanel>(ShowNameProperty, ShowAliasProperty, ShowValueProperty, BorderBrushProperty);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Editor.LostFocus += EndEdit;
        SetSymbol(DataContext as BitsMonitorLayout.BitsMonitorSymbol);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Editor.LostFocus -= EndEdit;
        SetSymbol(null);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (this.IsAttachedToVisualTree()) SetSymbol(DataContext as BitsMonitorLayout.BitsMonitorSymbol);
    }

    private void SetSymbol(BitsMonitorLayout.BitsMonitorSymbol? symbol)
    {
        if (_symbol != null)
            foreach (var bit in _symbol.Bits)
            {
                bit.PropertyChanged -= BitChanged;
                bit.AliasInfo.PropertyChanged -= AliasChanged;
            }
        HideEditor();
        _symbol = symbol;
        if (symbol != null)
            foreach (var bit in symbol.Bits)
            {
                bit.PropertyChanged += BitChanged;
                bit.AliasInfo.PropertyChanged += AliasChanged;
            }
        ClearText();
        InvalidateMeasure();
    }

    private void BitChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BitsMonitorLayout.BitStyle.ValueString)) InvalidateVisual();
    }

    private void AliasChanged(object? sender, PropertyChangedEventArgs e) => ClearText();

    private void ClearText()
    {
        foreach (var text in _texts.Values) text.Dispose();
        _texts.Clear();
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ShowAliasProperty)
        {
            Focusable = ShowAlias;
            if (!ShowAlias) HideEditor();
        }
        if (change.Property == TextElement.ForegroundProperty || change.Property == TextElement.FontSizeProperty ||
            change.Property == TextElement.FontFamilyProperty || change.Property == TextElement.FontWeightProperty ||
            change.Property == TextElement.FontStyleProperty || change.Property == TextElement.FontStretchProperty)
        {
            ClearText();
            InvalidateMeasure();
        }
    }

    private TextLayout Text(string value)
    {
        if (!_texts.TryGetValue(value, out var text))
        {
            var face = new Typeface(TextElement.GetFontFamily(this), TextElement.GetFontStyle(this),
                TextElement.GetFontWeight(this), TextElement.GetFontStretch(this));
            _texts[value] = text = new TextLayout(value, face, TextElement.GetFontSize(this), TextElement.GetForeground(this));
        }
        return text;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = _symbol?.Bits.Count ?? 0;
        _height = Math.Max(ShowAlias ? 18.6 : 0, ShowName || ShowValue ? Text("0").Height : 0) + 0.6;
        if (_editing >= 0) Editor.Measure(new Size(AliasWidth, _height));
        return new Size(ColumnWidth * ((count + Rows - 1) / Rows), _height * Math.Min(Rows, count));
    }

    private Rect AliasRect(int index) =>
        new(index / Rows * ColumnWidth + NameWidth, index % Rows * _height, AliasWidth, _height - 0.6);

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_editing >= 0) Editor.Arrange(AliasRect(_editing));
        return finalSize;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_symbol == null) return;
        var line = new Pen(BorderBrush, 0.6);
        for (int i = 0; i < _symbol.Bits.Count; i++)
        {
            var bit = _symbol.Bits[i];
            double x = i / Rows * ColumnWidth, y = i % Rows * _height;
            context.FillRectangle(bit.BackgroundBrush, new Rect(x, y, ColumnWidth, _height));
            context.DrawLine(line, new Point(x, y + _height - 0.3), new Point(x + ColumnWidth, y + _height - 0.3));
            context.DrawLine(line, new Point(x + ColumnWidth - 0.5, y), new Point(x + ColumnWidth - 0.5, y + _height));
            if (ShowName) DrawText(bit.Name, x, NameWidth);
            if (ShowAlias && i != _editing)
            {
                var rect = AliasRect(i);
                context.DrawLine(line, rect.TopLeft, rect.BottomLeft);
                context.DrawLine(line, rect.TopRight, rect.BottomRight);
                DrawText(bit.AliasInfo.Alias, rect.X + 0.5, AliasWidth - 1);
            }
            if (ShowValue) DrawText(bit.ValueString, x + ColumnWidth - 11, 10, true);

            void DrawText(string value, double left, double width, bool center = false)
            {
                if (value.Length == 0) return;
                var text = Text(value);
                using var clip = context.PushClip(new Rect(left, y, width, _height));
                text.Draw(context, new Point(left + (center ? (width - text.Width) / 2 : 0), y + (_height - text.Height) / 2));
            }
        }
    }

    private int AliasAt(Point point)
    {
        if (!ShowAlias || _symbol == null || _height <= 0) return -1;
        int index = (int)(point.X / ColumnWidth) * Rows + (int)(point.Y / _height);
        return index >= 0 && index < _symbol.Bits.Count && AliasRect(index).Contains(point) ? index : -1;
    }

    private void Edit(int index)
    {
        _editing = index;
        Editor.DataContext = _symbol!.Bits[index].AliasInfo;
        Editor.IsVisible = true;
        IsTabStop = false;
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void EndEdit(object? sender, RoutedEventArgs e) => HideEditor();

    private void HideEditor()
    {
        if (_editing < 0) return;
        _editing = -1;
        Editor.IsVisible = false;
        Editor.DataContext = null;
        IsTabStop = true;
        InvalidateVisual();
    }

    // 指针进入别名时就放好原生编辑框，保留拖选文字和右键菜单。
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Editor.IsFocused || e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        int index = AliasAt(e.GetPosition(this));
        if (index == _editing) return;
        if (index >= 0) Edit(index);
        else HideEditor();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (!Editor.IsFocused) HideEditor();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetPosition(this);
        int index = AliasAt(point);
        if (index < 0 || index == _editing || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Edit(index);
        Editor.Focus();
        var alias = _symbol!.Bits[index].AliasInfo.Alias;
        Editor.CaretIndex = alias.Length == 0 ? 0 :
            Text(alias).HitTestPoint(new Point(point.X - AliasRect(index).X, 0)).TextPosition;
        Editor.ClearSelection();
        e.Handled = true;
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (e.Source != this || e.NavigationMethod != NavigationMethod.Tab || _symbol?.Bits.Count is not > 0) return;
        Edit(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? _symbol.Bits.Count - 1 : 0);
        Editor.Focus(NavigationMethod.Tab);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key != Key.Tab || _editing < 0 || _symbol == null) return;
        int next = _editing + (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
        if (next < 0 || next >= _symbol.Bits.Count) return;
        Edit(next);
        Editor.SelectAll();
        e.Handled = true;
    }
}
