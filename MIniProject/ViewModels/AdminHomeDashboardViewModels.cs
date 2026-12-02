namespace MIniProject.ViewModels;

/// <summary>
/// Per-module report data for the Admin dashboard and Reports page.
/// Each application module (1-5) exposes exactly one report; Module 6 (Reporting &amp; Analytics)
/// is the reporting layer itself and has no report of its own.
/// Window: last <see cref="WindowDays"/> days (UTC) unless noted otherwise.
/// </summary>
public class AdminHomeDashboardViewModel
{
    public int WindowDays { get; set; } = 90;

    /// <summary>True when an explicit date range from the Reports filter bar is applied.</summary>
    public bool IsFiltered { get; set; }

    /// <summary>Label of the applied date range (only meaningful when <see cref="IsFiltered"/>).</summary>
    public string RangeLabel { get; set; } = string.Empty;

    /// <summary>"day" or "month": bucket size of the Module 5 revenue chart.</summary>
    public string RevenueBucket { get; set; } = "month";

    public DateTime WindowStartUtc { get; set; }
    public DateTime WindowEndUtc { get; set; }

    public int BookingsInWindow { get; set; }
    public int CheckInsInWindow { get; set; }
    public int ActiveFacilities { get; set; }
    public int ActiveSubscriptions { get; set; }
    public decimal RevenueInWindow { get; set; }

    /// <summary>Module 1 · Booking Management: bookings created over time (bar).</summary>
    public List<NamedCountStat> BookingsByDay { get; set; } = [];

    /// <summary>Module 2 · Facility &amp; Inventory Registry: non-cancelled bookings per facility (pie).</summary>
    public List<NamedCountStat> FacilityUsage { get; set; } = [];

    /// <summary>Module 3 · Membership &amp; Subscription: active subscriptions per plan (bar).</summary>
    public List<NamedCountStat> MembersByPlan { get; set; } = [];

    /// <summary>Module 4 · Visitor Access &amp; Check-in: member check-ins handled per staff/admin (bar).</summary>
    public List<NamedCountStat> CheckInsByStaff { get; set; } = [];

    /// <summary>Module 5 · Payment &amp; Billing: completed payment revenue per month, last 6 months (bar).</summary>
    public List<NamedAmountStat> RevenueByMonth { get; set; } = [];
}

public class NamedCountStat
{
    public string Label { get; set; } = string.Empty;
    public int Count { get; set; }
}

public class NamedAmountStat
{
    public string Label { get; set; } = string.Empty;
    public decimal Amount { get; set; }
}
