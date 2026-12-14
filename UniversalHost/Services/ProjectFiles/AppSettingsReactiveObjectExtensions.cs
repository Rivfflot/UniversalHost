using DynamicData;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reactive.Linq;
using System.Reflection;
using System.Threading;
using UniversalHost.Models;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace UniversalHost.Services;

public static class AppSettingsReactiveObjectExtensions
{
    public static IDisposable SubscribeToAllChanges(
        this ReactiveObject root,
        Action callback)
    {
        // 递归地获取所有嵌套的 ReactiveObject 的 Changed 事件流和 SourceList 变化流
        var allChanges = GetAllChanges(root);

        // 只忽略订阅时同步发出的集合快照，保留初始化后的第一笔用户修改。
        var initialized = false;
        var subscription = Observable.Merge(allChanges)
            .Where(_ => Volatile.Read(ref initialized))
            //.Do(_ => Debug.WriteLine($"Change detected in {root.GetType().Name}")) // 可选：用于调试哪些对象触发了变更
            .Throttle(TimeSpan.FromSeconds(1)) // 1s 防抖
            .Subscribe(_ =>
            {
                Debug.WriteLine("Auto save triggered."); // 确保这个回调被触发
                callback();
            });
        Volatile.Write(ref initialized, true);
        return subscription;
    }
    private static IEnumerable<IObservable<RxVoid>> GetAllChanges(object obj, HashSet<object>? visited = null)
    {
        visited ??= new HashSet<object>();

        if (obj == null || obj is Type)
            yield break;

        // 如果已经访问过，直接返回，避免无限递归
        if (!visited.Add(obj))
            yield break;

        if (obj is MonitorConfig monitor)
        {
            yield return monitor.Committed.Select(_ => RxVoid.Default);
            yield break;
        }

        if (obj is ReactiveObject reactiveObj)
        {
            yield return reactiveObj.Changed.Select(_ => RxVoid.Default);
        }

        if (obj is ISourceList<string> paths)
            yield return paths.Connect().Select(_ => RxVoid.Default);

        //添加SourceCache
        if (obj is ISourceCache<UserSymbolInfo, Guid> userSymbolCache)
        {
            yield return Observable.Merge(
                userSymbolCache.Connect().Select(_ => RxVoid.Default),
                userSymbolCache.Connect()
                    .MergeMany(item => item.Changed.Select(_ => RxVoid.Default))
            );
        }

        if (obj is ISourceCache<UserCommand, byte> userCommandCache)
        {
            yield return Observable.Merge(
                userCommandCache.Connect().Select(_ => RxVoid.Default),
                userCommandCache.Connect()
                    .MergeMany(item => item.Changed.Select(_ => RxVoid.Default))
            );
        }

        //添加其他项
        var properties = obj.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);

        foreach (var prop in properties)
        {
            // 根符号列表由已持久化的固件快照派生，不应为每个根符号建立自动保存订阅。
            if (obj is DeviceConfig && prop.Name == nameof(DeviceConfig.Symbols))
                continue;
            if (prop.GetIndexParameters().Length > 0)
                continue;

            if (prop.DeclaringType?.IsGenericParameter == true)
                continue;

            object? value;
            try
            {
                value = prop.GetValue(obj);
            }
            catch
            {
                continue;
            }

            if (value != null)
            {
                foreach (var observable in GetAllChanges(value, visited))
                {
                    yield return observable;
                }
            }
        }
    }


}
