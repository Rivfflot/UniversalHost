using System.IO.Compression;
using System.Text.Json.Nodes;
using UniversalHost.Models;
using UniversalHost.Localization;

namespace UniversalHost.ProjectConverter.Migrations;

internal sealed class Version3To4Migration : IProjectMigration
{
    public int FromVersion => 3;
    public int ToVersion => 4;

    public async Task<IReadOnlyList<ProjectConversionRemoval>> ApplyAsync(
        ZipArchive archive, string projectPath, CancellationToken token)
    {
        var settings = await ProjectJson.ReadAsync(archive, "settings.json", token);
        var firmware = Extract("DeviceConfig", "FirmwareSnapshots");
        if (!settings.Remove("MonitorConfig", out var node) || node is not JsonObject monitor)
            throw new InvalidDataException(Strings.MissingMonitorConfig);
        if (monitor["Channels"] is not JsonArray)
            throw new InvalidDataException(Strings.InvalidChannelList);
        if (monitor["MonitoredSymbols"] is not JsonArray variables)
            throw new InvalidDataException(Strings.MissingMonitoredSymbols);
        var calibration = Extract("CalibrateConfig", "CalibratedSymbols");
        settings.Remove("CalibrateConfig");
        foreach (var row in Rows(variables, "MonitoredSymbols"))
        {
            row.Remove("MinValue");
            row.Remove("MaxValue");
            row.Remove("AdditiveStep");
            row.Remove("MultiplicativeStep");
        }
        foreach (var row in Rows(calibration, "CalibratedSymbols"))
        {
            row.Remove("IsMonitored");
            row.Remove("ChannelId");
            row["AdditiveStep"] ??= "1";
            row["MultiplicativeStep"] ??= "2";
        }

        await ProjectJson.WriteAsync(archive, ProjectEntryNames.Firmware, firmware, token);
        await ProjectJson.WriteAsync(archive, ProjectEntryNames.Monitoring, monitor, token);
        await ProjectJson.WriteAsync(archive, ProjectEntryNames.Calibration, calibration, token);
        await ProjectJson.WriteAsync(archive, ProjectEntryNames.General, settings, token);
        archive.GetEntry("settings.json")!.Delete();
        return [];

        JsonArray Extract(string config, string list)
        {
            if (!settings.TryGetPropertyValue(config, out var node)) return [];
            if (node is not JsonObject section) throw new InvalidDataException(Strings.InvalidConfigSection(config));
            if (!section.Remove(list, out var value) || value is null) return [];
            return value as JsonArray ?? throw new InvalidDataException(Strings.InvalidVariableList(list));
        }

        IEnumerable<JsonObject> Rows(JsonArray rows, string list)
        {
            foreach (var item in rows)
            {
                token.ThrowIfCancellationRequested();
                yield return item as JsonObject ?? throw new InvalidDataException(Strings.InvalidVariableInList(list));
            }
        }
    }
}
