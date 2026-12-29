using AturArchive.Core.Enums;

namespace AturArchive.Core.Models;

/// <summary>Persisted user settings. Every property has a default so older/partial JSON files stay readable.</summary>
public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;

    // General
    public string DefaultExtractionFolder { get; set; } = "";
    public string DefaultCreationFolder { get; set; } = "";
    public bool OpenExtractedFolder { get; set; } = true;
    public bool ConfirmOverwrite { get; set; } = true;
    public bool RememberLastFolder { get; set; } = true;
    public string LastExtractionFolder { get; set; } = "";
    public string LastCreationFolder { get; set; } = "";
    public string LastOpenFolder { get; set; } = "";
    public bool ShowPreviewPane { get; set; } = false;

    // Appearance
    public ThemeMode Theme { get; set; } = ThemeMode.System;
    public double UiScale { get; set; } = 1.0;
    public ListDensity Density { get; set; } = ListDensity.Compact;

    // Extraction
    public OverwriteMode DefaultOverwrite { get; set; } = OverwriteMode.Ask;
    public bool PreserveFolderStructure { get; set; } = true;
    public int MaxExtractionSizeMb { get; set; } = 51200;
    public int MaxFileCount { get; set; } = 200000;
    public SymlinkPolicy SymlinkHandling { get; set; } = SymlinkPolicy.Skip;

    // Compression
    public ArchiveFormat DefaultFormat { get; set; } = ArchiveFormat.Zip;
    public CompressionLevel DefaultLevel { get; set; } = CompressionLevel.Normal;
    public CompressionMethod DefaultMethod { get; set; } = CompressionMethod.Default;
    public int DefaultSplitSizeMb { get; set; } = 0;

    // Performance
    public int ThreadCount { get; set; } = 0; // 0 = automatic
    public int BufferSizeKb { get; set; } = 80;
    public bool BackgroundProcessing { get; set; } = true;

    // Advanced
    public EnginePreference Engine { get; set; } = EnginePreference.Auto;
    public LogLevelSetting LogLevel { get; set; } = LogLevelSetting.Information;
    public string? SevenZipPath { get; set; }

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}
