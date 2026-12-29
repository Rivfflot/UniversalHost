using ReactiveUI;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using UniversalHost.Models.Symbols;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services;
using UniversalHost.Services.Localization;
using UniversalHost.Services.ProjectFiles;

namespace UniversalHost.ViewModels.Tools;

public sealed class SymbolNumberInputViewModel : ReactiveObject
{
    private long? _value;
    private readonly Action _changed;
    public long Minimum { get; }
    public long Maximum { get; }
    private readonly SymbolSelectionService.InputLabel _label;
    public string Label => _label.Text;
    public string Hint => Strings.AllowedRange(Minimum, Maximum);

    internal void RefreshLabel()
    {
        this.RaisePropertyChanged(nameof(Label));
        this.RaisePropertyChanged(nameof(Hint));
    }
    public long? Value
    {
        get => _value;
        set
        {
            if (_value == value) return;
            this.RaiseAndSetIfChanged(ref _value, value);
            _changed();
        }
    }
    public SymbolNumberInputViewModel(long value, long minimum, long maximum, SymbolSelectionService.InputLabel label, Action changed)
    {
        _value = value;
        Minimum = minimum;
        Maximum = maximum;
        _label = label;
        _changed = changed;
    }
}

public sealed class SymbolInputViewModel : ReactiveObject, IDisposable
{
    private readonly UserSymbolInfo _symbol;
    private readonly ProjectSettings _settings;
    private SymbolInputKind _kind;
    private string _error = "";
    private bool _applying;
    private IReadOnlyList<SymbolNumberInputViewModel> _inputs = [];
    public IReadOnlyList<SymbolNumberInputViewModel> Inputs
    {
        get => _inputs;
        private set => this.RaiseAndSetIfChanged(ref _inputs, value);
    }
    public string Error
    {
        get => _error;
        private set { this.RaiseAndSetIfChanged(ref _error, value); this.RaisePropertyChanged(nameof(HasError)); }
    }
    public bool HasError => Error.Length > 0;
    public bool CanEditInput => SymbolSelectionService.CanEditInput(_settings.DeviceConfig, _symbol);
    public SymbolInputKind Kind
    {
        get => _kind;
        set
        {
            if (!CanEditInput || value == _kind || value is not (SymbolInputKind.Offset or SymbolInputKind.ArrayIndex)) return;
            this.RaiseAndSetIfChanged(ref _kind, value);
            RefreshInputs();
            UpdateSymbol();
        }
    }
    public SymbolInputViewModel(UserSymbolInfo symbol)
    {
        _symbol = symbol;
        _settings = ProjectSaveService.Instance.Settings;
        Refresh();
        symbol.PropertyChanged += SymbolChanged;
        Loc.Changed += RefreshLanguage;
    }

    private void RefreshLanguage()
    {
        foreach (var input in Inputs) input.RefreshLabel();
    }

    private void SymbolChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_applying && e.PropertyName is nameof(UserSymbolInfo.InputKind) or nameof(UserSymbolInfo.MemberPath)
            or nameof(UserSymbolInfo.Offset) or nameof(UserSymbolInfo.Access) or nameof(UserSymbolInfo.Definition)
            or nameof(UserSymbolInfo.Address) or nameof(UserSymbolInfo.Size)) Refresh();
    }
    private void Refresh()
    {
        _kind = _symbol.InputKind;
        this.RaisePropertyChanged(nameof(Kind));
        this.RaisePropertyChanged(nameof(CanEditInput));
        RefreshInputs();
    }
    private void RefreshInputs()
    {
        try
        {
            var values = SymbolSelectionService.GetInputValues(_settings.DeviceConfig, _symbol, Kind);
            Inputs = values.Select(value =>
                new SymbolNumberInputViewModel(value.Value, value.Minimum, value.Maximum, value.Label, UpdateSymbol)).ToArray();
            Error = "";
        }
        catch (Exception ex) { Inputs = []; Error = ex.Message; }
    }
    private void UpdateSymbol()
    {
        if (_applying || !CanEditInput || Inputs.Count == 0) return;
        if (Inputs.Any(input => !input.Value.HasValue || input.Value < input.Minimum || input.Value > input.Maximum))
        {
            Error = Strings.EnterAllValuesAndCheckEach;
            return;
        }
        _applying = true;
        try
        {
            if (!ReferenceEquals(_settings, ProjectSaveService.Instance.Settings)) throw new InvalidOperationException(Strings.ProjectChanged);
            if (FirmwareImportCoordinator.Instance.IsBusy) throw new InvalidOperationException(Strings.WaitForFirmware);
            SymbolSelectionService.ApplyInput(_settings.DeviceConfig, _symbol, Kind, Inputs.Select(input => input.Value!.Value).ToArray());
            Error = "";
        }
        catch (Exception ex) { Error = ex.Message; }
        finally { _applying = false; }
    }
    public void Dispose()
    {
        Loc.Changed -= RefreshLanguage;
        _symbol.PropertyChanged -= SymbolChanged;
    }
}
