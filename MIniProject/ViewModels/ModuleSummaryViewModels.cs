namespace MIniProject.ViewModels;

/// <summary>Reports index page: per-module summary cards plus the existing per-module chart data.</summary>
public class ReportsIndexViewModel
{
    public AdminHomeDashboardViewModel Dashboard { get; set; } = new();
    public List<ModuleSummaryCard> Summaries { get; set; } = [];
    public DateTime GeneratedAtUtc { get; set; }
}

/// <summary>Compact summary report for one application module (Modules 1-5).</summary>
public class ModuleSummaryCard
{
    public int ModuleNumber { get; set; }
    public string ModuleName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Narrative { get; set; } = string.Empty;
    public List<SummaryMetric> Metrics { get; set; } = [];
    public string BreakdownTitle { get; set; } = string.Empty;
    public List<NamedCountStat> Breakdown { get; set; } = [];
}

public class SummaryMetric
{
    public string Label { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string? Hint { get; set; }

    /// <summary>Empty for neutral, "warn" for items needing attention, "good" for positive.</summary>
    public string Tone { get; set; } = string.Empty;
}
