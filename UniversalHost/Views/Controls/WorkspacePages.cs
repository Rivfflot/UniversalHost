using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Dock.Controls.DeferredContentControl;
using Dock.Model.Core;
using Dock.Model.ReactiveUI.Controls;
using System.Collections.Specialized;

namespace UniversalHost.Views.Controls;

/// <summary>只保留已访问的工作区。每个页面固定自己的数据上下文，避免继承当前标签。</summary>
public sealed class WorkspacePages : Panel
{
    public static readonly StyledProperty<object?> ActiveProperty =
        AvaloniaProperty.Register<WorkspacePages, object?>(nameof(Active));
    public static readonly StyledProperty<IDataTemplate?> PageTemplateProperty =
        AvaloniaProperty.Register<WorkspacePages, IDataTemplate?>(nameof(PageTemplate));

    public object? Active
    {
        get => GetValue(ActiveProperty);
        set => SetValue(ActiveProperty, value);
    }

    public IDataTemplate? PageTemplate
    {
        get => GetValue(PageTemplateProperty);
        set => SetValue(PageTemplateProperty, value);
    }

    private INotifyCollectionChanged? _tabs;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ShowActive();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ResetPages();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ActiveProperty && change.Property != PageTemplateProperty) return;
        if (change.Property == PageTemplateProperty) ResetPages();
        if (VisualRoot != null) ShowActive();
    }

    private void ResetPages()
    {
        if (_tabs != null) _tabs.CollectionChanged -= TabsChanged;
        _tabs = null;
        Children.Clear();
    }

    private void TabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (sender is not System.Collections.Generic.IList<IDockable> tabs) return;
        for (int i = Children.Count - 1; i >= 0; i--)
            if (Children[i].DataContext is IDockable page && !tabs.Contains(page))
                Children.RemoveAt(i);
    }

    private void ShowActive()
    {
        var active = Active;
        if (active is IDockable { Owner: IDock { Id: DockFactory.RootTabId } owner } &&
            owner.VisibleDockables is INotifyCollectionChanged tabs && tabs != _tabs)
        {
            ResetPages();
            _tabs = tabs;
            _tabs.CollectionChanged += TabsChanged;
        }

        Control? selected = null;
        for (int i = Children.Count - 1; i >= 0; i--)
        {
            var child = Children[i];
            if (ReferenceEquals(child.DataContext, active)) selected = child;
            else if (_tabs != null && child.DataContext is DocumentDock) child.IsVisible = false;
            else Children.RemoveAt(i);
        }

        if (selected != null) selected.IsVisible = true;
        else if (active != null)
            Children.Add(new DeferredContentControl { DataContext = active, ContentTemplate = PageTemplate, Content = active });
    }
}
