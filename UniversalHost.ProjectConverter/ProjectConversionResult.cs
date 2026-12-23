using System;
using System.Collections.Generic;

namespace UniversalHost.Models;

public sealed record ProjectConversionRemoval(Guid Id, string Group, string Name, string Source, string Reason);

public sealed record ProjectConversionResult(int FromVersion, int ToVersion, string? BackupPath)
{
    public IReadOnlyList<ProjectConversionRemoval> RemovedSymbols { get; init; } = [];
}
