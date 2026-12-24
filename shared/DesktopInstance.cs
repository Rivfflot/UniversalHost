using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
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

    private DesktopInstance(string id, string address, string recordPath)
    {
        Id = id;
        Address = address;
        RecordPath = recordPath;
    }

    private FileStream? _registration;
    public string Id { get; }
    public string Address { get; }
    public string RecordPath { get; }

    public static DesktopInstance Create(string id)
    {
        var directory = RegistryDirectory(create: true)!;
        var key = Guid.NewGuid().ToString("N");
        var address = OperatingSystem.IsWindows() ? WindowsAddress(key) : CreateUnixAddress(key);
        return new(id, address, Path.Combine(directory, key + RecordExtension));
    }

    public void Register()
    {
        // Windows 直接禁止删除。Unix 先锁定临时文件再发布，避免清理时抢先删除。
        var path = OperatingSystem.IsWindows() ? RecordPath : RecordPath + ".tmp";
        _registration = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        try
        {
            if (!OperatingSystem.IsWindows() && !TryLock(_registration.SafeFileHandle, exclusive: false))
                throw new IOException("Cannot lock the MCP instance record.");

            JsonSerializer.Serialize(_registration, new Registration(Id, Address));
            _registration.Flush();
            if (!OperatingSystem.IsWindows()) File.Move(path, RecordPath);
        }
        catch
        {
            _registration.Dispose();
            _registration = null;
            TryDelete(path);
            throw;
        }
    }

    public void Unregister()
    {
        if (_registration == null) return;
        _registration.Dispose();
        _registration = null;
        TryDelete(RecordPath);
    }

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

    public static void CleanupInstances()
    {
        foreach (var path in RecordPaths())
        {
            if (OperatingSystem.IsWindows())
            {
                TryDelete(path);
                continue;
            }

            // Unix 允许 unlink 已打开的文件，必须持有独占锁才能清理。
            try
            {
                using var stream = OpenRecord(path);
                if (!TryLock(stream.SafeFileHandle, exclusive: true)) continue;
                var instance = ReadRecord(stream);
                File.Delete(path);
                instance?.RemoveSocket();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool TryLock(SafeFileHandle handle, bool exclusive)
    {
        const int sharedLock = 1, exclusiveLock = 2, nonBlocking = 4;
        int operation = (exclusive ? exclusiveLock : sharedLock) | nonBlocking;
        return (OperatingSystem.IsMacOS() ? FlockMacOS(handle, operation) : FlockLinux(handle, operation)) == 0;
    }

    [DllImport("libc.so.6", EntryPoint = "flock")]
    private static extern int FlockLinux(SafeFileHandle handle, int operation);

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "flock")]
    private static extern int FlockMacOS(SafeFileHandle handle, int operation);

    private static IEnumerable<string> RecordPaths()
    {
        var directory = RegistryDirectory(create: false);
        if (directory == null) yield break;
        foreach (var path in Directory.EnumerateFiles(directory, "*" + RecordExtension))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _))
                yield return path;
    }

    public static IEnumerable<DesktopInstance> ReadAll()
    {
        foreach (var path in RecordPaths())
        {
            DesktopInstance? instance;
            try
            {
                using var stream = OpenRecord(path);
                instance = ReadRecord(stream);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (instance != null) yield return instance;
        }
    }

    private static FileStream OpenRecord(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static DesktopInstance? ReadRecord(FileStream stream)
    {
        Registration? record;
        try { record = JsonSerializer.Deserialize<Registration>(stream); }
        catch (JsonException) { return null; }

        if (record?.Instance == null || record.Address == null) return null;
        var id = record.Instance.AsSpan();
        int separator = id.IndexOf('-');
        if (separator < 1 || !int.TryParse(id[..separator], NumberStyles.None, CultureInfo.InvariantCulture, out int prefix)
            || prefix <= 0 || !Guid.TryParseExact(id[(separator + 1)..], "N", out _)) return null;
        var key = Path.GetFileNameWithoutExtension(stream.Name);
        if (OperatingSystem.IsWindows() ? record.Address != WindowsAddress(key) : !IsUnixAddress(record.Address, key))
            return null;
        return new(record.Instance, record.Address, stream.Name);
    }

    private static string? RegistryDirectory(bool create)
    {
        var path = LocalUserFiles.McpInstances;
        if (OperatingSystem.IsWindows())
        {
            if (create) Directory.CreateDirectory(path);
            return Directory.Exists(path) ? path : null;
        }

        var directory = new DirectoryInfo(path);
        if (directory.LinkTarget != null) throw new IOException("The MCP instance directory cannot be a symbolic link.");
        if (create) Directory.CreateDirectory(path, PrivateDirectory);
        if (!Directory.Exists(path)) return null;
        if (File.GetUnixFileMode(path) != PrivateDirectory) throw new IOException("Only the current user may access the MCP instance directory.");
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
            throw new IOException("Cannot create the MCP socket directory.", new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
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
