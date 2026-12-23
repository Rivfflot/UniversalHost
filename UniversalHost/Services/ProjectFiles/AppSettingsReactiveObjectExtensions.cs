using DynamicData;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reactive.Linq;
using System.Reflection;
using System.Threading;
using UniversalHost.Models;
using UniversalHost.Models.ProjectConfiguration;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace UniversalHost.Services.ProjectFiles;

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
        {
            yield return paths.Connect().Select(_ => RxVoid.Default);
            yield break;
        }

        if (obj is ISourceCache<UserSymbolInfo, Guid> symbols)
        {
            yield return ObserveCache(symbols);
            yield break;
        }

        if (obj is ISourceCache<UserCommand, byte> commands)
        {
            yield return ObserveCache(commands);
            yield break;
        }

        // 只读取可订阅的子配置和集合，避免执行序列化快照等无关 getter。
        foreach (var prop in obj.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var type = prop.PropertyType;
            if (!typeof(ReactiveObject).IsAssignableFrom(type) &&
                !typeof(ISourceList<string>).IsAssignableFrom(type) &&
                !typeof(ISourceCache<UserSymbolInfo, Guid>).IsAssignableFrom(type) &&
                !typeof(ISourceCache<UserCommand, byte>).IsAssignableFrom(type))
                continue;
            if (!prop.CanRead || prop.GetIndexParameters().Length != 0)
                continue;

            object? child;
            try
            {
                child = prop.GetValue(obj);
            }
            catch
            {
                continue;
            }
            if (child == null)
                continue;

            foreach (var observable in GetAllChanges(child, visited))
                yield return observable;
        }
    }

    // 集合变更和成员变更共用一次连接，移除成员时由 MergeMany 释放订阅。
    private static IObservable<RxVoid> ObserveCache<T, TKey>(ISourceCache<T, TKey> cache)
        where T : ReactiveObject
        where TKey : notnull =>
        cache.Connect().Publish(changes => Observable.Merge(
            changes.Select(_ => RxVoid.Default),
            changes.MergeMany(item => item.Changed.Select(_ => RxVoid.Default))));
}
