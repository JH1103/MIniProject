using System.Globalization;
using System.Text;
using MIniProject.Models;
using MIniProject.ViewModels;

namespace MIniProject.Services;

/// <summary>Builds the filtered Reports CSV export from the same models the Reports page renders.</summary>
public static class ReportCsvBuilder
{
    public const int MaxBookingRows = 5000;

    public static string Build(ReportsIndexViewModel report, IReadOnlyList<Booking> bookings, bool bookingsTruncated, string clubName)
    {
        var filter = report.Filter;
        var sb = new StringBuilder();

        Row(sb, clubName, "Reports export");
        Row(sb, "Date range", ReportExportLabels.DateRange(report));
        Row(sb, "Modules", ReportExportLabels.Modules(filter));
        Row(sb, "View", ReportExportLabels.View(filter));
        Row(sb, "Generated (UTC)", report.GeneratedAtUtc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));

        var cards = report.Summaries.ToDictionary(c => c.ModuleNumber);
        foreach (var moduleNumber in filter.SelectedModules)
        {
            var moduleName = ReportFilterViewModel.ModuleOptions.First(m => m.Number == moduleNumber).Name;
            sb.AppendLine();
            Row(sb, $"Module {moduleNumber}", moduleName);

            if (filter.ShowSummaries && cards.TryGetValue(moduleNumber, out var card))
            {
                Row(sb, "Summary", card.Title);
                if (!string.IsNullOrWhiteSpace(card.ScopeNote))
                    Row(sb, "Scope", card.ScopeNote);
                if (!string.IsNullOrWhiteSpace(card.EmptyInRangeMessage))
                    Row(sb, "Note", card.EmptyInRangeMessage);
                Row(sb, "Metric", "Value");
                foreach (var m in card.Metrics)
                    Row(sb, m.IsSnapshot ? m.Label + " (as of now)" : m.Label, m.Value);
                foreach (var b in card.Breakdown)
                    Row(sb, $"{card.BreakdownTitle}: {b.Label}", b.Count.ToString(CultureInfo.InvariantCulture));
            }

            if (filter.ShowCharts)
            {
                var chart = ModuleChartInfo.For(moduleNumber, report.Dashboard);
                if (filter.ShowSummaries) sb.AppendLine();
                Row(sb, "Chart data", chart.Title);
                Row(sb, chart.Description);
                Row(sb, chart.LabelHeader, chart.ValueHeader);
                foreach (var p in chart.Points)
                    Row(sb, p.Label, chart.ValueIsMoney
                        ? p.Value.ToString("0.00", CultureInfo.InvariantCulture)
                        : p.Value.ToString("0", CultureInfo.InvariantCulture));
                if (chart.Points.Count == 0)
                    Row(sb, "(no data)");
            }

            if (moduleNumber == 1)
            {
                sb.AppendLine();
                Row(sb, "Bookings", filter.Range.IsActive ? $"created {filter.Range.Label}" : "all dates (most recent first)");
                if (bookingsTruncated)
                    Row(sb, "Note", $"Limited to the {MaxBookingRows:N0} most recent bookings.");
                Row(sb, "Id", "Facility", "Member", "StartUtc", "EndUtc", "Status", "Amount", "CreatedUtc");
                foreach (var b in bookings)
                {
                    Row(sb,
                        b.Id.ToString(CultureInfo.InvariantCulture),
                        b.Facility?.Name,
                        b.Member?.FullName,
                        b.StartUtc.ToString("u", CultureInfo.InvariantCulture),
                        b.EndUtc.ToString("u", CultureInfo.InvariantCulture),
                        b.Status.ToString(),
                        b.Amount.ToString(CultureInfo.InvariantCulture),
                        b.CreatedAt.ToString("u", CultureInfo.InvariantCulture));
                }
            }
        }

        return sb.ToString();
    }

    private static void Row(StringBuilder sb, params string?[] cells) =>
        sb.AppendLine(string.Join(",", cells.Select(Cell)));

    private static string Cell(string? value)
    {
        value ??= string.Empty;
        // Neutralise spreadsheet formulas in text cells; leave plain numbers (e.g. -5) alone.
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r'
            && !decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            value = "'" + value;
        }

        return value.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
    }
}

/// <summary>Human-readable descriptions of the active filter, shared by the PDF and CSV exports.</summary>
public static class ReportExportLabels
{
    public static string DateRange(ReportsIndexViewModel report)
    {
        var range = report.Filter.Range;
        if (range.IsActive) return range.Label + " (UTC)";
        return report.Filter.ShowCharts && report.Dashboard.WindowEndUtc != default
            ? $"Default period (summaries live; charts last {report.Dashboard.WindowDays} days, " +
              $"{report.Dashboard.WindowStartUtc:dd MMM yyyy} – {report.Dashboard.WindowEndUtc:dd MMM yyyy} UTC)"
            : "Default period (live figures)";
    }

    public static string Modules(ReportFilterViewModel filter) =>
        string.Join("; ", filter.SelectedModules.Select(n =>
            $"Module {n} {ReportFilterViewModel.ModuleOptions.First(m => m.Number == n).Name}"));

    public static string View(ReportFilterViewModel filter) => filter.ViewMode switch
    {
        ReportViewModes.Summary => "Summary only",
        ReportViewModes.Chart => "Charts only",
        _ => "Summary + charts"
    };

    public static string StaffActivityDateRange(StaffActivityFilterViewModel filter) =>
        filter.FromDate is { } from && filter.ToDate is { } to
            ? $"{from:dd MMM yyyy} – {to:dd MMM yyyy} (UTC)"
            : "Default period";

    public static string StaffActivityStaff(StaffActivityFilterViewModel filter)
    {
        var selected = filter.StaffOptions.FirstOrDefault(o => o.Selected && !string.IsNullOrEmpty(o.Value));
        if (selected is not null) return selected.Text;
        return string.IsNullOrWhiteSpace(filter.StaffUserId) ? "All staff / admin" : filter.StaffUserId.Trim();
    }

    public static string StaffActivityMember(StaffActivityFilterViewModel filter) =>
        string.IsNullOrWhiteSpace(filter.MemberQuery) ? "All members" : $"\"{filter.MemberQuery.Trim()}\"";

    public static string StaffActivityAction(StaffActivityFilterViewModel filter) => filter.ActionType switch
    {
        StaffActivityActionType.MemberCheckIn => "Member check-in",
        StaffActivityActionType.EquipmentPickup => "Equipment taken",
        _ => "All actions"
    };
}
