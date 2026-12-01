namespace WallLift.Models;

public sealed class ProcessResult
{
    public string Status { get; set; } = "";
    public string? OutputPath { get; set; }
    /// <summary>Localized one-line summary shown in UI lists (LOC-02).</summary>
    public string? Error { get; set; }
    /// <summary>Raw technical detail; tooltip/log only, may be English.</summary>
    public string? Detail { get; set; }
}
