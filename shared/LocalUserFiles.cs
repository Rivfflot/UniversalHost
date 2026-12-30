using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using UniversalHost.Localization;

namespace UniversalHost.Local;

internal static class LocalUserFiles
{
    private static string UserDirectory
    {
        get
        {
            var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify);
            if (!Path.IsPathFullyQualified(localData)) throw new IOException(Strings.LocalDataNotFound);
            return Path.Combine(localData, "UniversalHost");
        }
    }

    public static string McpInstances => Path.Combine(UserDirectory, "mcp-instances");
    private static string SettingsPath => Path.Combine(UserDirectory, "user-settings.json");
    private static string RecentProjectsPath => Path.Combine(UserDirectory, "recent-projects.json");

    internal sealed class UserSettings
    {
        public string Language { get; set; } = "system";
        public bool McpEnabled { get; set; } = true;
    }

    private static readonly SemaphoreSlim SettingsWriteLock = new(1, 1);
    internal static UserSettings Settings { get; private set; } = new();
    internal static Exception? SettingsLoadError { get; private set; }

    internal static Task LoadSettingsAsync() => Task.Run(() =>
    {
        SettingsLoadError = null;
        try
        {
            Settings = JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(SettingsPath))
                ?? throw new JsonException(Strings.EmptyUserSettings);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            Settings = new();
        }
        catch (Exception ex)
        {
            // 读取失败后，保存语言偏好时不能意外启用 MCP。
            Settings = new() { McpEnabled = false };
            SettingsLoadError = ex;
        }
    });

    internal static async Task SaveSettingsAsync()
    {
        // 在等待写锁前保存本次修改的完整快照。
        var snapshot = new UserSettings { Language = Settings.Language, McpEnabled = Settings.McpEnabled };
        await SettingsWriteLock.WaitAsync().ConfigureAwait(false);
        try { await Task.Run(() => WriteJson(SettingsPath, snapshot)).ConfigureAwait(false); }
        finally { SettingsWriteLock.Release(); }
    }

    public static Task<string[]> LoadRecentProjectsAsync() => Task.Run<string[]>(() =>
    {
        try
        {
            return JsonSerializer.Deserialize<string[]>(File.ReadAllText(RecentProjectsPath)) ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    });

    public static Task SaveRecentProjectsAsync(string[] paths) =>
        Task.Run(() => WriteJson(RecentProjectsPath, paths));

    private static void WriteJson<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
