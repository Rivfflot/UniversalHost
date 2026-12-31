using ReactiveUI;
using ReactiveUI.SourceGenerators;

namespace UniversalHost.ViewModels.Windows;

public partial class RenameWindowViewModel(string currentName) : ReactiveObject
{
    [Reactive(nameof(CanConfirm))] private string _newName = currentName;
    private bool CanConfirm => !string.IsNullOrWhiteSpace(NewName);

    [ReactiveCommand(CanExecute = nameof(CanConfirm))]
    private string? Confirm() => NewName;

    [ReactiveCommand]
    private string? Cancel() => null;
}
