namespace WallLift.Models;

public class ProcessingStats
{
    public int TotalCount { get; set; }
    public int DoneCount { get; set; }
    public int CopiedCount { get; set; }
    public int ProcessedCount { get; set; }
    public int ErrorCount { get; set; }
    public List<string> CopiedFiles { get; } = new();
    public List<string> ProcessedFiles { get; } = new();
    public List<string> ErrorFiles { get; } = new();

    public int TotalPercent => TotalCount <= 0 ? 0 : (int)(DoneCount * 100.0 / TotalCount);
    public int CopiedPercent => TotalCount <= 0 ? 0 : (int)(CopiedCount * 100.0 / TotalCount);
    public int ProcessedPercent => TotalCount <= 0 ? 0 : (int)(ProcessedCount * 100.0 / TotalCount);
    public int ErrorPercent => TotalCount <= 0 ? 0 : (int)(ErrorCount * 100.0 / TotalCount);
}