using System.Text.Json.Serialization;
using UniversalHost.Localization;

namespace UniversalHost.Models;

public sealed class ProjectMetadata
{
    public const int CurrentFormatVersion = 4;
    public const int MinimumFormatVersion = 1;
    public const int DefaultMonitorSamples = 100_000;
    public const int MaximumMonitorSamples = 1_000_000;

    [JsonRequired]
    public int FormatVersion { get; init; } = CurrentFormatVersion;
    public string AppVersion { get; init; } = Strings.Unknown;
}
