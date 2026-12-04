using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using MIniProject.Data;
using MIniProject.Models;
using MIniProject.ViewModels;

namespace MIniProject.Services;

public partial class ReportService
{
    private readonly ApplicationDbContext _db;
    private readonly UserManager<ApplicationUser> _userManager;

    public ReportService(ApplicationDbContext db, UserManager<ApplicationUser> userManager)
    {
        _db = db;
        _userManager = userManager;
    }

    public async Task<DashboardStats> GetDashboardStatsAsync(CancellationToken ct = default) =>
        await GetDashboardStatsAsync(null, ct);

    /// <summary>
    /// Dashboard / PDF statistics. When <paramref name="range"/> is active, revenue, booking totals,
    /// cancellation ratio, facility demand and peak hours cover bookings created (and payments completed)
    /// in that range; "now" figures (today, pending approvals, members, facilities) are unchanged.
    /// </summary>
    public async Task<DashboardStats> GetDashboardStatsAsync(ReportRange? range, CancellationToken ct = default)
    {
        var ranged = range is { IsActive: true };
        var rangeFrom = ranged ? range!.FromUtc : DateTime.MinValue;
        var rangeTo = ranged ? range!.ToExclusiveUtc : DateTime.MaxValue;
        IQueryable<Booking> ScopedBookings() => ranged
            ? _db.Bookings.Where(b => b.CreatedAt >= rangeFrom && b.CreatedAt < rangeTo)
            : _db.Bookings;

        var today = DateTime.UtcNow.Date;
        var tomorrow = today.AddDays(1);
        var monthStart = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var nextMonth = monthStart.AddMonths(1);

        var bookingsToday = await _db.Bookings.CountAsync(b =>
            b.StartUtc >= today && b.StartUtc < tomorrow && b.Status != BookingStatus.Cancelled, ct);

        var pendingApprovals = await _db.Bookings.CountAsync(b => b.Status == BookingStatus.Pending, ct);
        var activeMembers = await _db.Users.CountAsync(u => u.MembershipStatus == MembershipStatus.Active, ct);
        var totalFacilities = await _db.Facilities.CountAsync(f => f.IsActive, ct);
        var registeredMembers = await _db.Users.CountAsync(ct);

        var revenueFrom = ranged ? rangeFrom : monthStart;
        var revenueTo = ranged ? rangeTo : nextMonth;
        var revenueMonth = await _db.PaymentTransactions
            .Where(p => p.Status == PaymentStatus.Completed &&
                        p.CompletedAt != null &&
                        p.CompletedAt.Value >= revenueFrom &&
                        p.CompletedAt.Value < revenueTo)
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;

        var totalBookings = await ScopedBookings().CountAsync(b => b.Status != BookingStatus.Cancelled, ct);
        var confirmedBookings = await ScopedBookings().CountAsync(b =>
            b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.Completed, ct);
        var cancelledBookings = await ScopedBookings().CountAsync(b => b.Status == BookingStatus.Cancelled, ct);
        var cancellationRatio = totalBookings + cancelledBookings == 0
            ? 0m
            : Math.Round(100m * cancelledBookings / (totalBookings + cancelledBookings), 1);

        var facilityUsage = await ScopedBookings()
            .Where(b => b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.Completed)
            .GroupBy(b => b.Facility!.Name)
            .Select(g => new FacilityUsageStat
            {
                FacilityName = g.Key,
                BookingCount = g.Count(),
                Revenue = g.Sum(x => x.Amount)
            })
            .OrderByDescending(x => x.Revenue)
            .ThenByDescending(x => x.BookingCount)
            .Take(10)
            .ToListAsync(ct);

        var peakHours = await ScopedBookings()
            .Where(b => b.Status != BookingStatus.Cancelled)
            .GroupBy(b => b.StartUtc.Hour)
            .Select(g => new PeakHourStat { Hour = g.Key, Count = g.Count() })
            .OrderBy(x => x.Hour)
            .ToListAsync(ct);

        var membershipTiers = await _db.MembershipPlans
            .Where(p => p.IsActive)
            .Select(p => new MembershipTierStat
            {
                PlanName = p.Name,
                MemberCount = p.Subscriptions.Count(s => s.Status == MembershipStatus.Active && s.EndDate >= today),
                AdvanceBookingDays = p.AdvanceBookingDays,
                DiscountPercent = p.DiscountPercent
            })
            .OrderByDescending(p => p.DiscountPercent)
            .ToListAsync(ct);

        return new DashboardStats
        {
            BookingsToday = bookingsToday,
            PendingApprovals = pendingApprovals,
            ActiveMembers = activeMembers,
            RegisteredMembers = registeredMembers,
            TotalFacilities = totalFacilities,
            TotalBookings = confirmedBookings,
            CancellationRatio = cancellationRatio,
            RevenueThisMonth = revenueMonth,
            FacilityUsage = facilityUsage,
            PeakHours = peakHours,
            MembershipTiers = membershipTiers,
            IsRanged = ranged,
            PeriodLabel = ranged ? range!.Label : string.Empty
        };
    }

