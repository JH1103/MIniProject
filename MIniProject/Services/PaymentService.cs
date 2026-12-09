using Microsoft.EntityFrameworkCore;
using MIniProject.Data;
using MIniProject.Models;
using MIniProject.ViewModels;

namespace MIniProject.Services;

public class PaymentService
{
    private readonly ApplicationDbContext _db;
    private readonly BookingService _bookingService;
    private readonly BookingNotificationService _notifications;

    public PaymentService(
        ApplicationDbContext db,
        BookingService bookingService,
        BookingNotificationService notifications)
    {
        _db = db;
        _bookingService = bookingService;
        _notifications = notifications;
    }

    public async Task<(bool Ok, string? Error, string? EmailWarning)> PayInvoiceAsync(string invoiceId, string userId, string method, CancellationToken ct = default)
    {
        var invoice = await _db.Invoices
            .Include(i => i.Booking)
            .FirstOrDefaultAsync(i => i.Id == invoiceId && i.UserId == userId, ct);

        if (invoice is null)
        {
            return (false, "Invoice not found.", null);
        }

        if (invoice.Status is InvoiceStatus.Paid or InvoiceStatus.PartiallyRefunded or InvoiceStatus.Refunded)
        {
            return (false, "This invoice has already been paid. No second payment was created.", null);
        }

        if (invoice.Status != InvoiceStatus.Unpaid && invoice.Status != InvoiceStatus.Overdue)
        {
            return (false, "This invoice is no longer payable.", null);
        }

        // Idempotent guard for concurrent double-submits racing the status check above.
        var existingPayment = await _db.PaymentTransactions
            .AsNoTracking()
            .AnyAsync(
                p => p.InvoiceId == invoice.Id &&
                     (p.Status == PaymentStatus.Completed || p.Status == PaymentStatus.Refunded),
                ct);
        if (existingPayment)
        {
            return (false, "This invoice has already been paid. No second payment was created.", null);
        }

        if (invoice.Booking is not null &&
            invoice.Booking.PaymentHoldExpiresAt is not null &&
            invoice.Booking.PaymentHoldExpiresAt < DateTime.UtcNow &&
            invoice.Booking.Status == BookingStatus.AwaitingPayment)
        {
            invoice.Booking.Status = BookingStatus.Cancelled;
            invoice.Booking.CancelledAt = DateTime.UtcNow;
            invoice.Status = InvoiceStatus.Cancelled;
            await _bookingService.CancelLinkedEquipmentRentalsAsync([invoice.Booking.Id], ct);
            await _db.SaveChangesAsync(ct);
            return (false, "Payment hold expired. The booking was released.", null);
        }

        var payment = new PaymentTransaction
        {
            InvoiceId = invoice.Id,
            Amount = invoice.Amount,
            Method = method,
            Status = PaymentStatus.Completed,
            Reference = $"PAY-{Guid.NewGuid():N}"[..18].ToUpperInvariant(),
            CreatedAt = DateTime.UtcNow,
            CompletedAt = DateTime.UtcNow
        };

        _db.PaymentTransactions.Add(payment);
        invoice.Status = InvoiceStatus.Paid;
        invoice.PaidAt = DateTime.UtcNow;

        if (invoice.Booking is not null)
        {
            invoice.Booking.Status = BookingStatus.Confirmed;
            invoice.Booking.ConfirmedAt = DateTime.UtcNow;
            invoice.Booking.PaymentHoldExpiresAt = null;
        }

        if (invoice.SubscriptionId is not null)
        {
            var sub = await _db.Subscriptions.Include(s => s.User).FirstOrDefaultAsync(s => s.Id == invoice.SubscriptionId, ct);
            if (sub is not null)
            {
                // Enforce a single active membership plan per account.
                var others = await _db.Subscriptions
                    .Where(s => s.UserId == sub.UserId &&
                                s.Id != sub.Id &&
                                (s.Status == MembershipStatus.Active || s.Status == MembershipStatus.Suspended))
                    .ToListAsync(ct);
                foreach (var other in others)
                {
                    MembershipChangeHelper.DeactivateSubscription(other);
                }

                sub.Status = MembershipStatus.Active;
                sub.CancelledAt = null;
                if (sub.User is not null)
                {
                    sub.User.MembershipStatus = MembershipStatus.Active;
                }
            }
        }

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = userId,
            Action = "PaymentCompleted",
            Entity = $"Invoice:{invoice.Id}",
            Details = $"{payment.Reference} via {method}"
        });

        await _db.SaveChangesAsync(ct);

        string? emailWarning = null;
        if (invoice.Booking is not null && invoice.Booking.Status == BookingStatus.Confirmed)
        {
            var email = await _notifications.SendConfirmationAsync(invoice.Booking.Id, ct);
            if (!email.Success)
            {
                emailWarning = email.ErrorMessage
                    ?? "Payment succeeded, but the booking confirmation email could not be sent.";
            }
            else if (email.Mode == EmailDeliveryMode.FileFallback)
            {
                emailWarning =
                    "Payment succeeded. SMTP is not configured, so the booking confirmation was saved under App_Data/emails (Development fallback).";
            }
        }

        return (true, null, emailWarning);
    }

    /// <summary>
    /// Member cancel refund for paid bookings (staff/admin cancels stay full amount):
    /// &gt; high hours → high %; mid..high inclusive → mid %; low..&lt;mid → low %; &lt; low → 0%.
    /// Defaults: &gt;48h 75%, 24–48h 50%, 4–&lt;24h 25%, &lt;4h 0%.
    /// </summary>
    public decimal CalculateRefundAmount(Booking booking, IEnumerable<SystemSetting> settings, bool cancelledByClubhouse)
    {
        if (cancelledByClubhouse)
        {
            // Staff/Admin cancel: full booking amount (unchanged; not tied to member tiers).
            return booking.Amount;
        }

        var policy = RefundPolicy.FromSettings(settings);
        var hoursUntil = (booking.StartUtc - DateTime.UtcNow).TotalHours;
        var percent = policy.PercentForHoursUntil(hoursUntil);
        if (percent <= 0)
        {
            return 0m;
        }

        return Math.Round(booking.Amount * percent / 100m, 2);
    }

    public async Task<CancelBookingResult> RequestRefundAsync(
        string bookingId,
        string userId,
        string reason,
        bool byClubhouse,
        CancellationToken ct = default)
    {
        var booking = await _db.Bookings
            .Include(b => b.Facility)
            .Include(b => b.Invoice)!.ThenInclude(i => i!.Payments)
            .FirstOrDefaultAsync(b => b.Id == bookingId, ct);

        if (booking is null)
        {
            return CancelBookingResult.Fail("Booking not found.");
        }

        if (!byClubhouse && booking.MemberId != userId)
        {
            return CancelBookingResult.Fail("You can only cancel your own bookings.");
        }

        if (booking.Status is BookingStatus.Cancelled or BookingStatus.Completed)
        {
            return CancelBookingResult.Fail("Booking cannot be cancelled.");
        }

        var settings = await _db.SystemSettings.ToListAsync(ct);
        var policy = RefundPolicy.FromSettings(settings);
        var invoiceWasPaid = booking.Invoice?.Status == InvoiceStatus.Paid;
        var refundAmount = invoiceWasPaid
            ? CalculateRefundAmount(booking, settings, byClubhouse)
            : 0m;

        booking.Status = BookingStatus.Cancelled;
        booking.CancelledAt = DateTime.UtcNow;

        RefundStatus? createdRefundStatus = null;
        if (booking.Invoice is not null)
        {
            if (booking.Invoice.Status is InvoiceStatus.Unpaid or InvoiceStatus.Overdue)
            {
                booking.Invoice.Status = InvoiceStatus.Cancelled;
            }
            else if (refundAmount > 0)
            {
                // Member cancels → Pending (needs admin Approve). Staff/Admin cancels → Approved
                // (still needs one admin Approve click to mark Completed + flip payment status).
                createdRefundStatus = byClubhouse ? RefundStatus.Approved : RefundStatus.Pending;
                _db.RefundRequests.Add(new RefundRequest
                {
                    InvoiceId = booking.Invoice.Id,
                    Amount = refundAmount,
                    Reason = reason,
                    Status = createdRefundStatus.Value
                });

                if (byClubhouse)
                {
                    booking.Invoice.Status = refundAmount >= booking.Invoice.Amount
                        ? InvoiceStatus.Refunded
                        : InvoiceStatus.PartiallyRefunded;
                }
            }
        }

        // Linked rentals become Cancelled (inactive) so the member cannot keep using them.
        await _bookingService.CancelLinkedEquipmentRentalsAsync([booking.Id], ct);

        if (byClubhouse)
        {
            _db.AuditLogs.Add(StaffActivityActions.Entry(
                StaffActivityActionType.BookingCancelledByStaff,
                userId,
                $"Booking:{booking.Id}",
                $"{booking.Facility?.Name} {booking.StartUtc:u} · {reason}" +
                (refundAmount > 0 ? $" · refund MYR {refundAmount:N2}" : string.Empty)));
        }

        await _db.SaveChangesAsync(ct);
        return new CancelBookingResult
        {
            Ok = true,
            InvoiceWasPaid = invoiceWasPaid,
            RefundAmount = refundAmount,
            RefundStatus = createdRefundStatus,
            NoRefundWithinHours = invoiceWasPaid && refundAmount <= 0 ? policy.LowHours : null
        };
    }

    public static string FormatRefundStatus(RefundStatus status) => status switch
    {
        RefundStatus.Pending or RefundStatus.Approved => "Pending admin approval",
        RefundStatus.Rejected => "Rejected",
        RefundStatus.Completed => "Completed",
        _ => status.ToString()
    };
}

