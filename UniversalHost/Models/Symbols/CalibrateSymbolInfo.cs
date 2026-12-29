using ReactiveUI.SourceGenerators;

namespace UniversalHost.Models.Symbols;

public sealed partial class CalibrateSymbolInfo : UserSymbolInfo
{
    [Reactive] private double? _maxValue;
    [Reactive] private double? _minValue;

    [Reactive] private string _additiveStep = "1";
    [Reactive] private string _multiplicativeStep = "2";
}
