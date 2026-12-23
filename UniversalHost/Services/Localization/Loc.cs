using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using System;
using System.Globalization;

namespace UniversalHost.Services.Localization;

/// <summary>Only display text changes. Number parsing, formatting and protocol data keep their original culture.</summary>
internal static class Loc
{
    private static ResourceDictionary? _resources;
    internal static event Action? Changed;

    internal static void Apply(string? preference)
    {
        Dispatcher.UIThread.VerifyAccess();
        var previous = LanguageCatalog.Current;
        LanguageCatalog.Select(preference, CultureInfo.CurrentUICulture);
        if (_resources != null && ReferenceEquals(previous, LanguageCatalog.Current)) return;

        var resources = new ResourceDictionary();
        foreach (var (key, value) in LanguageCatalog.Current)
            resources.Add(key.StartsWith("StringTextFlyout", StringComparison.Ordinal) ||
                          key.StartsWith("StringDatePicker", StringComparison.Ordinal) ? key : "L." + key, value);

        var merged = Application.Current!.Resources.MergedDictionaries;
        if (_resources == null) merged.Add(resources);
        else merged[merged.IndexOf(_resources)] = resources;
        _resources = resources;
        Changed?.Invoke();
    }
}
