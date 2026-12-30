using System.IO.Compression;
using System.Text.Json.Nodes;
using UniversalHost.Models;
using UniversalHost.Localization;

namespace UniversalHost.ProjectConverter.Migrations;

internal sealed class Version2To3Migration : IProjectMigration
{
    public int FromVersion => 2;
    public int ToVersion => 3;

    public async Task<IReadOnlyList<ProjectConversionRemoval>> ApplyAsync(
        ZipArchive archive, string projectPath, CancellationToken token)
    {
        var settings = await ProjectJson.ReadAsync(archive, "settings.json", token);
        if (!settings.ContainsKey("MonitorConfig"))
            settings["MonitorConfig"] = new JsonObject();
        if (settings["MonitorConfig"] is not JsonObject monitor)
            throw new InvalidDataException(Strings.MissingMonitorConfig);

        int samples = ProjectMetadata.DefaultMonitorSamples;
        if (monitor.TryGetPropertyValue("MaxSaveLen", out var length) &&
            (length is not JsonValue value || !value.TryGetValue(out samples) ||
             samples is < 1 or > ProjectMetadata.MaximumMonitorSamples))
            throw new InvalidDataException(Strings.InvalidChannelZeroHistory(length?.ToJsonString() ?? "null", ProjectMetadata.MaximumMonitorSamples));

        if (!monitor.ContainsKey("MonitoredSymbols"))
            monitor["MonitoredSymbols"] = new JsonArray();
        if (monitor["MonitoredSymbols"] is not JsonArray variables)
            throw new InvalidDataException(Strings.MissingMonitoredSymbols);
        foreach (var variable in variables)
        {
            token.ThrowIfCancellationRequested();
            if (variable is not JsonObject entry)
                throw new InvalidDataException(Strings.InvalidMonitorVariable);
            entry["ChannelId"] = 0;
        }

        monitor["Channels"] = new JsonArray(new JsonObject
        {
            ["ChannelId"] = 0,
            ["Alias"] = "",
            ["Description"] = "",
            ["Samples"] = samples
        });
        monitor.Remove("MaxSaveLen");
        await ProjectJson.WriteAsync(archive, "settings.json", settings, token);
        return [];
    }
}
