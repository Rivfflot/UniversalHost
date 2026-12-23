using ReactiveUI;
using ReactiveUI.SourceGenerators;

namespace UniversalHost.Models.ProjectConfiguration;

public partial class McpPermissions : ReactiveObject
{
    [Reactive] private bool _startIap;
    [Reactive] private bool _writeCalibration;
    [Reactive] private bool _editLimits;
    [Reactive] private bool _runUserCommand;
}
