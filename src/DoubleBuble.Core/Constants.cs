namespace DoubleBuble.Core;

/// <summary>Catalog file_type values.</summary>
public static class FileTypes
{
    public const string Photo = "photo";
    public const string Video = "video";
    public const string Ebook = "ebook";
    public const string Other = "other";
}

/// <summary>scans.status values.</summary>
public static class ScanStatuses
{
    public const string Running = "running";
    public const string Ok = "ok";
    public const string Aborted = "aborted";
}

/// <summary>Config keys, defaults and environment variable names.</summary>
public static class ConfigKeys
{
    public const string ConnectionStringEnv = "DOUBLEBUBLE__ConnectionString";
    public const string ConfigOptionName = "--config";
    public const string DefaultConfigDir = "DoubleBuble";
    public const string DefaultConfigFile = "doublebuble.json";
}
