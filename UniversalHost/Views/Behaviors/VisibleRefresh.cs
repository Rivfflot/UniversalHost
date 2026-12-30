using Avalonia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Linq;

namespace UniversalHost.Views.Behaviors;

internal static class VisibleRefresh
{
    // 仅在挂载期间使用。页面隐藏和 MDI 窗口最小化都应停止计时，恢复后读取最新采样。
    public static IDisposable Start(Visual view, int milliseconds, Action<bool> refresh)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(milliseconds)
        };
        timer.Tick += (_, _) =>
        {
            if (view.IsEffectivelyVisible) refresh(false);
        };
        void Resume()
        {
            if (timer.IsEnabled && view.IsEffectivelyVisible) refresh(true);
        }
        var visibility = view.GetSelfAndVisualAncestors()
            .Select(v => v.GetObservable(Visual.IsVisibleProperty))
            .CombineLatest(values => values.All(visible => visible))
            .DistinctUntilChanged()
            .Subscribe(visible =>
            {
                timer.IsEnabled = visible;
                // 等父控件的可见性传播完成，首帧不必等下一个刷新周期。
                if (visible) Dispatcher.UIThread.Post(Resume, DispatcherPriority.Render);
            });
        return Disposable.Create(() =>
        {
            visibility.Dispose();
            timer.Stop();
        });
    }
}
