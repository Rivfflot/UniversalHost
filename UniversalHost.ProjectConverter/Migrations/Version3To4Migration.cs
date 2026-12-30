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
        foreach (var row in Rows("MonitorConfig", "MonitoredSymbols"))
        {
            row.Remove("MinValue");
            row.Remove("MaxValue");
            row.Remove("AdditiveStep");
            row.Remove("MultiplicativeStep");
        }
        foreach (var row in Rows("CalibrateConfig", "CalibratedSymbols"))
        {
            row.Remove("IsMonitored");
            row.Remove("ChannelId");
            row["AdditiveStep"] ??= "1";
            row["MultiplicativeStep"] ??= "2";
        }
        await ProjectJson.WriteAsync(archive, "settings.json", settings, token);
        return [];

        IEnumerable<JsonObject> Rows(string config, string list)
        {
            if (!settings.TryGetPropertyValue(config, out var node)) yield break;
            if (node is not JsonObject section) throw new InvalidDataException(Strings.InvalidConfigSection(config));
            if (section[list] is null) yield break;
            if (section[list] is not JsonArray rows) throw new InvalidDataException(Strings.InvalidVariableList(list));
            foreach (var item in rows)
            {
                token.ThrowIfCancellationRequested();
                yield return item as JsonObject ?? throw new InvalidDataException(Strings.InvalidVariableInList(list));
            }
        }
    }
}
