using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MIniProject.Data;
using MIniProject.Models;
using MIniProject.Services;
using MIniProject.ViewModels;
using QRCoder;

namespace MIniProject.Controllers;

[Authorize]
public class PaymentsController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly PaymentService _paymentService;
    private readonly ReceiptPdfService _receiptPdf;
    private readonly UserManager<ApplicationUser> _userManager;

    public PaymentsController(
        ApplicationDbContext db,
        PaymentService paymentService,
        ReceiptPdfService receiptPdf,
        UserManager<ApplicationUser> userManager)
    {
        _db = db;
        _paymentService = paymentService;
        _receiptPdf = receiptPdf;
        _userManager = userManager;
    }

    [HttpGet]
    public async Task<IActionResult> Pay(string id)
    {
        var (result, invoice) = await TryGetAuthorizedInvoiceAsync(id);
        if (result is not null)
        {
            return result;
        }

        return View(new PaymentMethodViewModel { Invoice = invoice! });
    }

    [HttpGet]
    public async Task<IActionResult> PayCard(string id)
    {
        var (result, invoice) = await TryGetAuthorizedInvoiceAsync(id);
        if (result is not null)
        {
            return result;
        }

        if (invoice!.Status is not InvoiceStatus.Unpaid and not InvoiceStatus.Overdue)
        {
            return RedirectToAction(nameof(History));
        }

        return View(new CardPaymentViewModel
        {
            InvoiceId = invoice.Id,
            InvoiceNumber = invoice.InvoiceNumber,
            Amount = invoice.Amount,
            Description = invoice.Description,
            ExpiryMonth = DateTime.Today.Month,
            ExpiryYear = DateTime.Today.Year
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> PayCard(CardPaymentViewModel model)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user is null)
        {
            return Challenge();
        }

        var (result, invoice) = await TryGetAuthorizedInvoiceAsync(model.InvoiceId);
        if (result is not null)
        {
            return result;
        }

        model.InvoiceNumber = invoice!.InvoiceNumber;
        model.Amount = invoice.Amount;
        model.Description = invoice.Description;

        ValidateCardDetails(model);
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        if (invoice!.Status is InvoiceStatus.Paid or InvoiceStatus.PartiallyRefunded or InvoiceStatus.Refunded)
        {
            TempData["Warning"] = "This invoice has already been paid. No second payment was created.";
            return RedirectAfterPayment(invoice);
        }

        var digits = Regex.Replace(model.CardNumber, @"\D", string.Empty);
        var last4 = digits[^4..];
        var method = $"Card ending {last4}";

        var (ok, error, emailWarning) = await _paymentService.PayInvoiceAsync(model.InvoiceId, user.Id, method);
        if (!ok)
        {
            if (error is not null &&
                error.Contains("already been paid", StringComparison.OrdinalIgnoreCase))
            {
                TempData["Warning"] = error;
                return RedirectAfterPayment(invoice);
            }

            TempData["Error"] = error;
            return RedirectToAction(nameof(Pay), new { id = model.InvoiceId });
        }

        SetPaymentSuccessFlash(invoice, "Card", model.InvoiceId);
        if (!string.IsNullOrWhiteSpace(emailWarning))
        {
            TempData["Warning"] = emailWarning;
        }

        return RedirectAfterPayment(invoice);
    }

    [HttpGet]
    public async Task<IActionResult> PayEWallet(string id)
    {
        var (result, invoice) = await TryGetAuthorizedInvoiceAsync(id);
        if (result is not null)
        {
            return result;
        }

        if (invoice!.Status is not InvoiceStatus.Unpaid and not InvoiceStatus.Overdue)
        {
            return RedirectToAction(nameof(History));
        }

        var reference = $"EW-{invoice.InvoiceNumber}-{invoice.Id}";
        var payload = $"kotapermai://pay?ref={reference}&amount={invoice.Amount:0.00}&currency=MYR&invoice={invoice.InvoiceNumber}";

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.Q);
        var qr = new PngByteQRCode(data);

        return View(new EWalletPaymentViewModel
        {
            InvoiceId = invoice.Id,
            InvoiceNumber = invoice.InvoiceNumber,
            Amount = invoice.Amount,
            Description = invoice.Description,
            PaymentReference = reference,
            QrBase64 = Convert.ToBase64String(qr.GetGraphic(8))
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmEWallet(string id)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user is null)
        {
            return Challenge();
        }

        var (authResult, invoice) = await TryGetAuthorizedInvoiceAsync(id, includePayments: true);
        if (authResult is not null)
        {
            return authResult;
        }

        // Idempotent: a second "I have scanned and paid" must not create another payment.
        if (invoice!.Status is InvoiceStatus.Paid or InvoiceStatus.PartiallyRefunded or InvoiceStatus.Refunded ||
            invoice.Payments.Any(p => p.Status is PaymentStatus.Completed or PaymentStatus.Refunded))
        {
            TempData["Warning"] = "This invoice has already been paid. No second payment was created.";
            return RedirectAfterPayment(invoice);
        }

        var (ok, error, emailWarning) = await _paymentService.PayInvoiceAsync(id, user.Id, "E-Wallet");
        if (!ok)
        {
            // Already-paid races surface as a friendly notice rather than a hard error.
            if (error is not null &&
                error.Contains("already been paid", StringComparison.OrdinalIgnoreCase))
            {
                TempData["Warning"] = error;
                return RedirectAfterPayment(invoice);
            }

            TempData["Error"] = error;
            return RedirectToAction(nameof(PayEWallet), new { id });
        }

        SetPaymentSuccessFlash(invoice!, "E-wallet", id);
        if (!string.IsNullOrWhiteSpace(emailWarning))
        {
            TempData["Warning"] = emailWarning;
        }

        return RedirectAfterPayment(invoice!);
    }

    /// <summary>
    /// Downloads the payment receipt PDF for a paid invoice (INV-… / EQ-…).
    /// Members may only download their own; Staff/Administrator may download any member's.
    /// </summary>
    public async Task<IActionResult> Receipt(string id)
    {
        var (result, invoice) = await TryGetAuthorizedInvoiceAsync(id, includePayments: true, includeUser: true);
        if (result is not null)
        {
            return result;
        }

        if (invoice!.Status is not (InvoiceStatus.Paid or InvoiceStatus.Refunded or InvoiceStatus.PartiallyRefunded))
        {
            TempData["Error"] = "A payment receipt is available only after the invoice is paid.";
            if (User.IsInRole(AppRoles.Administrator))
            {
                return RedirectToAction("Index", "Admin", new { tab = "invoices" });
            }

            return RedirectToAction(nameof(History));
        }

        var payment = invoice.Payments
            .Where(p => p.Status is PaymentStatus.Completed or PaymentStatus.Refunded)
            .OrderByDescending(p => p.CompletedAt ?? p.CreatedAt)
            .FirstOrDefault();

        var member = invoice.User ?? await _userManager.FindByIdAsync(invoice.UserId);
        if (member is null)
        {
            return NotFound();
        }

        List<EquipmentRental> rentals = [];
        MembershipPlan? plan = null;
        var rentalBookingId = invoice.BookingId ?? TryParseEquipmentInvoiceBookingId(invoice);
        if (rentalBookingId is not null)
        {
            rentals = await _db.EquipmentRentals
                .Include(r => r.InventoryItem)
                .Where(r => r.BookingId == rentalBookingId)
                .ToListAsync();

            plan = await _db.Subscriptions
                .AsNoTracking()
                .Include(s => s.MembershipPlan)
                .Where(s => s.UserId == invoice.UserId)
                .OrderByDescending(s => s.StartDate)
                .Select(s => s.MembershipPlan)
                .FirstOrDefaultAsync();
        }

        var clubName = await GetClubNameAsync();
        var document = ReceiptPdfService.BuildDocumentFromInvoice(
            invoice, member, clubName, payment, rentals, plan);
        var pdf = _receiptPdf.BuildPaymentReceipt(document);
        var fileName = $"Receipt-{ReceiptPdfService.SafeFileToken(document.ReceiptNumber)}.pdf";
        return File(pdf, "application/pdf", fileName);
    }

    /// <summary>Downloads the refund receipt PDF when the refund is Completed.</summary>
    public async Task<IActionResult> RefundReceipt(string id)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user is null)
        {
            return Challenge();
        }

        var refund = await _db.RefundRequests
            .Include(r => r.Invoice!)
                .ThenInclude(i => i.User)
            .Include(r => r.Invoice!)
                .ThenInclude(i => i.Payments)
            .Include(r => r.Invoice!)
                .ThenInclude(i => i.Subscription!)
                .ThenInclude(s => s.MembershipPlan)
            .FirstOrDefaultAsync(r => r.Id == id);

        if (refund?.Invoice is null)
        {
            return NotFound();
        }

        var isStaff = User.IsInRole(AppRoles.Staff) || User.IsInRole(AppRoles.Administrator);
        if (!isStaff && refund.Invoice.UserId != user.Id)
        {
            return Forbid();
        }

        if (refund.Status != RefundStatus.Completed)
        {
            TempData["Error"] = "A refund receipt is available only after an administrator approves the refund.";
            return RedirectToAction(nameof(History));
        }

        string approvedByName = "Administrator";
        if (!string.IsNullOrWhiteSpace(refund.ProcessedByUserId))
        {
            var admin = await _userManager.FindByIdAsync(refund.ProcessedByUserId);
            if (admin is not null)
            {
                approvedByName = string.IsNullOrWhiteSpace(admin.FullName)
                    ? (admin.Email ?? "Administrator")
                    : admin.FullName;
            }
        }

        var originalPayment = refund.Invoice.Payments
            .Where(p => p.Status is PaymentStatus.Completed or PaymentStatus.Refunded)
            .OrderByDescending(p => p.CompletedAt ?? p.CreatedAt)
            .FirstOrDefault();

        var refundPercent = refund.Invoice.Amount > 0
            ? (int)Math.Round(refund.Amount / refund.Invoice.Amount * 100m, MidpointRounding.AwayFromZero)
            : 0;

        var member = refund.Invoice.User;
        var clubName = await GetClubNameAsync();
        var document = new RefundReceiptDocument
        {
            ClubName = clubName,
            RefundReference = refund.Id,
            RefundId = refund.Id,
            InvoiceNumber = refund.Invoice.InvoiceNumber,
            InvoiceId = refund.Invoice.Id,
            OriginalPaymentReference = originalPayment?.Reference ?? string.Empty,
            OriginalInvoiceAmount = refund.Invoice.Amount,
            RefundAmount = refund.Amount,
            RefundPercent = refundPercent,
            Reason = refund.Reason,
            ApprovedAtLocal = refund.ProcessedAt?.ToLocalTime(),
            ApprovedByName = approvedByName,
            MemberName = member?.FullName ?? "Member",
            MemberId = member?.Id ?? refund.Invoice.UserId,
            MemberEmail = member?.Email ?? string.Empty,
            Status = "Completed"
        };

        var pdf = _receiptPdf.BuildRefundReceipt(document);
        var fileName = $"RefundReceipt-{ReceiptPdfService.SafeFileToken(document.RefundReference)}.pdf";
        return File(pdf, "application/pdf", fileName);
    }

    public async Task<IActionResult> History()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user is null)
        {
            return Challenge();
        }

        var isStaff = User.IsInRole(AppRoles.Staff) || User.IsInRole(AppRoles.Administrator);
        var query = _db.Invoices
            .Include(i => i.Payments)
            .Include(i => i.Refunds)
            .Include(i => i.Booking!)
                .ThenInclude(b => b.Facility)
            .Include(i => i.Subscription!)
                .ThenInclude(s => s.MembershipPlan)
            .AsQueryable();

        if (!isStaff)
        {
            query = query.Where(i => i.UserId == user.Id);
        }

        var invoices = await query.OrderByDescending(i => i.IssuedAt).ToListAsync();
        var timeline = new List<PaymentHistoryItem>();

        var adminIds = invoices
            .SelectMany(i => i.Refunds)
            .Select(r => r.ProcessedByUserId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct()
            .ToList();
        var adminNames = new Dictionary<string, string>();
        if (adminIds.Count > 0)
        {
            var admins = await _db.Users
                .AsNoTracking()
                .Where(u => adminIds.Contains(u.Id))
                .Select(u => new { u.Id, u.FullName, u.Email })
                .ToListAsync();
            foreach (var admin in admins)
            {
                adminNames[admin.Id] = string.IsNullOrWhiteSpace(admin.FullName)
                    ? (admin.Email ?? "Administrator")
                    : admin.FullName;
            }
        }

        foreach (var invoice in invoices)
        {
            foreach (var payment in invoice.Payments.Where(p => p.Status is PaymentStatus.Completed or PaymentStatus.Refunded))
            {
                timeline.Add(new PaymentHistoryItem
                {
                    Type = "Payment",
                    When = payment.CompletedAt ?? payment.CreatedAt,
                    Title = invoice.Description,
                    Detail = $"{invoice.InvoiceNumber} · {payment.Method}" +
                             (string.IsNullOrWhiteSpace(payment.Reference) ? string.Empty : $" · {payment.Reference}"),
                    Amount = payment.Amount,
                    Status = payment.Status.ToString(),
                    StatusLabel = payment.Status.ToString(),
                    InvoiceId = invoice.Id,
                    IsCredit = false
                });
            }

            foreach (var refund in invoice.Refunds)
            {
                var detailParts = new List<string>
                {
                    invoice.InvoiceNumber,
                    $"ref {refund.Id}"
                };
                if (invoice.BookingId is not null)
                {
                    detailParts.Add($"booking {invoice.BookingId}");
                }

                if (refund.Status == RefundStatus.Completed &&
                    !string.IsNullOrWhiteSpace(refund.ProcessedByUserId) &&
                    adminNames.TryGetValue(refund.ProcessedByUserId, out var approvedBy))
                {
                    detailParts.Add($"approved by {approvedBy}");
                }

                if (refund.Status == RefundStatus.Rejected && !string.IsNullOrWhiteSpace(refund.Reason))
                {
                    detailParts.Add(refund.Reason);
                }

                timeline.Add(new PaymentHistoryItem
                {
                    Type = "Refund",
                    When = refund.ProcessedAt ?? refund.RequestedAt,
                    Title = refund.Reason.StartsWith("Downgrade", StringComparison.OrdinalIgnoreCase)
                        ? "Membership downgrade refund"
                        : "Refund",
                    Detail = string.Join(" · ", detailParts),
                    Amount = refund.Amount,
                    Status = refund.Status.ToString(),
                    StatusLabel = PaymentService.FormatRefundStatus(refund.Status),
                    InvoiceId = invoice.Id,
                    RefundId = refund.Id,
                    IsCredit = true
                });
            }
        }

        var unpaid = invoices
            .Where(i => i.Status is InvoiceStatus.Unpaid or InvoiceStatus.Overdue)
            .OrderBy(i => i.DueAt ?? i.IssuedAt)
            .ToList();

        return View(new PaymentHistoryViewModel
        {
            UnpaidInvoices = unpaid,
            Timeline = timeline.OrderByDescending(t => t.When).ToList(),
            TotalPaid = timeline.Where(t => t.Type == "Payment").Sum(t => t.Amount),
            TotalRefunded = timeline.Where(t => t.Type == "Refund" && t.Status == nameof(RefundStatus.Completed)).Sum(t => t.Amount),
            UnpaidCount = unpaid.Count
        });
    }

    private void SetPaymentSuccessFlash(Invoice invoice, string channelLabel, string invoiceId)
    {
        TempData["Success"] = invoice.BookingId is not null
            ? $"{channelLabel} payment successful. Your booking is confirmed and a confirmation email has been sent."
            : $"{channelLabel} payment successful. Your receipt is ready to download.";
        TempData["ReceiptDownloadInvoiceId"] = invoiceId;
    }

    private IActionResult RedirectAfterPayment(Invoice invoice)
    {
        if (invoice.BookingId is not null)
        {
            return RedirectToAction("Details", "Bookings", new { id = invoice.BookingId });
        }

        if (invoice.SubscriptionId is not null)
        {
            return RedirectToAction("Manage", "Membership");
        }

        return RedirectToAction(nameof(History));
    }

    private async Task<string> GetClubNameAsync() =>
        await _db.SystemSettings
            .Where(s => s.Key == "ClubhouseName")
            .Select(s => s.Value)
            .FirstOrDefaultAsync() ?? "Kota Permai Golf & Country Club";

    /// <summary>
    /// Standalone EQ- invoices keep BookingId null; recover the booking from the description
    /// ("Equipment rental for booking #B0001: …") so line items can still be itemised.
    /// </summary>
    private static string? TryParseEquipmentInvoiceBookingId(Invoice invoice)
    {
        if (!invoice.InvoiceNumber.StartsWith("EQ-", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var match = Regex.Match(
            invoice.Description ?? string.Empty,
            @"booking\s+#?(?<id>[A-Za-z0-9\-]+)",
            RegexOptions.IgnoreCase);
        return match.Success ? match.Groups["id"].Value : null;
    }

    private async Task<(IActionResult? Result, Invoice? Invoice)> TryGetAuthorizedInvoiceAsync(
        string id,
        bool includePayments = false,
        bool includeUser = false)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user is null)
        {
            return (Challenge(), null);
        }

        IQueryable<Invoice> query = _db.Invoices
            .Include(i => i.Booking)!.ThenInclude(b => b!.Facility)
            .Include(i => i.Subscription)!.ThenInclude(s => s!.MembershipPlan);

        if (includePayments)
        {
            query = query.Include(i => i.Payments);
        }

        if (includeUser)
        {
            query = query.Include(i => i.User);
        }

        var invoice = await query.FirstOrDefaultAsync(i => i.Id == id);
        if (invoice is null)
        {
            return (NotFound(), null);
        }

        var isStaff = User.IsInRole(AppRoles.Staff) || User.IsInRole(AppRoles.Administrator);
        if (!isStaff && invoice.UserId != user.Id)
        {
            return (Forbid(), null);
        }

        return (null, invoice);
    }

    private void ValidateCardDetails(CardPaymentViewModel model)
    {
        var digits = Regex.Replace(model.CardNumber ?? string.Empty, @"\D", string.Empty);
        if (digits.Length != 16 || !digits.All(char.IsDigit))
        {
            ModelState.AddModelError(nameof(model.CardNumber), "Card number must be exactly 16 digits (grouped by 4).");
        }

        var currentYear = DateTime.Today.Year;
        var currentMonth = DateTime.Today.Month;
        if (model.ExpiryYear < currentYear || (model.ExpiryYear == currentYear && model.ExpiryMonth < currentMonth))
        {
            ModelState.AddModelError(nameof(model.ExpiryMonth), "Card has expired.");
        }

        if (model.ExpiryYear > currentYear + 20)
        {
            ModelState.AddModelError(nameof(model.ExpiryYear), "Enter a valid expiry year.");
        }
    }
}
