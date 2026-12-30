using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using UniversalHost.Localization;
using UniversalHost.Models;
using UniversalHost.ProjectConverter.Migrations;

namespace UniversalHost.ProjectConverter;

public static class ProjectConversion
{
    private static string AppVersion { get; } = typeof(ProjectConversion).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? Strings.Unknown;

    private static readonly IProjectMigration[] Migrations = [new Version1To2Migration(), new Version2To3Migration(), new Version3To4Migration()];

    public static async Task<ProjectConversionResult> ConvertAsync(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        path = Path.GetFullPath(path);
        // 独占跨进程迁移锁；崩溃后只留下无锁文件，下次仍可重试。
        var lockPath = path + ".conversion.lock";
        using var conversionLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        var temporaryPath = Path.Combine(Path.GetDirectoryName(path)!, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            int originalVersion;
            byte[] originalHash;
            List<ProjectConversionRemoval> removedSymbols = [];
            // 原文件始终以只读方式打开，所有步骤均在同目录临时副本中执行。
            await using (var original = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true))
            {
                using (var archive = new ZipArchive(original, ZipArchiveMode.Read, leaveOpen: true))
                {
                    var metadata = await ProjectJson.ReadAsync(archive, ProjectEntryNames.Metadata, token);
                    originalVersion = metadata.Deserialize<ProjectMetadata>()?.FormatVersion
                        ?? throw new InvalidDataException(Strings.EmptyProjectMetadata);
                }
                var steps = GetMigrationChain(originalVersion);
                if (steps.Count == 0) return new(originalVersion, originalVersion, null);
                original.Position = 0;
                originalHash = await SHA256.HashDataAsync(original, token);
                original.Position = 0;
                await using var temporary = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, true);
                await original.CopyToAsync(temporary, token);
                temporary.Position = 0;
                using (var archive = new ZipArchive(temporary, ZipArchiveMode.Update, leaveOpen: true))
                {
                    var metadata = await ProjectJson.ReadAsync(archive, ProjectEntryNames.Metadata, token);
                    foreach (var step in steps)
                    {
                        token.ThrowIfCancellationRequested();
                        removedSymbols.AddRange(await step.ApplyAsync(archive, path, token));
                        metadata["FormatVersion"] = step.ToVersion;
                    }
                    metadata["AppVersion"] = AppVersion;
                    await ProjectJson.WriteAsync(archive, ProjectEntryNames.Metadata, metadata, token);
                }
                await temporary.FlushAsync(token);
                temporary.Flush(flushToDisk: true);
            }

            // 防止迁移期间其他程序保存了工程；失败时不能覆盖用户的新内容。
            await using var checkedOriginal = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 65536, true);
            var currentHash = await SHA256.HashDataAsync(checkedOriginal, token);
            if (!originalHash.AsSpan().SequenceEqual(currentHash))
                throw new IOException(Strings.ProjectModifiedDuringConversion);
            token.ThrowIfCancellationRequested();
            var extension = Path.GetExtension(path);
            var backupPath = path[..(path.Length - extension.Length)]
                + $"_v{originalVersion}_{DateTime.UtcNow:yyyyMMdd_HHmmss}_backup{extension}";
            // 同卷原子替换并备份；不使用先删除原文件再移动的降级路径。
            File.Replace(temporaryPath, path, backupPath);
            return new(originalVersion, ProjectMetadata.CurrentFormatVersion, backupPath) { RemovedSymbols = removedSymbols };
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    private static List<IProjectMigration> GetMigrationChain(int version)
    {
        if (version < ProjectMetadata.MinimumFormatVersion)
            throw new InvalidDataException(Strings.InvalidProjectFormatVersion);
        if (version > ProjectMetadata.CurrentFormatVersion)
            throw new InvalidDataException(Strings.ConverterFormatTooNew(version, ProjectMetadata.CurrentFormatVersion));
        List<IProjectMigration> steps = [];
        while (version < ProjectMetadata.CurrentFormatVersion)
        {
            var candidates = Migrations.Where(m => m.FromVersion == version).ToArray();
            if (candidates.Length != 1 || candidates[0].ToVersion != version + 1)
                throw new InvalidDataException(Strings.MissingConversionStep(version, version + 1));
            steps.Add(candidates[0]);
            version = candidates[0].ToVersion;
        }
        return steps;
    }
}
