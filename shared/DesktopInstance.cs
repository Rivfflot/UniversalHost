using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace UniversalHost.Local;

internal sealed class DesktopInstance
{
    private const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const string SocketDirectoryPrefix = "/tmp/uh-mcp-";
    private const string RecordExtension = ".json";

    private DesktopInstance(string id, int pid, string address, string recordPath)
    {
        Id = id;
        Pid = pid;
        Address = address;
        RecordPath = recordPath;
    }

    public string Id { get; }
    public int Pid { get; }
    public string Address { get; }
    public string RecordPath { get; }

    public static DesktopInstance Create(string id)
    {
        var directory = RegistryDirectory(create: true)!;
        var key = Guid.NewGuid().ToString("N");
        var address = OperatingSystem.IsWindows() ? WindowsAddress(key) : CreateUnixAddress(key);
        return new(id, Environment.ProcessId, address, Path.Combine(directory, key + RecordExtension));
    }

    public void Register()
    {
        var temporary = RecordPath + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Registration(Id, Address)));
            File.Move(temporary, RecordPath);
        }
        finally { TryDelete(temporary); }
    }

    public void Unregister() => TryDelete(RecordPath);

    public void RemoveSocket()
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = new DirectoryInfo(Path.GetDirectoryName(Address)!);
        try
        {
            if (!directory.Exists || directory.LinkTarget != null || File.GetUnixFileMode(directory.FullName) != PrivateDirectory)
                return;
            File.Delete(Address);
            directory.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public bool RemoveIfExited()
    {
        try
        {
            using var process = Process.GetProcessById(Pid);
            if (!process.HasExited) return false;
        }
        catch (ArgumentException) { }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }

        Unregister();
        RemoveSocket();
        return true;
    }

    public static IEnumerable<DesktopInstance> ReadAll()
    {
        var directory = RegistryDirectory(create: false);
        if (directory == null) yield break;

        foreach (var path in Directory.GetFiles(directory, "*" + RecordExtension))
        {
            var key = Path.GetFileNameWithoutExtension(path);
            if (!Guid.TryParseExact(key, "N", out _)) continue;
            Registration? record;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                record = JsonSerializer.Deserialize<Registration>(stream);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { continue; }

            if (record?.Instance == null || record.Address == null) continue;
            var id = record.Instance.AsSpan();
            int separator = id.IndexOf('-');
            if (separator < 1 || !int.TryParse(id[..separator], NumberStyles.None, CultureInfo.InvariantCulture, out int pid)
                || pid <= 0 || !Guid.TryParseExact(id[(separator + 1)..], "N", out _)) continue;
            if (OperatingSystem.IsWindows() ? record.Address != WindowsAddress(key) : !IsUnixAddress(record.Address, key)) continue;
            yield return new(record.Instance, pid, record.Address, path);
        }
    }

    private static string? RegistryDirectory(bool create)
    {
        var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (!Path.IsPathFullyQualified(localData)) throw new IOException("无法找到当前用户的本地应用数据目录");
        var path = Path.Combine(localData, "UniversalHost", "mcp-instances");
        if (OperatingSystem.IsWindows())
        {
            if (create) Directory.CreateDirectory(path);
            return Directory.Exists(path) ? path : null;
        }

        var directory = new DirectoryInfo(path);
        if (directory.LinkTarget != null) throw new IOException("MCP 实例目录不能是符号链接");
        if (create) Directory.CreateDirectory(path, PrivateDirectory);
        if (!Directory.Exists(path)) return null;
        if (File.GetUnixFileMode(path) != PrivateDirectory) throw new IOException("MCP 实例目录需要仅当前用户可访问");
        return path;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string WindowsAddress(string key)
    {
        using var identity = WindowsIdentity.GetCurrent();
        return $"UniversalHost-{identity.User!.Value}-{key}";
    }

    private static string CreateUnixAddress(string key)
    {
        // Keep the whole path short even when HOME or TMPDIR exceeds macOS's 104-byte sun_path.
        // mkdtemp reserves a fresh, owner-only directory atomically in the system's shared /tmp.
        var template = Encoding.ASCII.GetBytes(SocketDirectoryPrefix + "XXXXXX\0");
        var result = OperatingSystem.IsMacOS() ? MakeTemporaryDirectoryMacOS(template) : MakeTemporaryDirectoryLinux(template);
        if (result == IntPtr.Zero)
            throw new IOException("无法创建 MCP 套接字目录", new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
        return Encoding.ASCII.GetString(template, 0, template.Length - 1) + "/" + key;
    }

    private static bool IsUnixAddress(string address, string key)
    {
        if (address.Length != SocketDirectoryPrefix.Length + 6 + 1 + key.Length ||
            !address.StartsWith(SocketDirectoryPrefix, StringComparison.Ordinal) ||
            !address.EndsWith("/" + key, StringComparison.Ordinal)) return false;
        foreach (char character in address.AsSpan(SocketDirectoryPrefix.Length, 6))
            if (!char.IsAsciiLetterOrDigit(character)) return false;
        return true;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [DllImport("libc.so.6", EntryPoint = "mkdtemp", SetLastError = true)]
    private static extern IntPtr MakeTemporaryDirectoryLinux([In, Out] byte[] template);

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "mkdtemp", SetLastError = true)]
    private static extern IntPtr MakeTemporaryDirectoryMacOS([In, Out] byte[] template);

    private sealed record Registration(string Instance, string Address);
}
