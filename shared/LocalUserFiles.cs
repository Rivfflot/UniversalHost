using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace UniversalHost.Local;

internal static class LocalUserFiles
{
    private static string UserDirectory
    {
        get
        {
            var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify);
            if (!Path.IsPathFullyQualified(localData)) throw new IOException("无法找到当前用户的本地应用数据目录");
            return Path.Combine(localData, "UniversalHost");
        }
    }

    public static string McpInstances => Path.Combine(UserDirectory, "mcp-instances");
    private static string SettingsPath => Path.Combine(UserDirectory, "user-settings.json");
    private static string RecentProjectsPath => Path.Combine(UserDirectory, "recent-projects.json");

    internal sealed class UserSettings
    {
        public bool McpEnabled { get; set; } = true;
    }

    public static Task<UserSettings> LoadSettingsAsync() => Task.Run(() =>
    {
        try
        {
            return JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(SettingsPath))
                ?? throw new JsonException("用户设置不能为空");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new UserSettings();
        }
    });

    public static Task SaveSettingsAsync(UserSettings settings) =>
        Task.Run(() => WriteJson(SettingsPath, settings));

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