/// <summary>
/// Member cancel refund tiers from SystemSettings.
/// Boundaries: &gt; HighHours → High%; MidHours..HighHours inclusive → Mid%;
/// LowHours..&lt; MidHours → Low%; &lt; LowHours → 0%.
/// </summary>
public sealed class RefundPolicy
{
    public const string HighHoursKey = "RefundHighHours";
    public const string MidHoursKey = "RefundMidHours";
    public const string LowHoursKey = "RefundLowHours";
    public const string HighPercentKey = "RefundHighPercent";
    public const string MidPercentKey = "RefundMidPercent";
    public const string LowPercentKey = "RefundLowPercent";

    public const int DefaultHighHours = 48;
    public const int DefaultMidHours = 24;
    public const int DefaultLowHours = 4;
    public const int DefaultHighPercent = 75;
    public const int DefaultMidPercent = 50;
    public const int DefaultLowPercent = 25;

    public int HighHours { get; init; } = DefaultHighHours;
    public int MidHours { get; init; } = DefaultMidHours;
    public int LowHours { get; init; } = DefaultLowHours;
    public int HighPercent { get; init; } = DefaultHighPercent;
    public int MidPercent { get; init; } = DefaultMidPercent;
    public int LowPercent { get; init; } = DefaultLowPercent;

