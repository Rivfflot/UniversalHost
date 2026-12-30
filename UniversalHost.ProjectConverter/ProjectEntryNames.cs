namespace UniversalHost.ProjectConverter;

/// <summary>工程 ZIP 容器内的条目名称，供工程读写和格式迁移共用。</summary>
public static class ProjectEntryNames
{
    public const string Metadata = "metadata.json";
    public const string General = "general.json";
    public const string Firmware = "firmware.json";
    public const string Monitoring = "monitoring.json";
    public const string Calibration = "calibration.json";
    public const string Layout = "layout.json";
    public const string Context = "context.json";
}
