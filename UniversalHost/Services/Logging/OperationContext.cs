using Serilog;
using System;

namespace UniversalHost.Services.Logging;

internal enum OperationSource { Ui, Mcp }

internal readonly record struct OperationContext(OperationSource Source, string Operation)
{
    public ILogger Result(string outcome, LogModule module = LogModule.Mcp) =>
        LogService.ForModule(module).ForContext("Source", Source.ToString())
            .ForContext("Operation", Operation).ForContext("Outcome", outcome);

    public static ILogger Ui(string operation, string outcome, LogModule module) =>
        new OperationContext(OperationSource.Ui, operation).Result(outcome, module);
}
