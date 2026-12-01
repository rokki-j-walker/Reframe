namespace WallLift.Models;

public class AppSettings
{
    // Processing settings
    public int MinWidth { get; set; } = 2560;
    public int MinHeight { get; set; } = 1080;
    public int JpegQuality { get; set; } = 100;
    public string OutputFormat { get; set; } = "jpg";
    public string OutputFolderName { get; set; } = "WallLift_result";
    public string? OutputBaseDir { get; set; }
    public bool UseAi { get; set; }
    public bool UseThreads { get; set; } = true;
    public int MaxWorkers { get; set; } = 4;
    public string AiExePath { get; set; } = "";
    public string AiModel { get; set; } = "realesrgan-x4plus";
    public int AiScale { get; set; } = 4;
    public bool KeepOriginalIfNoResize { get; set; } = true;
    public bool OverwriteFiles { get; set; }
    public bool AutoStyleAnalysis { get; set; }
    public bool AdvancedMonitoring { get; set; } = true;
    public bool SaveSettings { get; set; } = true;
    public int AiGpuId { get; set; }
    public int AiTileSize { get; set; } = 128;
    public string AiThreadConfig { get; set; } = "1:1:1";
    public double AiCooldownSeconds { get; set; } = 0.5;

    // Interface / program settings
    public string Language { get; set; } = "en";
    public string AppearanceMode { get; set; } = "System";
    public string SourceMode { get; set; } = "folder";
    public string SizePresetId { get; set; } = "wfhd";
    public string LastFolder { get; set; } = "";
    public bool WindowMaximized { get; set; }
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 920;
    public double WindowHeight { get; set; } = 580;
    public int SchemaVersion { get; set; } = 3;

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}
