using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Threading.Tasks;
using UniversalHost.Models;

namespace UniversalHost.Services.ProjectFiles;

internal static class ProjectMetadataService
{
    private const string EntryName = "metadata.json";
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true
    };

    public static async Task SaveAsync(ZipArchive archive)
    {
        if (archive.Mode == ZipArchiveMode.Update)
            archive.GetEntry(EntryName)?.Delete();

        var entry = archive.CreateEntry(EntryName, CompressionLevel.Optimal);
        await using var stream = entry.Open();
        await JsonSerializer.SerializeAsync(stream, new ProjectMetadata { AppVersion = AppInfo.Version }, _jsonOptions);
    }

    public static ProjectMetadata Read(ZipArchive archive, bool allowOlderVersion = false)
    {
        var entry = archive.GetEntry(EntryName)
            ?? throw new InvalidDataException(Strings.MissingProjectMetadata);

        ProjectMetadata metadata;
        try
        {
            using var stream = entry.Open();
            metadata = JsonSerializer.Deserialize<ProjectMetadata>(stream)
                ?? throw new InvalidDataException(Strings.EmptyProjectMetadata);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(Strings.InvalidProjectMetadata, ex);
        }

        if (metadata.FormatVersion < ProjectMetadata.MinimumFormatVersion)
            throw new InvalidDataException(Strings.InvalidProjectFormatVersion);
        if (metadata.FormatVersion > ProjectMetadata.CurrentFormatVersion)
        {
            var savedAppVersion = string.IsNullOrWhiteSpace(metadata.AppVersion) ? Strings.Unknown : metadata.AppVersion;
            LogService.ForModule(LogModule.Project).Warning(
                Strings.LogProjectFormatTooNew,
                metadata.FormatVersion, ProjectMetadata.CurrentFormatVersion, savedAppVersion, AppInfo.Version);
            throw new InvalidDataException(
                Strings.ProjectVersionTooNew(savedAppVersion, AppInfo.Version));
        }

        if (!allowOlderVersion && metadata.FormatVersion < ProjectMetadata.CurrentFormatVersion)
            throw new InvalidDataException(Strings.ReopenTheProjectToUpgradeIt);

        return metadata;
    }
}
