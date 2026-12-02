using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace MIniProject.ViewModels;

public static class ReportPresets
{
    public const string Today = "today";
    public const string Last7Days = "last7";
    public const string Last30Days = "last30";
    public const string ThisMonth = "thisMonth";
    public const string LastMonth = "lastMonth";
    public const string ThisYear = "thisYear";
    public const string Custom = "custom";

    public static readonly IReadOnlyList<(string Value, string Text)> All =
    [
        ("", "Default (all time / last 90 days)"),
        (Today, "Today"),
        (Last7Days, "Last 7 days"),
        (Last30Days, "Last 30 days"),
        (ThisMonth, "This month"),
        (LastMonth, "Last month"),
        (ThisYear, "This year"),
        (Custom, "Custom")
    ];
}

public static class ReportViewModes
{
    public const string Both = "both";
    public const string Summary = "summary";
    public const string Chart = "chart";
}

/// <summary>Query-string filter for the admin Reports page (GET, shareable).</summary>
public class ReportFilterViewModel
{
    public const int MaxRangeDays = 366 * 5;

    public static readonly IReadOnlyList<(int Number, string Name)> ModuleOptions =
    [
        (1, "Booking Management"),
        (2, "Facility & Inventory Registry"),
        (3, "Membership & Subscription"),
        (4, "Visitor Access & Check-in"),
        (5, "Payment & Billing")
    ];

    public string? Preset { get; set; }

    [DataType(DataType.Date)]
    public DateTime? From { get; set; }

    [DataType(DataType.Date)]
    public DateTime? To { get; set; }

    /// <summary>Selected module numbers (1-5); empty means all modules.</summary>
    public List<int> Modules { get; set; } = [];

    /// <summary>"summary", "chart" or "both" (default).</summary>
    public string? View { get; set; }

    [BindNever, ValidateNever]
    public ReportRange Range { get; set; } = ReportRange.None;

    public IReadOnlyList<int> SelectedModules
    {
        get
        {
            var picked = Modules.Where(m => m is >= 1 and <= 5).Distinct().OrderBy(m => m).ToList();
            return picked.Count == 0 ? [1, 2, 3, 4, 5] : picked;
        }
    }

    public bool AllModules => SelectedModules.Count == ModuleOptions.Count;

    public bool ShowsModule(int number) => SelectedModules.Contains(number);

    public string ViewMode => View?.ToLowerInvariant() switch
    {
        ReportViewModes.Summary => ReportViewModes.Summary,
        ReportViewModes.Chart => ReportViewModes.Chart,
        _ => ReportViewModes.Both
    };

    public bool ShowSummaries => ViewMode != ReportViewModes.Chart;
    public bool ShowCharts => ViewMode != ReportViewModes.Summary;

    /// <summary>Selected modules as "Module 1 · Booking Management" entries (all five when none are picked).</summary>
    public IReadOnlyList<string> SelectedModuleNames =>
        ModuleOptions.Where(m => ShowsModule(m.Number)).Select(m => $"Module {m.Number} · {m.Name}").ToList();

    /// <summary>"All modules" or the names of the selected modules only (used by the print header).</summary>
    public string ModulesPrintLabel => AllModules ? "All modules" : string.Join("; ", SelectedModuleNames);

    public string ViewLabel => ViewMode switch
    {
        ReportViewModes.Summary => "Summary only",
        ReportViewModes.Chart => "Charts only",
        _ => "Summary + charts"
    };

    public bool IsDefault => !Range.IsActive && AllModules && ViewMode == ReportViewModes.Both;

    /// <summary>Human-readable description of the active module / view selection.</summary>
    public string SelectionLabel
    {
        get
        {
            var modules = AllModules
                ? "All modules"
                : "Module " + string.Join(", ", SelectedModules);
            var view = ViewMode switch
            {
                ReportViewModes.Summary => "summary only",
                ReportViewModes.Chart => "charts only",
                _ => "summary and charts"
            };
            return $"{modules} · {view}";
        }
    }
}

