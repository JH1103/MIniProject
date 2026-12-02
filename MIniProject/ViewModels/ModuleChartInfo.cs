namespace MIniProject.ViewModels;

/// <summary>
/// Title, description and underlying data of one module chart. Shared by the Reports page
/// (chart panels) and the PDF / CSV exports so all three describe the chart identically.
/// </summary>
public class ModuleChartInfo
{
    public int ModuleNumber { get; init; }
    public string ModuleName { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string LabelHeader { get; init; } = "Label";
    public string ValueHeader { get; init; } = "Count";
    public bool ValueIsMoney { get; init; }
    public List<ModuleChartPoint> Points { get; init; } = [];

    public static ModuleChartInfo For(int moduleNumber, AdminHomeDashboardViewModel d)
    {
        var period = d.IsFiltered ? "in " + d.RangeLabel : "in the last " + d.WindowDays + " days";
        var moduleName = ReportFilterViewModel.ModuleOptions.FirstOrDefault(m => m.Number == moduleNumber).Name ?? string.Empty;

        static List<ModuleChartPoint> Counts(IEnumerable<NamedCountStat> items) =>
            items.Select(x => new ModuleChartPoint(x.Label, x.Count, x.Count.ToString("N0"))).ToList();

        switch (moduleNumber)
        {
            case 1:
                return new ModuleChartInfo
                {
                    ModuleNumber = 1,
                    ModuleName = moduleName,
                    Title = "Bookings over time",
                    Description = $"Facility bookings created {period}.",
                    LabelHeader = "Period",
                    ValueHeader = "Bookings",
                    Points = Counts(d.BookingsByDay)
                };
            case 2:
                return new ModuleChartInfo
                {
                    ModuleNumber = 2,
                    ModuleName = moduleName,
                    Title = "Facility utilisation",
                    Description = $"Share of non-cancelled bookings per facility, bookings created {period}.",
                    LabelHeader = "Facility",
                    ValueHeader = "Bookings",
                    Points = Counts(d.FacilityUsage)
                };
            case 3:
                return new ModuleChartInfo
                {
                    ModuleNumber = 3,
                    ModuleName = moduleName,
                    Title = "Active subscriptions by plan",
                    Description = "Current active, unexpired subscriptions per membership plan (snapshot as of now, not affected by the date range).",
                    LabelHeader = "Plan",
                    ValueHeader = "Active subscriptions",
                    Points = Counts(d.MembersByPlan)
                };
            case 4:
                return new ModuleChartInfo
                {
                    ModuleNumber = 4,
                    ModuleName = moduleName,
                    Title = "Check-ins handled by staff",
                    Description = $"Member check-ins processed per staff / admin {period}.",
                    LabelHeader = "Staff / admin",
                    ValueHeader = "Check-ins",
                    Points = Counts(d.CheckInsByStaff)
                };
            case 5:
                return new ModuleChartInfo
                {
                    ModuleNumber = 5,
                    ModuleName = moduleName,
                    Title = "Revenue trend",
                    Description = d.IsFiltered
                        ? $"Completed payments (MYR) per {d.RevenueBucket} {period}."
                        : "Completed payments (MYR) per month over the last 6 months.",
                    LabelHeader = d.IsFiltered ? (d.RevenueBucket == "day" ? "Day" : "Month") : "Month",
                    ValueHeader = "Revenue (MYR)",
                    ValueIsMoney = true,
                    Points = d.RevenueByMonth.Select(x => new ModuleChartPoint(x.Label, x.Amount, x.Amount.ToString("N2"))).ToList()
                };
            default:
                throw new ArgumentOutOfRangeException(nameof(moduleNumber));
        }
    }
}

public record ModuleChartPoint(string Label, decimal Value, string ValueText);