    public static readonly (string Key, string DefaultValue, string Label, string Description)[] SettingDefinitions =
    [
        (HighHoursKey, DefaultHighHours.ToString(), "High-tier hours", "More than this many hours before start → high % refund."),
        (HighPercentKey, DefaultHighPercent.ToString(), "High-tier percent", "Refund percent when cancelling more than the high-tier hours before start (default 75)."),
        (MidHoursKey, DefaultMidHours.ToString(), "Mid-tier hours", "From this many hours through the high-tier hours → mid % refund."),
        (MidPercentKey, DefaultMidPercent.ToString(), "Mid-tier percent", "Refund percent for the mid window (default 50)."),
        (LowHoursKey, DefaultLowHours.ToString(), "Low-tier hours", "From this many hours up to (but not including) mid-tier hours → low %; below this → 0%."),
        (LowPercentKey, DefaultLowPercent.ToString(), "Low-tier percent", "Refund percent for the low window (default 25).")
    ];

    public static RefundPolicy FromSettings(IEnumerable<SystemSetting> settings)
    {
        var map = settings.ToDictionary(s => s.Key, s => s.Value, StringComparer.OrdinalIgnoreCase);
        return new RefundPolicy
        {
            HighHours = ReadInt(map, HighHoursKey, DefaultHighHours),
            MidHours = ReadInt(map, MidHoursKey, DefaultMidHours),
            LowHours = ReadInt(map, LowHoursKey, DefaultLowHours),
            HighPercent = ReadInt(map, HighPercentKey, DefaultHighPercent),
            MidPercent = ReadInt(map, MidPercentKey, DefaultMidPercent),
            LowPercent = ReadInt(map, LowPercentKey, DefaultLowPercent)
        };
    }

    public int PercentForHoursUntil(double hoursUntil)
    {
        // > HighHours → High%; Mid..High inclusive → Mid%; Low..&lt;Mid → Low%; &lt;Low → 0.
        if (hoursUntil > HighHours)
        {
            return HighPercent;
        }

        if (hoursUntil >= MidHours)
        {
            return MidPercent;
        }

        if (hoursUntil >= LowHours)
        {
            return LowPercent;
        }

        return 0;
    }

    public string SummaryText() =>
        $"> {HighHours}h → {HighPercent}%; {MidHours}–{HighHours}h → {MidPercent}%; {LowHours}–<{MidHours}h → {LowPercent}%; <{LowHours}h → 0% (pending admin approval when > 0).";

    public static string? LabelForKey(string key) =>
        SettingDefinitions.FirstOrDefault(d => d.Key == key).Label;

    public static string? DescriptionForKey(string key) =>
        SettingDefinitions.FirstOrDefault(d => d.Key == key).Description;

    private static int ReadInt(IReadOnlyDictionary<string, string> map, string key, int fallback) =>
        map.TryGetValue(key, out var raw) && int.TryParse(raw, out var value) ? value : fallback;
}

/// <summary>Outcome of cancelling a booking (and optionally creating a refund request).</summary>
public sealed class CancelBookingResult
{
    public bool Ok { get; init; }
    public string? Error { get; init; }
    public bool InvoiceWasPaid { get; init; }
    public decimal RefundAmount { get; init; }
    public RefundStatus? RefundStatus { get; init; }
    public int? NoRefundWithinHours { get; init; }

    public static CancelBookingResult Fail(string error) => new() { Ok = false, Error = error };
}