/// <summary>
/// Resolved UTC date range. <see cref="FromUtc"/> is inclusive, <see cref="ToExclusiveUtc"/> exclusive
/// (the start of the day after the chosen "To" date).
/// </summary>
public class ReportRange
{
    public static readonly ReportRange None = new() { Label = "Default period" };

    public bool IsActive { get; init; }
    public DateTime FromUtc { get; init; }
    public DateTime ToExclusiveUtc { get; init; }
    public string Label { get; init; } = string.Empty;
    public string? Error { get; init; }
    public string DatesLabel { get; init; } = string.Empty;
    public string? PresetName { get; init; }

    /// <summary>The applied dates then the preset, e.g. "03 Nov 2026 – 02 Dec 2026 (Last 30 days)".</summary>
    public string PrintLabel => IsActive
        ? $"{DatesLabel} ({PresetName ?? "Custom range"})"
        : "All time / last 90 days";

    public DateTime ToInclusiveDate => IsActive ? ToExclusiveUtc.AddDays(-1) : FromUtc;
    public int Days => IsActive ? (int)(ToExclusiveUtc - FromUtc).TotalDays : 0;

    /// <summary>The same-length period immediately before this range.</summary>
    public (DateTime FromUtc, DateTime ToExclusiveUtc) Previous => IsActive ? (FromUtc.AddDays(-Days), FromUtc) : (FromUtc, FromUtc);

    public static ReportRange Resolve(string? preset, DateTime? from, DateTime? to, DateTime nowUtc)
    {
        var today = DateTime.SpecifyKind(nowUtc.Date, DateTimeKind.Utc);
        preset = string.IsNullOrWhiteSpace(preset) ? null : preset.Trim();

        if (preset is null && from is null && to is null)
        {
            return None;
        }

        DateTime start, endInclusive;
        string? presetName = null;

        switch (preset)
        {
            case ReportPresets.Today:
                start = endInclusive = today;
                presetName = "Today";
                break;
            case ReportPresets.Last7Days:
                start = today.AddDays(-6);
                endInclusive = today;
                presetName = "Last 7 days";
                break;
            case ReportPresets.Last30Days:
                start = today.AddDays(-29);
                endInclusive = today;
                presetName = "Last 30 days";
                break;
            case ReportPresets.ThisMonth:
                start = new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc);
                endInclusive = today;
                presetName = "This month";
                break;
            case ReportPresets.LastMonth:
                var thisMonth = new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc);
                start = thisMonth.AddMonths(-1);
                endInclusive = thisMonth.AddDays(-1);
                presetName = "Last month";
                break;
            case ReportPresets.ThisYear:
                start = new DateTime(today.Year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                endInclusive = today;
                presetName = "This year";
                break;
            case null:
            case ReportPresets.Custom:
                if (from is null || to is null)
                {
                    return Invalid("Choose both a From and a To date for a custom range.");
                }

                start = DateTime.SpecifyKind(from.Value.Date, DateTimeKind.Utc);
                endInclusive = DateTime.SpecifyKind(to.Value.Date, DateTimeKind.Utc);
                if (start > endInclusive)
                {
                    return Invalid("The From date must be on or before the To date.");
                }

                break;
            default:
                return Invalid("Unknown date range preset.");
        }

        var exclusive = endInclusive.AddDays(1);
        if ((exclusive - start).TotalDays > ReportFilterViewModel.MaxRangeDays)
        {
            return Invalid("The date range cannot be longer than 5 years.");
        }

        var dates = start == endInclusive
            ? $"{start:dd MMM yyyy}"
            : $"{start:dd MMM yyyy} – {endInclusive:dd MMM yyyy}";
        return new ReportRange
        {
            IsActive = true,
            FromUtc = start,
            ToExclusiveUtc = exclusive,
            Label = presetName is null ? dates : $"{presetName} ({dates})",
            DatesLabel = dates,
            PresetName = presetName
        };

        static ReportRange Invalid(string message) => new() { Label = None.Label, Error = message };
    }
}
