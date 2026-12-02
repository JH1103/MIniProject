using Microsoft.EntityFrameworkCore;
using MIniProject.Models;
using MIniProject.ViewModels;

namespace MIniProject.Services;

/// <summary>Date-range variants of the module summary cards (Reports page filter bar).</summary>
public partial class ReportService
{
    private static SummaryMetric Snapshot(string label, string value, string? hint = null, string tone = "") =>
        new() { Label = label, Value = value, Hint = hint is null ? "Current state" : hint + " · current state", Tone = tone, IsSnapshot = true };

    private static string RangeTrendHint(decimal current, decimal previous)
    {
        if (previous == 0)
        {
            return current == 0 ? "No change vs previous period" : "No previous-period data";
        }

        var pct = Math.Round(100m * (current - previous) / previous, 1);
        return pct switch
        {
            > 0 => $"Up {pct:0.#}% vs previous period",
            < 0 => $"Down {Math.Abs(pct):0.#}% vs previous period",
            _ => "No change vs previous period"
        };
    }

    private async Task<ModuleSummaryCard> BuildBookingRangeSummaryAsync(ReportRange range, CancellationToken ct)
    {
        var from = range.FromUtc;
        var to = range.ToExclusiveUtc;
        var (prevFrom, prevTo) = range.Previous;

        var byStatus = await _db.Bookings
            .AsNoTracking()
            .Where(b => b.CreatedAt >= from && b.CreatedAt < to)
            .GroupBy(b => b.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        var previous = await _db.Bookings.CountAsync(b => b.CreatedAt >= prevFrom && b.CreatedAt < prevTo, ct);

        int Count(params BookingStatus[] statuses) =>
            byStatus.Where(x => statuses.Contains(x.Status)).Sum(x => x.Count);

        var total = byStatus.Sum(x => x.Count);
        var confirmed = Count(BookingStatus.Confirmed, BookingStatus.Completed);
        var pending = Count(BookingStatus.Pending);
        var awaitingPayment = Count(BookingStatus.AwaitingPayment);
        var cancelled = Count(BookingStatus.Cancelled);
        var noShow = Count(BookingStatus.NoShow);
        var cancelRate = total == 0 ? 0m : Math.Round(100m * cancelled / total, 1);
        var perDay = Math.Round((decimal)total / Math.Max(1, range.Days), 1);

        var narrative = total == 0
            ? string.Empty
            : $"{total} bookings created in this range, {confirmed} confirmed or completed. " +
              $"{pending} awaiting approval and {cancelRate:0.#}% cancelled. " +
              $"{RangeTrendHint(total, previous)}.";

        return new ModuleSummaryCard
        {
            ModuleNumber = 1,
            ModuleName = "Booking Management",
            Title = "Booking summary",
            Narrative = narrative,
            ScopeNote = "All figures follow the date range (bookings created in the range).",
            EmptyInRangeMessage = total == 0 ? "No bookings were created in the selected date range." : null,
            Metrics =
            [
                new() { Label = "Bookings created", Value = total.ToString("N0"), Hint = "In selected range" },
                new() { Label = "Confirmed", Value = confirmed.ToString("N0"), Hint = "Confirmed + completed", Tone = "good" },
                new() { Label = "Pending approval", Value = pending.ToString("N0"), Tone = pending > 0 ? "warn" : "" },
                new() { Label = "Cancelled", Value = cancelled.ToString("N0"), Hint = $"{cancelRate:0.#}% of range bookings" },
                new() { Label = "Previous period", Value = previous.ToString("N0"), Hint = RangeTrendHint(total, previous) },
                new() { Label = "Per day", Value = perDay.ToString("0.#"), Hint = $"Average over {range.Days} day(s)" }
            ],
            BreakdownTitle = "Bookings created in range, by status",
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

    private async Task<ModuleSummaryCard> BuildMembershipRangeSummaryAsync(
        ReportRange range, DateTime today, CancellationToken ct)
    {
        var from = range.FromUtc;
        var to = range.ToExclusiveUtc;
        var soonEnd = today.AddDays(30);

        var subs = await _db.Subscriptions
            .AsNoTracking()
            .Select(s => new { s.Status, s.StartDate, s.EndDate, s.CancelledAt, s.MembershipPlanId })
            .ToListAsync(ct);

        var active = subs.Where(s => s.Status == MembershipStatus.Active && s.EndDate.Date >= today).ToList();
        var suspended = subs.Count(s => s.Status == MembershipStatus.Suspended);
        var expiringSoon = active.Count(s => s.EndDate.Date <= soonEnd);
        var started = subs.Count(s => s.StartDate >= from && s.StartDate < to);
        var ending = subs.Count(s => s.EndDate >= from && s.EndDate < to);
        var cancelled = subs.Count(s => s.CancelledAt != null && s.CancelledAt >= from && s.CancelledAt < to);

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

        var narrative = subs.Count == 0
            ? "No subscriptions have been recorded yet."
            : $"{started} subscriptions started and {ending} ended in this range, {cancelled} cancelled. " +
              $"Right now {active.Count} subscriptions are active ({expiringSoon} expire within 30 days).";

        return new ModuleSummaryCard
        {
            ModuleNumber = 3,
            ModuleName = "Membership & Subscription",
            Title = "Membership summary",
            Narrative = narrative,
            ScopeNote = "Follows the date range: started, ending and cancelled subscriptions. Current snapshot (marked Now): active, expiring and suspended.",
            EmptyInRangeMessage = started + ending + cancelled == 0 ? "No subscriptions started, ended or were cancelled in the selected date range." : null,
            Metrics =
            [
                Snapshot("Active subscriptions", active.Count.ToString("N0"), tone: "good"),
                new() { Label = "Started", Value = started.ToString("N0"), Hint = "Start date in range" },
                new() { Label = "Ended", Value = ending.ToString("N0"), Hint = "End date in range" },
                new() { Label = "Cancelled", Value = cancelled.ToString("N0"), Hint = "Cancelled in range" },
                Snapshot("Expiring soon", expiringSoon.ToString("N0"), "Within the next 30 days", expiringSoon > 0 ? "warn" : ""),
                Snapshot("Suspended", suspended.ToString("N0"))
            ],
            BreakdownTitle = "Active members per plan (now)",
            Breakdown = perPlan
        };
    }

    private async Task<ModuleSummaryCard> BuildCheckInRangeSummaryAsync(
        ReportRange range, DateTime now, DateTime today, CancellationToken ct)
    {
        var from = range.FromUtc;
        var to = range.ToExclusiveUtc;
        var tomorrow = today.AddDays(1);

        var inRange = await _db.MemberCheckIns.CountAsync(c => c.CheckedInAt >= from && c.CheckedInAt < to, ct);
        var denied = await _db.MemberCheckIns.CountAsync(
            c => c.CheckedInAt >= from && c.CheckedInAt < to && c.Status == ClearanceStatus.Denied, ct);
        var guests = await _db.Guests.CountAsync(g => g.CreatedAt >= from && g.CreatedAt < to, ct);
        var onSite = await _db.MemberCheckIns.CountAsync(c =>
            c.CheckedOutAt == null &&
            (c.Status == ClearanceStatus.CheckedIn || c.Status == ClearanceStatus.UsingFacility), ct);

        var checkedInBookingIds = _db.MemberCheckIns
            .Where(c => c.BookingId != null && c.CheckedInAt >= today && c.CheckedInAt < tomorrow)
            .Select(c => c.BookingId!);
        var awaitingCheckIn = await _db.Bookings.CountAsync(b =>
            b.StartUtc >= today && b.StartUtc < tomorrow &&
            b.Status == BookingStatus.Confirmed &&
            !checkedInBookingIds.Contains(b.Id), ct);
        var pickupsPending = await _db.EquipmentRentals.CountAsync(
            r => r.Status == EquipmentRentalStatus.Active, ct);

        var approvalsPending = awaitingCheckIn + pickupsPending;
        var perDay = Math.Round((decimal)inRange / Math.Max(1, range.Days), 1);
        var narrative = inRange == 0
            ? $"Right now {onSite} members are on site and {approvalsPending} items need staff action."
            : $"{inRange} check-ins in this range ({perDay:0.#} per day), {denied} entries denied, {guests} guests registered. " +
              $"Right now {onSite} members are on site and {approvalsPending} items need staff action.";

        return new ModuleSummaryCard
        {
            ModuleNumber = 4,
            ModuleName = "Visitor Access & Check-in",
            Title = "Check-in summary",
            Narrative = narrative,
            ScopeNote = "Follows the date range: check-ins, denied entries and guests. Current snapshot (marked Now): on site, approvals pending.",
            EmptyInRangeMessage = inRange == 0 && guests == 0 ? "No check-ins or guest registrations in the selected date range." : null,
            Metrics =
            [
                new() { Label = "Check-ins", Value = inRange.ToString("N0"), Hint = "In selected range" },
                new() { Label = "Per day", Value = perDay.ToString("0.#"), Hint = $"Average over {range.Days} day(s)" },
                new() { Label = "Entry denied", Value = denied.ToString("N0"), Hint = "In selected range", Tone = denied > 0 ? "warn" : "" },
                new() { Label = "Guests registered", Value = guests.ToString("N0"), Hint = "In selected range" },
                Snapshot("Approvals pending", approvalsPending.ToString("N0"), "Check-ins due today + equipment pickups", approvalsPending > 0 ? "warn" : ""),
                Snapshot("On site", onSite.ToString("N0"), "Not yet checked out")
            ],
            BreakdownTitle = "Check-ins and staff actions",
            Breakdown =
            [
                new() { Label = "Check-ins in range", Count = inRange },
                new() { Label = "Entry denied in range", Count = denied },
                new() { Label = "Bookings awaiting check-in today (now)", Count = awaitingCheckIn },
                new() { Label = "Equipment pickups pending (now)", Count = pickupsPending }
            ]
        };
    }

    private async Task<ModuleSummaryCard> BuildPaymentRangeSummaryAsync(
        ReportRange range, DateTime now, CancellationToken ct)
    {
        var from = range.FromUtc;
        var to = range.ToExclusiveUtc;
        var (prevFrom, prevTo) = range.Previous;

        var completed = _db.PaymentTransactions
            .AsNoTracking()
            .Where(p => p.Status == PaymentStatus.Completed && p.CompletedAt != null);
        var revenue = await completed
            .Where(p => p.CompletedAt >= from && p.CompletedAt < to)
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
        var revenuePrev = await completed
            .Where(p => p.CompletedAt >= prevFrom && p.CompletedAt < prevTo)
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
        var paymentCount = await completed.CountAsync(p => p.CompletedAt >= from && p.CompletedAt < to, ct);

        var outstanding = await _db.Invoices
            .AsNoTracking()
            .Where(i => i.Status == InvoiceStatus.Unpaid || i.Status == InvoiceStatus.Overdue)
            .Select(i => new { i.Status, i.Amount, i.DueAt })
            .ToListAsync(ct);
        var overdue = outstanding.Where(i =>
            i.Status == InvoiceStatus.Overdue || (i.DueAt != null && i.DueAt < now)).ToList();

        var refunds = await _db.RefundRequests
            .AsNoTracking()
            .Select(r => new { r.Status, r.Amount, r.RequestedAt, r.ProcessedAt })
            .ToListAsync(ct);
        var refundPending = refunds.Count(r => r.Status == RefundStatus.Pending);
        var refundedInRange = refunds
            .Where(r => (r.Status == RefundStatus.Approved || r.Status == RefundStatus.Completed) &&
                        (r.ProcessedAt ?? r.RequestedAt) >= from && (r.ProcessedAt ?? r.RequestedAt) < to)
            .ToList();

        var invoicesByStatus = await _db.Invoices
            .AsNoTracking()
            .Where(i => i.IssuedAt >= from && i.IssuedAt < to)
            .GroupBy(i => i.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var narrative = paymentCount == 0 && refundedInRange.Count == 0 && invoicesByStatus.Count == 0
            ? $"Right now {outstanding.Count} invoices are outstanding (MYR {outstanding.Sum(i => i.Amount):N2}), {overdue.Count} overdue."
            : $"MYR {revenue:N2} collected in this range from {paymentCount} payments " +
              $"({RangeTrendHint(revenue, revenuePrev).ToLowerInvariant()}). " +
              $"{refundedInRange.Count} refunds issued (MYR {refundedInRange.Sum(r => r.Amount):N2}). " +
              $"Right now {outstanding.Count} invoices are outstanding (MYR {outstanding.Sum(i => i.Amount):N2}), {overdue.Count} overdue.";

        return new ModuleSummaryCard
        {
            ModuleNumber = 5,
            ModuleName = "Payment & Billing",
            Title = "Payment & billing summary",
            Narrative = narrative,
            ScopeNote = "Follows the date range: revenue, refunds issued and invoices issued. Current snapshot (marked Now): outstanding, overdue, pending refunds.",
            EmptyInRangeMessage = paymentCount == 0 && refundedInRange.Count == 0 && invoicesByStatus.Count == 0 ? "No payments, refunds or invoices in the selected date range." : null,
            Metrics =
            [
                new() { Label = "Revenue", Value = $"MYR {revenue:N2}", Hint = $"{paymentCount} completed payments", Tone = "good" },
                new() { Label = "Previous period", Value = $"MYR {revenuePrev:N2}", Hint = RangeTrendHint(revenue, revenuePrev) },
                Snapshot("Outstanding invoices", outstanding.Count.ToString("N0"), $"MYR {outstanding.Sum(i => i.Amount):N2} unpaid", outstanding.Count > 0 ? "warn" : ""),
                Snapshot("Overdue invoices", overdue.Count.ToString("N0"), $"MYR {overdue.Sum(i => i.Amount):N2} past due", overdue.Count > 0 ? "warn" : ""),
                new() { Label = "Refunds issued", Value = $"MYR {refundedInRange.Sum(r => r.Amount):N2}", Hint = $"{refundedInRange.Count} approved / completed in range" },
                Snapshot("Refunds pending", refundPending.ToString("N0"), "Awaiting review", refundPending > 0 ? "warn" : "")
            ],
            BreakdownTitle = "Invoices issued in range, by status",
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
}