    public async Task<StaffActivityReportViewModel> GetStaffActivityReportAsync(
        StaffActivityFilterViewModel filter,
        CancellationToken ct = default)
    {
        filter.FromDate ??= DateTime.UtcNow.Date.AddDays(-30);
        filter.ToDate ??= DateTime.UtcNow.Date;

        var fromUtc = DateTime.SpecifyKind(filter.FromDate.Value.Date, DateTimeKind.Utc);
        var toUtcExclusive = DateTime.SpecifyKind(filter.ToDate.Value.Date.AddDays(1), DateTimeKind.Utc);
        var memberQuery = filter.MemberQuery?.Trim();
        var staffId = string.IsNullOrWhiteSpace(filter.StaffUserId) ? null : filter.StaffUserId.Trim();
        var action = filter.ActionType;

        var rows = new List<StaffActivityRowViewModel>();

        if (action is StaffActivityActionType.All or StaffActivityActionType.MemberCheckIn)
        {
            var memberCheckIns = await _db.MemberCheckIns
                .AsNoTracking()
                .Include(c => c.Member)
                .Include(c => c.Facility)
                .Include(c => c.Booking)!.ThenInclude(b => b!.Facility)
                .Where(c => c.CheckedInAt >= fromUtc && c.CheckedInAt < toUtcExclusive)
                .Where(c => staffId == null || c.CheckedInByUserId == staffId)
                .OrderByDescending(c => c.CheckedInAt)
                .Take(1000)
                .ToListAsync(ct);

            foreach (var c in memberCheckIns)
            {
                var memberName = c.Member?.FullName ?? "(unknown member)";
                if (!MatchesMemberQuery(memberQuery, memberName, c.MemberId))
                {
                    continue;
                }

                var facility = c.Facility?.Name ?? c.Booking?.Facility?.Name ?? "facility";
                rows.Add(new StaffActivityRowViewModel
                {
                    OccurredAtUtc = c.CheckedInAt,
                    ActionType = StaffActivityActions.Label(StaffActivityActionType.MemberCheckIn),
                    ActionTypeKey = nameof(StaffActivityActionType.MemberCheckIn),
                    StaffUserId = c.CheckedInByUserId ?? "",
                    StaffName = ResolveActorName(c.CheckedInByName, c.CheckedInByUserId),
                    MemberName = memberName,
                    MemberId = c.MemberId,
                    Reference = c.BookingId is string bid ? $"Booking #{bid}" : "—",
                    Detail = facility
                });
            }
        }

        if (action is StaffActivityActionType.All or StaffActivityActionType.EquipmentPickup)
        {
            var pickups = await _db.EquipmentRentals
                .AsNoTracking()
                .Include(r => r.Member)
                .Include(r => r.InventoryItem)
                .Include(r => r.Booking)
                .Where(r => r.PickedUpAt != null &&
                            r.PickedUpAt >= fromUtc &&
                            r.PickedUpAt < toUtcExclusive)
                .Where(r => staffId == null || r.PickedUpByUserId == staffId)
                .OrderByDescending(r => r.PickedUpAt)
                .Take(1000)
                .ToListAsync(ct);

            foreach (var r in pickups)
            {
                var memberName = r.Member?.FullName ?? "(unknown member)";
                if (!MatchesMemberQuery(memberQuery, memberName, r.MemberId))
                {
                    continue;
                }

                var equipment = r.InventoryItem?.Name ?? "equipment";
                rows.Add(new StaffActivityRowViewModel
                {
                    OccurredAtUtc = r.PickedUpAt!.Value,
                    ActionType = StaffActivityActions.Label(StaffActivityActionType.EquipmentPickup),
                    ActionTypeKey = nameof(StaffActivityActionType.EquipmentPickup),
                    StaffUserId = r.PickedUpByUserId ?? "",
                    StaffName = ResolveActorName(r.PickedUpByName, r.PickedUpByUserId),
                    MemberName = memberName,
                    MemberId = r.MemberId,
                    Reference = r.BookingId is string bid
                        ? $"Rental #{r.Id} · Booking #{bid}"
                        : $"Rental #{r.Id}",
                    Detail = $"{equipment} × {r.Quantity}"
                });
            }
        }

        if (action is StaffActivityActionType.All or StaffActivityActionType.MemberCheckOut)
        {
            var checkOuts = await _db.MemberCheckIns
                .AsNoTracking()
                .Include(c => c.Member)
                .Include(c => c.Facility)
                .Include(c => c.Booking)!.ThenInclude(b => b!.Facility)
                .Where(c => c.CheckedOutAt != null &&
                            c.CheckedOutAt >= fromUtc &&
                            c.CheckedOutAt < toUtcExclusive)
                .Where(c => staffId == null || c.CheckedOutByUserId == staffId)
                .OrderByDescending(c => c.CheckedOutAt)
                .Take(1000)
                .ToListAsync(ct);

            foreach (var c in checkOuts)
            {
                var memberName = c.Member?.FullName ?? "(unknown member)";
                if (!MatchesMemberQuery(memberQuery, memberName, c.MemberId))
                {
                    continue;
                }

                var facility = c.Facility?.Name ?? c.Booking?.Facility?.Name ?? "facility";
                rows.Add(new StaffActivityRowViewModel
                {
                    OccurredAtUtc = c.CheckedOutAt!.Value,
                    ActionType = StaffActivityActions.Label(StaffActivityActionType.MemberCheckOut),
                    ActionTypeKey = nameof(StaffActivityActionType.MemberCheckOut),
                    StaffUserId = c.CheckedOutByUserId ?? "",
                    StaffName = ResolveActorName(c.CheckedOutByName, c.CheckedOutByUserId),
                    MemberName = memberName,
                    MemberId = c.MemberId,
                    Reference = c.BookingId is string bid ? $"Booking #{bid}" : "—",
                    Detail = facility
                });
            }
        }

        var auditNames = StaffActivityActions.AuditNamesFor(action);
        if (auditNames.Count > 0)
        {
            rows.AddRange(await GetAuditLogActivityRowsAsync(auditNames, fromUtc, toUtcExclusive, staffId, memberQuery, ct));
        }

        // Resolve any remaining blank staff names from current user directory.
        var missingIds = rows
            .Where(r => string.IsNullOrWhiteSpace(r.StaffName) && !string.IsNullOrWhiteSpace(r.StaffUserId))
            .Select(r => r.StaffUserId)
            .Distinct()
            .ToList();
        if (missingIds.Count > 0)
        {
            var names = await _db.Users
                .AsNoTracking()
                .Where(u => missingIds.Contains(u.Id))
                .Select(u => new { u.Id, u.FullName })
                .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

            foreach (var row in rows.Where(r => string.IsNullOrWhiteSpace(r.StaffName)))
            {
                if (!string.IsNullOrWhiteSpace(row.StaffUserId) &&
                    names.TryGetValue(row.StaffUserId, out var name))
                {
                    row.StaffName = name;
                }
                else if (string.IsNullOrWhiteSpace(row.StaffUserId))
                {
                    row.StaffName = "(not recorded)";
                }
                else
                {
                    row.StaffName = "(unknown staff)";
                }
            }
        }
        else
        {
            foreach (var row in rows.Where(r => string.IsNullOrWhiteSpace(r.StaffName)))
            {
                row.StaffName = string.IsNullOrWhiteSpace(row.StaffUserId)
                    ? "(not recorded)"
                    : "(unknown staff)";
            }
        }

        filter.StaffOptions = await BuildStaffOptionsAsync(staffId, ct);

        var ordered = rows.OrderByDescending(r => r.OccurredAtUtc).ToList();
        return new StaffActivityReportViewModel
        {
            Filter = filter,
            Rows = ordered,
            MemberCheckInCount = ordered.Count(r => r.ActionTypeKey == nameof(StaffActivityActionType.MemberCheckIn)),
            EquipmentPickupCount = ordered.Count(r => r.ActionTypeKey == nameof(StaffActivityActionType.EquipmentPickup))
        };
    }

