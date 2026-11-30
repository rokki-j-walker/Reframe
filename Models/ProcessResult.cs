namespace WallLift.Models;

public sealed class ProcessResult
{
    public string Status { get; set; } = "";
    public string? OutputPath { get; set; }
    public string? Error { get; set; }
}
