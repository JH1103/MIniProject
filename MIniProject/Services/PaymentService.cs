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

        if (invoice.Status != InvoiceStatus.Unpaid && invoice.Status != InvoiceStatus.Overdue)
        {
            return (false, "Invoice is not payable.", null);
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

    public decimal CalculateRefundAmount(Booking booking, IEnumerable<SystemSetting> settings, bool cancelledByClubhouse)
    {
        if (cancelledByClubhouse)
        {
            return booking.Amount;
        }

        var fullHours = int.Parse(settings.FirstOrDefault(s => s.Key == "RefundFullHours")?.Value ?? "48");
        var halfHours = int.Parse(settings.FirstOrDefault(s => s.Key == "RefundHalfHours")?.Value ?? "24");
        var hoursUntil = (booking.StartUtc - DateTime.UtcNow).TotalHours;

        if (hoursUntil >= fullHours)
        {
            return booking.Amount;
        }

        if (hoursUntil >= halfHours)
        {
            return Math.Round(booking.Amount * 0.5m, 2);
        }

        return 0m;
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
        var halfHours = int.Parse(settings.FirstOrDefault(s => s.Key == "RefundHalfHours")?.Value ?? "24");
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
            NoRefundWithinHours = invoiceWasPaid && refundAmount <= 0 ? halfHours : null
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