    /// <summary>
    /// Builds the per-module report data (one report for each of Modules 1-5) used by the
    /// Admin dashboard and Reports page. Uses the last <paramref name="windowDays"/> days (UTC)
    /// ending now, except the Module 3 snapshot (current) and Module 5 trend (last 6 months).
    /// </summary>
    public async Task<AdminHomeDashboardViewModel> GetAdminHomeDashboardAsync(
        int windowDays = 90,
        CancellationToken ct = default) =>
        await GetAdminHomeDashboardAsync(null, windowDays, ct);

    /// <summary>
    /// Same as above but when <paramref name="range"/> is active the charts cover that range instead:
    /// bookings, facility usage and check-ins follow it, Module 5 revenue is bucketed per day (up to 62 days)
    /// or per month, and the Module 3 plan chart stays a current snapshot.
    /// </summary>
    public async Task<AdminHomeDashboardViewModel> GetAdminHomeDashboardAsync(
        ReportRange? range,
        int windowDays = 90,
        CancellationToken ct = default)
    {
        var ranged = range is { IsActive: true };
        DateTime startUtc, endUtc;
        if (ranged)
        {
            startUtc = range!.FromUtc;
            endUtc = range.ToExclusiveUtc.AddTicks(-1);
            windowDays = range.Days;
        }
        else
        {
            windowDays = Math.Clamp(windowDays, 7, 365);
            endUtc = DateTime.UtcNow;
            startUtc = endUtc.Date.AddDays(-(windowDays - 1));
        }

        var today = DateTime.UtcNow.Date;

        var bookingsInWindow = await _db.Bookings
            .AsNoTracking()
            .Where(b => b.CreatedAt >= startUtc && b.CreatedAt <= endUtc)
            .Select(b => new { b.CreatedAt, b.Status, FacilityName = b.Facility!.Name })
            .ToListAsync(ct);

        var checkInsInWindow = await _db.MemberCheckIns
            .AsNoTracking()
            .Where(c => c.CheckedInAt >= startUtc && c.CheckedInAt <= endUtc)
            .Select(c => new { c.CheckedInByUserId, c.CheckedInByName })
            .ToListAsync(ct);

        // Module 1: bookings over time.
        var bookingsByDayLookup = bookingsInWindow
            .GroupBy(b => b.CreatedAt.Date)
            .ToDictionary(g => g.Key, g => g.Count());

        var bookingsByDay = new List<NamedCountStat>();
        for (var day = startUtc.Date; day <= endUtc.Date; day = day.AddDays(1))
        {
            bookingsByDay.Add(new NamedCountStat
            {
                Label = day.ToString("dd MMM"),
                Count = bookingsByDayLookup.GetValueOrDefault(day)
            });
        }

        // Collapse dense daily bars for long windows: monthly buckets when > 370 days, weekly when > 45.
        if (windowDays > 370)
        {
            bookingsByDay = bookingsInWindow
                .GroupBy(b => new DateTime(b.CreatedAt.Year, b.CreatedAt.Month, 1))
                .OrderBy(g => g.Key)
                .Select(g => new NamedCountStat { Label = g.Key.ToString("MMM yyyy"), Count = g.Count() })
                .ToList();
        }
        else if (windowDays > 45)
        {
            bookingsByDay = bookingsInWindow
                .GroupBy(b =>
                {
                    var d = b.CreatedAt.Date;
                    var offset = (int)(d - startUtc.Date).TotalDays;
                    var weekStart = startUtc.Date.AddDays(offset - (offset % 7));
                    return weekStart;
                })
                .OrderBy(g => g.Key)
                .Select(g => new NamedCountStat
                {
                    Label = g.Key.ToString("dd MMM"),
                    Count = g.Count()
                })
                .ToList();
        }

        // Module 2: facility utilisation.
        var facilityUsage = bookingsInWindow
            .Where(b => b.Status != BookingStatus.Cancelled)
            .GroupBy(b => b.FacilityName)
            .Select(g => new NamedCountStat { Label = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count)
            .Take(10)
            .ToList();

        // Module 3: active subscriptions per plan.
        var membersByPlan = await _db.MembershipPlans
            .AsNoTracking()
            .Where(p => p.IsActive)
            .Select(p => new NamedCountStat
            {
                Label = p.Name,
                Count = p.Subscriptions.Count(s => s.Status == MembershipStatus.Active && s.EndDate >= today)
            })
            .ToListAsync(ct);
        membersByPlan = membersByPlan.OrderByDescending(x => x.Count).ThenBy(x => x.Label).ToList();

        // Module 4: check-ins handled per staff/admin.
        var checkInsByStaff = checkInsInWindow
            .GroupBy(c => string.IsNullOrWhiteSpace(c.CheckedInByName)
                ? (string.IsNullOrWhiteSpace(c.CheckedInByUserId) ? "(not recorded)" : c.CheckedInByUserId!)
                : c.CheckedInByName!.Trim())
            .Select(g => new NamedCountStat { Label = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count)
            .Take(10)
            .ToList();

        // Module 5: completed payment revenue (last 6 months by default, otherwise bucketed over the range).
        var revenueStart = new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(-5);
        var queryStart = ranged ? startUtc : revenueStart;
        var rangeEndExclusive = ranged ? range!.ToExclusiveUtc : DateTime.MaxValue;
        var payments = await _db.PaymentTransactions
            .AsNoTracking()
            .Where(p => p.Status == PaymentStatus.Completed &&
                        p.CompletedAt != null &&
                        p.CompletedAt.Value >= queryStart &&
                        p.CompletedAt.Value < rangeEndExclusive)
            .Select(p => new { CompletedAt = p.CompletedAt!.Value, p.Amount })
            .ToListAsync(ct);

        var revenueBuckets = new List<(DateTime Start, DateTime End, string Label)>();
        var revenueBucket = "month";
        if (!ranged)
        {
            for (var i = 0; i < 6; i++)
            {
                var monthStart = revenueStart.AddMonths(i);
                revenueBuckets.Add((monthStart, monthStart.AddMonths(1), monthStart.ToString("MMM yyyy")));
            }
        }
        else if (range!.Days <= 62)
        {
            revenueBucket = "day";
            for (var day = startUtc; day < rangeEndExclusive; day = day.AddDays(1))
            {
                revenueBuckets.Add((day, day.AddDays(1), day.ToString("dd MMM")));
            }
        }
        else
        {
            for (var m = new DateTime(startUtc.Year, startUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
                 m < rangeEndExclusive;
                 m = m.AddMonths(1))
            {
                revenueBuckets.Add((m, m.AddMonths(1), m.ToString("MMM yyyy")));
            }
        }

        var revenueByMonth = revenueBuckets
            .Select(b => new NamedAmountStat
            {
                Label = b.Label,
                Amount = payments.Where(p => p.CompletedAt >= b.Start && p.CompletedAt < b.End).Sum(p => p.Amount)
            })
            .ToList();

        var revenueInWindow = payments
            .Where(p => p.CompletedAt >= startUtc && p.CompletedAt <= endUtc)
            .Sum(p => p.Amount);

        var activeFacilities = await _db.Facilities.CountAsync(f => f.IsActive, ct);

        return new AdminHomeDashboardViewModel
        {
            WindowDays = windowDays,
            IsFiltered = ranged,
            RangeLabel = ranged ? range!.Label : string.Empty,
            RevenueBucket = revenueBucket,
            WindowStartUtc = startUtc,
            WindowEndUtc = endUtc,
            BookingsInWindow = bookingsInWindow.Count,
            CheckInsInWindow = checkInsInWindow.Count,
            ActiveFacilities = activeFacilities,
            ActiveSubscriptions = membersByPlan.Sum(x => x.Count),
            RevenueInWindow = revenueInWindow,
            BookingsByDay = bookingsByDay,
            FacilityUsage = facilityUsage,
            MembersByPlan = membersByPlan,
            CheckInsByStaff = checkInsByStaff,
            RevenueByMonth = revenueByMonth
        };
    }

    /// <summary>
    /// Builds one compact summary card per module (Modules 1-5) for the Reports page.
    /// All figures come from live database queries; Module 6 (Reporting) has no card.
    /// </summary>
    public async Task<List<ModuleSummaryCard>> GetModuleSummariesAsync(CancellationToken ct = default) =>
        await GetModuleSummariesAsync(null, null, ct);

    /// <summary>
    /// Summary cards for the requested <paramref name="modules"/> (null = all). When <paramref name="range"/>
    /// is active, figures that describe activity are limited to it; current-state figures stay "as of now"
    /// and are flagged <see cref="SummaryMetric.IsSnapshot"/>.
    /// </summary>
    public async Task<List<ModuleSummaryCard>> GetModuleSummariesAsync(
        ReportRange? range,
        IReadOnlyCollection<int>? modules,
        CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var today = now.Date;
        var monthStart = new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var lastMonthStart = monthStart.AddMonths(-1);
        var nextMonthStart = monthStart.AddMonths(1);
        var weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var ranged = range is { IsActive: true };
        bool Wants(int n) => modules is null || modules.Contains(n);

        var cards = new List<ModuleSummaryCard>();
        if (Wants(1))
        {
            cards.Add(ranged
                ? await BuildBookingRangeSummaryAsync(range!, ct)
                : await BuildBookingSummaryAsync(monthStart, lastMonthStart, nextMonthStart, ct));
        }

        if (Wants(2))
        {
            var facility = await BuildFacilitySummaryAsync(now, ranged ? range : null, ct);
            if (ranged)
            {
                foreach (var metric in facility.Metrics.Where(m => m.Label != "Utilisation"))
                {
                    metric.IsSnapshot = true;
                }

                facility.BreakdownTitle += " (now)";
                facility.ScopeNote = "Follows the date range: Utilisation. Current snapshot (marked Now): facilities, inventory and rentals.";
            }

            cards.Add(facility);
        }

        if (Wants(3))
        {
            cards.Add(ranged
                ? await BuildMembershipRangeSummaryAsync(range!, today, ct)
                : await BuildMembershipSummaryAsync(today, ct));
        }

        if (Wants(4))
        {
            cards.Add(ranged
                ? await BuildCheckInRangeSummaryAsync(range!, now, today, ct)
                : await BuildCheckInSummaryAsync(now, today, weekStart, monthStart, ct));
        }

        if (Wants(5))
        {
            cards.Add(ranged
                ? await BuildPaymentRangeSummaryAsync(range!, now, ct)
                : await BuildPaymentSummaryAsync(now, monthStart, lastMonthStart, nextMonthStart, ct));
        }

        return cards;
    }

    private async Task<ModuleSummaryCard> BuildBookingSummaryAsync(
        DateTime monthStart, DateTime lastMonthStart, DateTime nextMonthStart, CancellationToken ct)
    {
        var byStatus = await _db.Bookings
            .AsNoTracking()
            .GroupBy(b => b.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        int Count(params BookingStatus[] statuses) =>
            byStatus.Where(x => statuses.Contains(x.Status)).Sum(x => x.Count);

        var total = byStatus.Sum(x => x.Count);
        var confirmed = Count(BookingStatus.Confirmed, BookingStatus.Completed);
        var pending = Count(BookingStatus.Pending);
        var awaitingPayment = Count(BookingStatus.AwaitingPayment);
        var cancelled = Count(BookingStatus.Cancelled);
        var noShow = Count(BookingStatus.NoShow);

        var thisMonth = await _db.Bookings.CountAsync(
            b => b.CreatedAt >= monthStart && b.CreatedAt < nextMonthStart, ct);
        var lastMonth = await _db.Bookings.CountAsync(
            b => b.CreatedAt >= lastMonthStart && b.CreatedAt < monthStart, ct);

        var cancelRate = total == 0 ? 0m : Math.Round(100m * cancelled / total, 1);
        var narrative = total == 0
            ? "No bookings have been recorded yet."
            : $"{total} bookings in total, {confirmed} confirmed or completed. " +
              $"{pending} awaiting approval and {cancelRate:0.#}% cancelled. " +
              $"{DescribeTrend(thisMonth, lastMonth, "bookings created")}";

        return new ModuleSummaryCard
        {
            ModuleNumber = 1,
            ModuleName = "Booking Management",
            Title = "Booking summary",
            Narrative = narrative,
            Metrics =
            [
                new() { Label = "Total bookings", Value = total.ToString("N0") },
                new() { Label = "Confirmed", Value = confirmed.ToString("N0"), Hint = "Confirmed + completed", Tone = "good" },
                new() { Label = "Pending approval", Value = pending.ToString("N0"), Tone = pending > 0 ? "warn" : "" },
                new() { Label = "Cancelled", Value = cancelled.ToString("N0"), Hint = $"{cancelRate:0.#}% of all bookings" },
                new() { Label = "This month", Value = thisMonth.ToString("N0"), Hint = $"Created since {monthStart:dd MMM}" },
                new() { Label = "Last month", Value = lastMonth.ToString("N0"), Hint = TrendHint(thisMonth, lastMonth) }
            ],
            BreakdownTitle = "All bookings by status",
            Breakdown =
            [
                new() { Label = "Confirmed / completed", Count = confirmed },
                new() { Label = "Pending approval", Count = pending },
                new() { Label = "Awaiting payment", Count = awaitingPayment },
                new() { Label = "Cancelled", Count = cancelled },
                new() { Label = "No-show", Count = noShow }
            ]
        };
    }

    private async Task<ModuleSummaryCard> BuildFacilitySummaryAsync(DateTime now, ReportRange? range, CancellationToken ct)
    {
        var ranged = range is { IsActive: true };
        var utilStart = ranged ? range!.FromUtc : now.Date.AddDays(-29);
        var utilEndExclusive = ranged ? range!.ToExclusiveUtc : now.Date.AddDays(1);
        var effectiveEnd = utilEndExclusive < now.Date.AddDays(1) ? utilEndExclusive : now.Date.AddDays(1);
        var utilisationDays = Math.Max(0, (int)(effectiveEnd - utilStart).TotalDays);
        var periodText = ranged ? range!.Label : $"the last {utilisationDays} days";

        var facilities = await _db.Facilities
            .AsNoTracking()
            .Select(f => new { f.IsActive, f.Status, f.OpenTime, f.CloseTime })
            .ToListAsync(ct);

        var activeFacilities = facilities.Where(f => f.IsActive).ToList();
        var unavailable = activeFacilities.Count(f => f.Status != FacilityStatus.Available);

        var bookedHours = (await _db.Bookings
                .AsNoTracking()
                .Where(b => b.StartUtc >= utilStart && b.StartUtc < utilEndExclusive && b.StartUtc <= now &&
                            (b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.Completed))
                .Select(b => new { b.StartUtc, b.EndUtc })
                .ToListAsync(ct))
            .Sum(b => (b.EndUtc - b.StartUtc).TotalHours);

        var openHoursPerDay = activeFacilities.Sum(f =>
        {
            var span = (f.CloseTime - f.OpenTime).TotalHours;
            return span > 0 ? span : 0;
        });
        var availableHours = openHoursPerDay * utilisationDays;
        var utilisation = availableHours <= 0
            ? 0m
            : Math.Min(100m, Math.Round((decimal)(100d * bookedHours / availableHours), 1));

        var inventoryByCondition = await _db.InventoryItems
            .AsNoTracking()
            .GroupBy(i => i.Condition)
            .Select(g => new { Condition = g.Key, Items = g.Count(), Units = g.Sum(i => i.Quantity) })
            .ToListAsync(ct);
        var inventoryItems = inventoryByCondition.Sum(x => x.Items);
        var unitsInStock = inventoryByCondition
            .Where(x => x.Condition != InventoryCondition.Retired)
            .Sum(x => x.Units);
        var damaged = inventoryByCondition
            .Where(x => x.Condition == InventoryCondition.Damaged)
            .Sum(x => x.Units);

        var rentalCounts = await _db.EquipmentRentals
            .AsNoTracking()
            .Where(r => r.Status == EquipmentRentalStatus.Active ||
                        r.Status == EquipmentRentalStatus.Rented ||
                        r.Status == EquipmentRentalStatus.NotReturned)
            .GroupBy(r => r.Status)
            .Select(g => new { Status = g.Key, Units = g.Sum(r => r.Quantity) })
            .ToListAsync(ct);
        int Units(EquipmentRentalStatus s) => rentalCounts.Where(x => x.Status == s).Sum(x => x.Units);
        var rentedOut = Units(EquipmentRentalStatus.Rented) + Units(EquipmentRentalStatus.NotReturned);
        var reserved = Units(EquipmentRentalStatus.Active);
        var notReturned = Units(EquipmentRentalStatus.NotReturned);

        var narrative =
            $"{activeFacilities.Count} active facilities ({unavailable} in maintenance or closed). " +
            $"Utilisation was {utilisation:0.#}% of open hours over {periodText}. " +
            $"{rentedOut} equipment units are currently rented out" +
            (notReturned > 0 ? $", {notReturned} past due." : ".");

        return new ModuleSummaryCard
        {
            ModuleNumber = 2,
            ModuleName = "Facility & Inventory Registry",
            Title = "Facility & inventory summary",
            Narrative = narrative,
            Metrics =
            [
                new() { Label = "Active facilities", Value = activeFacilities.Count.ToString("N0"), Hint = $"{facilities.Count} registered" },
                new() { Label = "Utilisation", Value = $"{utilisation:0.#}%", Hint = $"Booked vs open hours, {(ranged ? "selected range" : $"last {utilisationDays} days")}" },
                new() { Label = "Unavailable", Value = unavailable.ToString("N0"), Hint = "Maintenance or closed", Tone = unavailable > 0 ? "warn" : "" },
                new() { Label = "Inventory units", Value = unitsInStock.ToString("N0"), Hint = $"{inventoryItems} items, excl. retired" },
                new() { Label = "Rentals out", Value = rentedOut.ToString("N0"), Hint = $"{reserved} reserved, awaiting pickup" },
                new() { Label = "Not returned", Value = notReturned.ToString("N0"), Hint = "Past due time", Tone = notReturned > 0 ? "warn" : "" }
            ],
            BreakdownTitle = "Inventory units by condition",
            Breakdown = Enum.GetValues<InventoryCondition>()
                .Select(c => new NamedCountStat
                {
                    Label = c.ToString(),
                    Count = inventoryByCondition.Where(x => x.Condition == c).Sum(x => x.Units)
                })
                .ToList()
        };
    }

    private async Task<ModuleSummaryCard> BuildMembershipSummaryAsync(DateTime today, CancellationToken ct)
    {
        var soonEnd = today.AddDays(30);

        var subs = await _db.Subscriptions
            .AsNoTracking()
            .Select(s => new { s.Status, s.EndDate, s.AutoRenew, s.MembershipPlanId })
            .ToListAsync(ct);

        var active = subs.Where(s => s.Status == MembershipStatus.Active && s.EndDate.Date >= today).ToList();
        var expired = subs.Count(s =>
            s.Status == MembershipStatus.Expired ||
            (s.Status == MembershipStatus.Active && s.EndDate.Date < today));
        var suspended = subs.Count(s => s.Status == MembershipStatus.Suspended);
        var expiringSoon = active.Count(s => s.EndDate.Date <= soonEnd);
        var autoRenew = active.Count(s => s.AutoRenew);

        var plans = await _db.MembershipPlans
            .AsNoTracking()
            .Select(p => new { p.Id, p.Name, p.IsActive })
            .ToListAsync(ct);
        var perPlan = plans
            .Select(p => new NamedCountStat
            {
                Label = p.IsActive ? p.Name : p.Name + " (inactive)",
                Count = active.Count(s => s.MembershipPlanId == p.Id)
            })
            .Where(x => x.Count > 0 || !x.Label.EndsWith("(inactive)"))
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.Label)
            .ToList();

        var topPlan = perPlan.FirstOrDefault(x => x.Count > 0);
        var narrative = subs.Count == 0
            ? "No subscriptions have been recorded yet."
            : $"{active.Count} active subscriptions across {plans.Count(p => p.IsActive)} plans" +
              (topPlan is null ? "." : $", most popular: {topPlan.Label} ({topPlan.Count}).") +
              $" {expiringSoon} expire within 30 days and {expired} have already expired.";

        return new ModuleSummaryCard
        {
            ModuleNumber = 3,
            ModuleName = "Membership & Subscription",
            Title = "Membership summary",
            Narrative = narrative,
            Metrics =
            [
                new() { Label = "Active subscriptions", Value = active.Count.ToString("N0"), Tone = "good" },
                new() { Label = "Expired", Value = expired.ToString("N0") },
                new() { Label = "Expiring soon", Value = expiringSoon.ToString("N0"), Hint = "Within the next 30 days", Tone = expiringSoon > 0 ? "warn" : "" },
                new() { Label = "Suspended", Value = suspended.ToString("N0") },
                new() { Label = "Auto-renew on", Value = autoRenew.ToString("N0"), Hint = "Of active subscriptions" },
                new() { Label = "Plans offered", Value = plans.Count(p => p.IsActive).ToString("N0"), Hint = "Active plans" }
            ],
            BreakdownTitle = "Active members per plan",
            Breakdown = perPlan
        };
    }

    private async Task<ModuleSummaryCard> BuildCheckInSummaryAsync(
        DateTime now, DateTime today, DateTime weekStart, DateTime monthStart, CancellationToken ct)
    {
        var tomorrow = today.AddDays(1);

        var total = await _db.MemberCheckIns.CountAsync(ct);
        var todayCount = await _db.MemberCheckIns.CountAsync(c => c.CheckedInAt >= today && c.CheckedInAt < tomorrow, ct);
        var weekCount = await _db.MemberCheckIns.CountAsync(c => c.CheckedInAt >= weekStart && c.CheckedInAt < tomorrow, ct);
        var monthCount = await _db.MemberCheckIns.CountAsync(c => c.CheckedInAt >= monthStart && c.CheckedInAt < tomorrow, ct);
        var onSite = await _db.MemberCheckIns.CountAsync(c =>
            c.CheckedOutAt == null &&
            (c.Status == ClearanceStatus.CheckedIn || c.Status == ClearanceStatus.UsingFacility), ct);
        var denied = await _db.MemberCheckIns.CountAsync(c => c.Status == ClearanceStatus.Denied, ct);

        var checkedInBookingIds = _db.MemberCheckIns
            .Where(c => c.BookingId != null && c.CheckedInAt >= today && c.CheckedInAt < tomorrow)
            .Select(c => c.BookingId!);
        var awaitingCheckIn = await _db.Bookings.CountAsync(b =>
            b.StartUtc >= today && b.StartUtc < tomorrow &&
            b.Status == BookingStatus.Confirmed &&
            !checkedInBookingIds.Contains(b.Id), ct);
        var pickupsPending = await _db.EquipmentRentals.CountAsync(
            r => r.Status == EquipmentRentalStatus.Active, ct);
        var guestsMonth = await _db.Guests.CountAsync(g => g.CreatedAt >= monthStart, ct);

        var approvalsPending = awaitingCheckIn + pickupsPending;
        var narrative = total == 0
            ? "No member check-ins have been recorded yet."
            : $"{total} check-ins recorded: {todayCount} today and {weekCount} this week. " +
              $"{onSite} members are on site now. " +
              $"{approvalsPending} items need staff action ({awaitingCheckIn} bookings to check in today, {pickupsPending} equipment pickups).";

        return new ModuleSummaryCard
        {
            ModuleNumber = 4,
            ModuleName = "Visitor Access & Check-in",
            Title = "Check-in summary",
            Narrative = narrative,
            Metrics =
            [
                new() { Label = "Total check-ins", Value = total.ToString("N0") },
                new() { Label = "Today", Value = todayCount.ToString("N0"), Hint = $"{today:dd MMM} UTC" },
                new() { Label = "This week", Value = weekCount.ToString("N0"), Hint = $"Since Mon {weekStart:dd MMM}" },
                new() { Label = "Approvals pending", Value = approvalsPending.ToString("N0"), Hint = "Check-ins due today + equipment pickups", Tone = approvalsPending > 0 ? "warn" : "" },
                new() { Label = "On site now", Value = onSite.ToString("N0"), Hint = "Not yet checked out" },
                new() { Label = "Guests registered", Value = guestsMonth.ToString("N0"), Hint = "This month" }
            ],
            BreakdownTitle = "Check-ins and staff actions",
            Breakdown =
            [
                new() { Label = "This month", Count = monthCount },
                new() { Label = "Bookings awaiting check-in today", Count = awaitingCheckIn },
                new() { Label = "Equipment pickups pending", Count = pickupsPending },
                new() { Label = "Entry denied (all time)", Count = denied }
            ]
        };
    }

    private async Task<ModuleSummaryCard> BuildPaymentSummaryAsync(
        DateTime now, DateTime monthStart, DateTime lastMonthStart, DateTime nextMonthStart, CancellationToken ct)
    {
        var completed = _db.PaymentTransactions
            .AsNoTracking()
            .Where(p => p.Status == PaymentStatus.Completed);

        var totalRevenue = await completed.SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
        var revenueMonth = await completed
            .Where(p => p.CompletedAt != null && p.CompletedAt >= monthStart && p.CompletedAt < nextMonthStart)
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
        var revenueLastMonth = await completed
            .Where(p => p.CompletedAt != null && p.CompletedAt >= lastMonthStart && p.CompletedAt < monthStart)
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;

        var outstanding = await _db.Invoices
            .AsNoTracking()
            .Where(i => i.Status == InvoiceStatus.Unpaid || i.Status == InvoiceStatus.Overdue)
            .Select(i => new { i.Status, i.Amount, i.DueAt })
            .ToListAsync(ct);
        var overdue = outstanding.Where(i =>
            i.Status == InvoiceStatus.Overdue || (i.DueAt != null && i.DueAt < now)).ToList();

        var refunds = await _db.RefundRequests
            .AsNoTracking()
            .Select(r => new { r.Status, r.Amount })
            .ToListAsync(ct);
        var refundPending = refunds.Count(r => r.Status == RefundStatus.Pending);
        var refundedAmount = refunds
            .Where(r => r.Status == RefundStatus.Approved || r.Status == RefundStatus.Completed)
            .Sum(r => r.Amount);
        var refundedCount = refunds.Count(r => r.Status == RefundStatus.Approved || r.Status == RefundStatus.Completed);

        var invoicesByStatus = await _db.Invoices
            .AsNoTracking()
            .GroupBy(i => i.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var narrative =
            $"MYR {totalRevenue:N2} collected in total, MYR {revenueMonth:N2} this month " +
            $"({TrendPhrase(revenueMonth, revenueLastMonth)} vs last month). " +
            $"{outstanding.Count} invoices outstanding (MYR {outstanding.Sum(i => i.Amount):N2}), {overdue.Count} overdue. " +
            $"{refundedCount} refunds issued (MYR {refundedAmount:N2}), {refundPending} pending.";

        return new ModuleSummaryCard
        {
            ModuleNumber = 5,
            ModuleName = "Payment & Billing",
            Title = "Payment & billing summary",
            Narrative = narrative,
            Metrics =
            [
                new() { Label = "Total revenue", Value = $"MYR {totalRevenue:N2}", Hint = "Completed payments", Tone = "good" },
                new() { Label = "This month", Value = $"MYR {revenueMonth:N2}", Hint = $"Last month MYR {revenueLastMonth:N2}" },
                new() { Label = "Outstanding invoices", Value = outstanding.Count.ToString("N0"), Hint = $"MYR {outstanding.Sum(i => i.Amount):N2} unpaid", Tone = outstanding.Count > 0 ? "warn" : "" },
                new() { Label = "Overdue invoices", Value = overdue.Count.ToString("N0"), Hint = $"MYR {overdue.Sum(i => i.Amount):N2} past due", Tone = overdue.Count > 0 ? "warn" : "" },
                new() { Label = "Refunds issued", Value = $"MYR {refundedAmount:N2}", Hint = $"{refundedCount} approved / completed" },
                new() { Label = "Refunds pending", Value = refundPending.ToString("N0"), Hint = "Awaiting review", Tone = refundPending > 0 ? "warn" : "" }
            ],
            BreakdownTitle = "Invoices by status",
            Breakdown = Enum.GetValues<InvoiceStatus>()
                .Select(s => new NamedCountStat
                {
                    Label = s switch
                    {
                        InvoiceStatus.PartiallyRefunded => "Partially refunded",
                        _ => s.ToString()
                    },
                    Count = invoicesByStatus.Where(x => x.Status == s).Sum(x => x.Count)
                })
                .ToList()
        };
    }

    private static string TrendHint(decimal current, decimal previous)
    {
        if (previous == 0)
        {
            return current == 0 ? "No change" : "No prior-month data";
        }

        var pct = Math.Round(100m * (current - previous) / previous, 1);
        return pct switch
        {
            > 0 => $"Current month is up {pct:0.#}%",
            < 0 => $"Current month is down {Math.Abs(pct):0.#}%",
            _ => "No change"
        };
    }

    private static string TrendPhrase(decimal current, decimal previous)
    {
        if (previous == 0)
        {
            return current == 0 ? "no change" : "no prior-month figure";
        }

        var pct = Math.Round(100m * (current - previous) / previous, 1);
        return pct switch
        {
            > 0 => $"up {pct:0.#}%",
            < 0 => $"down {Math.Abs(pct):0.#}%",
            _ => "unchanged"
        };
    }

    private static string DescribeTrend(int current, int previous, string noun) =>
        previous == 0
            ? $"{current} {noun} this month, none last month."
            : $"{current} {noun} this month vs {previous} last month ({TrendPhrase(current, previous)}).";

    private async Task<List<SelectListItem>> BuildStaffOptionsAsync(string? selectedStaffId, CancellationToken ct)
    {
        var staff = await _userManager.GetUsersInRoleAsync(AppRoles.Staff);
        var admins = await _userManager.GetUsersInRoleAsync(AppRoles.Administrator);
        var people = staff.Concat(admins)
            .GroupBy(u => u.Id)
            .Select(g => g.First())
            .OrderBy(u => u.FullName)
            .ToList();

        var options = new List<SelectListItem>
        {
            new("All staff / admin", "") { Selected = string.IsNullOrWhiteSpace(selectedStaffId) }
        };
        options.AddRange(people.Select(u => new SelectListItem(u.FullName, u.Id)
        {
            Selected = string.Equals(u.Id, selectedStaffId, StringComparison.Ordinal)
        }));
        return options;
    }

    /// <summary>
    /// Staff / admin actions written to AuditLogs. Member names are resolved from the audited entity
    /// (booking, rental, user, subscription, refund) so the Member filter works for these rows too.
    /// </summary>
    private async Task<List<StaffActivityRowViewModel>> GetAuditLogActivityRowsAsync(
        IReadOnlyCollection<string> auditNames,
        DateTime fromUtc,
        DateTime toUtcExclusive,
        string? staffId,
        string? memberQuery,
        CancellationToken ct)
    {
        var logs = await _db.AuditLogs
            .AsNoTracking()
            .Where(a => auditNames.Contains(a.Action) && a.CreatedAt >= fromUtc && a.CreatedAt < toUtcExclusive)
            .Where(a => staffId == null || a.UserId == staffId)
            .OrderByDescending(a => a.CreatedAt)
            .Take(1000)
            .ToListAsync(ct);
        if (logs.Count == 0)
        {
            return [];
        }

        var members = await ResolveAuditMembersAsync(logs, ct);
        var result = new List<StaffActivityRowViewModel>();
        foreach (var log in logs)
        {
            var hasMember = members.TryGetValue(log.Id, out var member);
            if (!string.IsNullOrWhiteSpace(memberQuery) &&
                (!hasMember || !MatchesMemberQuery(memberQuery, member.Name, member.Id)))
            {
                continue;
            }

            StaffActivityActions.TryFromAuditName(log.Action, out var type);
            result.Add(new StaffActivityRowViewModel
            {
                OccurredAtUtc = log.CreatedAt,
                ActionType = StaffActivityActions.LabelForAuditName(log.Action),
                ActionTypeKey = type.ToString(),
                StaffUserId = log.UserId ?? "",
                StaffName = string.Empty,
                MemberName = hasMember ? member.Name : "—",
                MemberId = hasMember ? member.Id : null,
                Reference = FormatAuditReference(log.Entity),
                Detail = log.Details ?? string.Empty
            });
        }

        return result;
    }

    private async Task<Dictionary<string, (string Id, string Name)>> ResolveAuditMembersAsync(
        List<AuditLog> logs,
        CancellationToken ct)
    {
        static (string Type, string Id)? Split(string? entity)
        {
            var parts = entity?.Split(':', 2);
            return parts is { Length: 2 } && parts[1].Length > 0 ? (parts[0], parts[1]) : null;
        }

        List<string> IdsOf(string type) => logs
            .Select(l => Split(l.Entity))
            .Where(e => e?.Type == type)
            .Select(e => e!.Value.Id)
            .Distinct()
            .ToList();

        var bookingIds = IdsOf("Booking");
        var rentalIds = IdsOf("EquipmentRental");
        var subscriptionIds = IdsOf("Subscription");
        var refundIds = IdsOf("RefundRequest");
        var memberActionUserIds = logs
            .Where(l => l.Action is nameof(StaffActivityActionType.MemberStatusUpdated)
                or nameof(StaffActivityActionType.MemberDeactivated))
            .Select(l => Split(l.Entity))
            .Where(e => e?.Type == "User")
            .Select(e => e!.Value.Id)
            .Distinct()
            .ToList();

        var memberByEntity = new Dictionary<(string Type, string Id), string>();
        if (bookingIds.Count > 0)
        {
            foreach (var b in await _db.Bookings.AsNoTracking().Where(b => bookingIds.Contains(b.Id))
                         .Select(b => new { b.Id, b.MemberId }).ToListAsync(ct))
            {
                memberByEntity[("Booking", b.Id)] = b.MemberId;
            }
        }

        if (rentalIds.Count > 0)
        {
            foreach (var r in await _db.EquipmentRentals.AsNoTracking().Where(r => rentalIds.Contains(r.Id))
                         .Select(r => new { r.Id, r.MemberId }).ToListAsync(ct))
            {
                memberByEntity[("EquipmentRental", r.Id)] = r.MemberId;
            }
        }

        if (subscriptionIds.Count > 0)
        {
            foreach (var s in await _db.Subscriptions.AsNoTracking().Where(s => subscriptionIds.Contains(s.Id))
                         .Select(s => new { s.Id, s.UserId }).ToListAsync(ct))
            {
                memberByEntity[("Subscription", s.Id)] = s.UserId;
            }
        }

        if (refundIds.Count > 0)
        {
            foreach (var r in await _db.RefundRequests.AsNoTracking().Where(r => refundIds.Contains(r.Id))
                         .Select(r => new { r.Id, r.Invoice!.UserId }).ToListAsync(ct))
            {
                memberByEntity[("RefundRequest", r.Id)] = r.UserId;
            }
        }

        foreach (var id in memberActionUserIds)
        {
            memberByEntity[("User", id)] = id;
        }

        var userIds = memberByEntity.Values.Distinct().ToList();
        var names = userIds.Count == 0
            ? new Dictionary<string, string>()
            : await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
                .Select(u => new { u.Id, u.FullName }).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        var result = new Dictionary<string, (string Id, string Name)>();
        foreach (var log in logs)
        {
            if (Split(log.Entity) is not { } entity ||
                !memberByEntity.TryGetValue((entity.Type, entity.Id), out var userId))
            {
                continue;
            }

            if (entity.Type == "User" &&
                log.Action is not (nameof(StaffActivityActionType.MemberStatusUpdated)
                    or nameof(StaffActivityActionType.MemberDeactivated)))
            {
                continue;
            }

            result[log.Id] = (userId, names.TryGetValue(userId, out var name) ? name : "(unknown member)");
        }

        return result;
    }

    private static string FormatAuditReference(string? entity)
    {
        if (string.IsNullOrWhiteSpace(entity))
        {
            return "—";
        }

        var parts = entity.Split(':', 2);
        var label = parts[0] switch
        {
            "Booking" => "Booking",
            "EquipmentRental" => "Rental",
            "InventoryItem" => "Inventory item",
            "EquipmentCatalogEntry" => "Catalog item",
            "MembershipPlan" => "Plan",
            "RefundRequest" => "Refund",
            "SystemSetting" => "Setting",
            "FacilityBlockOut" => "Block-out",
            var other => other
        };
        return parts.Length == 2 && parts[1].Length > 0 ? $"{label} #{parts[1]}" : label;
    }

    private static bool MatchesMemberQuery(string? query, string displayName, string? memberId)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        return displayName.Contains(query, StringComparison.OrdinalIgnoreCase)
               || (!string.IsNullOrWhiteSpace(memberId) &&
                   memberId.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private static string ResolveActorName(string? storedName, string? userId)
    {
        if (!string.IsNullOrWhiteSpace(storedName))
        {
            return storedName.Trim();
        }

        return string.Empty;
    }
}

public class DashboardStats
{
    public int BookingsToday { get; set; }
    public int PendingApprovals { get; set; }
    public int ActiveMembers { get; set; }
    public int RegisteredMembers { get; set; }
    public int TotalFacilities { get; set; }
    public int TotalBookings { get; set; }
    public decimal CancellationRatio { get; set; }
    public decimal RevenueThisMonth { get; set; }
    public List<FacilityUsageStat> FacilityUsage { get; set; } = [];
    public List<PeakHourStat> PeakHours { get; set; } = [];
    public List<MembershipTierStat> MembershipTiers { get; set; } = [];

    /// <summary>True when revenue and booking figures cover a chosen date range instead of the current month.</summary>
    public bool IsRanged { get; set; }
    public string PeriodLabel { get; set; } = string.Empty;
}

public class FacilityUsageStat
{
    public string FacilityName { get; set; } = string.Empty;
    public int BookingCount { get; set; }
    public decimal Revenue { get; set; }
}

public class PeakHourStat
{
    public int Hour { get; set; }
    public int Count { get; set; }
}

public class MembershipTierStat
{
    public string PlanName { get; set; } = string.Empty;
    public int MemberCount { get; set; }
    public int AdvanceBookingDays { get; set; }
    public decimal DiscountPercent { get; set; }
}
