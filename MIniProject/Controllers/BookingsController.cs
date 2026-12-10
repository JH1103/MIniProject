using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MIniProject.Data;
using MIniProject.Models;
using MIniProject.Services;
using MIniProject.ViewModels;

namespace MIniProject.Controllers;

[Authorize]
public class BookingsController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly BookingService _bookingService;
    private readonly PaymentService _paymentService;
    private readonly UserManager<ApplicationUser> _userManager;

    public BookingsController(
        ApplicationDbContext db,
        BookingService bookingService,
        PaymentService paymentService,
        UserManager<ApplicationUser> userManager)
    {
        _db = db;
        _bookingService = bookingService;
        _paymentService = paymentService;
        _userManager = userManager;
    }

    [Authorize]
    [HttpGet]
    public async Task<IActionResult> Create(string facilityId, DateTime? date, string? start, string? end)
    {
        var adminBlock = RejectAdministratorBooking(facilityId, date);
        if (adminBlock is not null)
        {
            return adminBlock;
        }

        if (!User.IsInRole(AppRoles.Member))
        {
            return Forbid();
        }

        var facility = await _db.Facilities
            .Include(f => f.InventoryItems)
            .FirstOrDefaultAsync(f => f.Id == facilityId && f.IsActive);
        if (facility is null)
        {
            return NotFound();
        }

        var user = await _userManager.GetUserAsync(User);
        if (user is null)
        {
            return Challenge();
        }

        var subscription = await _bookingService.GetActiveSubscriptionAsync(user.Id);
        if (subscription?.MembershipPlan is null)
        {
            TempData["Error"] = "You need an active membership before booking.";
            return RedirectToAction("Plans", "Membership");
        }

        var day = (date ?? DateTime.Today).Date;
        var dayStart = DateTime.SpecifyKind(day, DateTimeKind.Local).ToUniversalTime();
        var dayEnd = dayStart.AddDays(1);
        var bookings = await _db.Bookings.Where(b => b.FacilityId == facilityId && b.StartUtc < dayEnd && b.EndUtc > dayStart).ToListAsync();
        var blockOuts = await _db.FacilityBlockOuts.Where(b => b.FacilityId == facilityId && b.StartUtc < dayEnd && b.EndUtc > dayStart).ToListAsync();
        var slots = _bookingService.GetDaySlots(facility, day, bookings, blockOuts);

        var model = new BookingCreateViewModel
        {
            FacilityId = facility.Id,
            FacilityName = facility.Name,
            FacilityImageUrl = facility.ImageUrl,
            BookingMode = facility.BookingMode,
            HourlyRate = facility.HourlyRate,
            FacilityCapacity = Math.Max(1, facility.Capacity),
            UnitLabel = facility.UnitLabel,
            RequiresUnitSelection = facility.RequiresUnitSelection,
            MemberDisplayName = user.FullName,
            MembershipPlanName = subscription.MembershipPlan.Name,
            DiscountPercent = subscription.MembershipPlan.DiscountPercent,
            Date = day,
            SlotStart = start ?? string.Empty,
            SlotEnd = end ?? string.Empty,
            AvailableSlots = slots.Select(s => new SlotOption
            {
                Start = s.Start.ToString("HH:mm"),
                End = s.End.ToString("HH:mm"),
                Available = s.Available,
                State = s.State,
                Capacity = s.Capacity,
                RemainingPlaces = s.RemainingPlaces,
                TakenUnitNumbers = s.TakenUnitNumbers.ToList()
            }).ToList(),
            Equipment = facility.InventoryItems
                .Where(i => i.Condition != InventoryCondition.Retired)
                .OrderBy(i => i.Name)
                .Select(i => new EquipmentOption
                {
                    Id = i.Id,
                    Name = i.Name,
                    Quantity = i.Quantity,
                    Condition = i.Condition.ToString(),
                    DailyFee = EquipmentPricing.FeePerUnitPerDay
                }).ToList()
        };

        return View(model);
    }

    [Authorize]
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(BookingCreateViewModel model)
    {
        var adminBlock = RejectAdministratorBooking(model.FacilityId, model.Date);
        if (adminBlock is not null)
        {
            return adminBlock;
        }

        if (!User.IsInRole(AppRoles.Member))
        {
            return Forbid();
        }

        var facility = await _db.Facilities.FirstOrDefaultAsync(f => f.Id == model.FacilityId && f.IsActive);
        if (facility is null)
        {
            return NotFound();
        }

        var user = await _userManager.GetUserAsync(User);
        if (user is null)
        {
            return Challenge();
        }

        if (!TimeSpan.TryParse(model.SlotStart, out var startTs) || !TimeSpan.TryParse(model.SlotEnd, out var endTs))
        {
            ModelState.AddModelError(string.Empty, "Please select a valid time slot.");
            return await Create(model.FacilityId, model.Date, model.SlotStart, model.SlotEnd);
        }

        if (!ModelState.IsValid)
        {
            return await Create(model.FacilityId, model.Date, model.SlotStart, model.SlotEnd);
        }

        var startLocal = model.Date.Date.Add(startTs);
        var endLocal = model.Date.Date.Add(endTs);

        var notes = model.Notes?.Trim();
        var selectedEquipmentIds = model.SelectedEquipmentIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();

        var (ok, error, booking, emailWarning) = await _bookingService.CreateBookingAsync(
            user.Id,
            model.FacilityId,
            startLocal,
            endLocal,
            notes,
            model.IsRecurring,
            selectedEquipmentIds,
            model.UnitNumber);

        if (!ok || booking is null)
        {
            TempData["Error"] = error ?? "Unable to create booking.";
            return RedirectToAction(nameof(Create), new { facilityId = model.FacilityId, date = model.Date.ToString("yyyy-MM-dd"), start = model.SlotStart, end = model.SlotEnd });
        }

        if (booking.Status == BookingStatus.Confirmed)
        {
            TempData["Success"] = "Booking confirmed. A confirmation email has been sent to your account email.";
        }
        else if (facility.BookingMode == BookingMode.ApprovalRequired)
        {
            TempData["Success"] = "Booking submitted and awaiting staff approval.";
        }
        else
        {
            TempData["Success"] = "Booking held. Please complete payment to confirm — you will receive a confirmation email after payment.";
        }

        if (!string.IsNullOrWhiteSpace(emailWarning))
        {
            TempData["Warning"] = emailWarning;
        }

        var invoice = await _db.Invoices.FirstOrDefaultAsync(i => i.BookingId == booking.Id);
        if (invoice is not null && invoice.Status == InvoiceStatus.Unpaid)
        {
            return RedirectToAction("Pay", "Payments", new { id = invoice.Id });
        }

        return RedirectToAction("Details", new { id = booking.Id });
    }

    public async Task<IActionResult> Details(string id, string? returnUrl = null)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user is null)
        {
            return Challenge();
        }

        var booking = await _db.Bookings
            .Include(b => b.Facility)
            .Include(b => b.Invoice)!.ThenInclude(i => i!.Refunds)
            .Include(b => b.EquipmentRentals).ThenInclude(r => r.InventoryItem)
            .FirstOrDefaultAsync(b => b.Id == id);

        if (booking is null)
        {
            return NotFound();
        }

        var isStaff = User.IsInRole(AppRoles.Staff) || User.IsInRole(AppRoles.Administrator);
        if (!isStaff && booking.MemberId != user.Id)
        {
            return Forbid();
        }

        // Safety net: cancelled bookings must not leave linked rentals Active.
        if (booking.Status == BookingStatus.Cancelled &&
            booking.EquipmentRentals.Any(r => r.Status == EquipmentRentalStatus.Active))
        {
            await _bookingService.CancelLinkedEquipmentRentalsAsync([booking.Id]);
            await _db.SaveChangesAsync();
            await _db.Entry(booking).Collection(b => b.EquipmentRentals).Query()
                .Include(r => r.InventoryItem)
                .LoadAsync();
        }

        ViewBag.CancelConfirmMessage = await BuildCancelConfirmMessageAsync(booking, byClubhouse: isStaff);
        SetBookingDetailsBackNavigation(returnUrl);
        return View(booking);
    }

    /// <summary>
    /// Local returnUrl only (Url.IsLocalUrl). Members always go to the member dashboard.
    /// Admin/Staff use returnUrl when safe, else role dashboards.
    /// </summary>
    private void SetBookingDetailsBackNavigation(string? returnUrl)
    {
        if (User.IsInRole(AppRoles.Administrator))
        {
            var adminDashboard = Url.Action("Index", "Home") ?? "/";
            ApplyBackNavigation(returnUrl, adminDashboard);
            return;
        }

        if (User.IsInRole(AppRoles.Staff))
        {
            var staffDashboard = Url.Action("Index", "Home") ?? "/";
            ApplyBackNavigation(returnUrl, staffDashboard);
            return;
        }

        ViewBag.BackUrl = Url.Action("Dashboard", "Member") ?? "/Member/Dashboard";
        ViewBag.BackLabel = "Back to dashboard";
    }

    private void ApplyBackNavigation(string? returnUrl, string dashboardUrl)
    {
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            ViewBag.BackUrl = returnUrl;
            ViewBag.BackLabel = IsDashboardReturnUrl(returnUrl, dashboardUrl)
                ? "Back to dashboard"
                : "Back";
            return;
        }

        ViewBag.BackUrl = dashboardUrl;
        ViewBag.BackLabel = "Back to dashboard";
    }

    private static bool IsDashboardReturnUrl(string returnUrl, string dashboardUrl)
    {
        static string Normalize(string url)
        {
            var path = url.Split('?', '#')[0].TrimEnd('/');
            if (string.IsNullOrEmpty(path)
                || path.Equals("/Home", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/Home/Index", StringComparison.OrdinalIgnoreCase))
            {
                return "/";
            }

            if (path.Equals("/Member/Dashboard", StringComparison.OrdinalIgnoreCase))
            {
                return "/Member/Dashboard";
            }

            return path;
        }

        // Query/hash (e.g. /Admin?tab=bookings) means a specific page, not the role dashboard.
        return string.Equals(Normalize(returnUrl), Normalize(dashboardUrl), StringComparison.OrdinalIgnoreCase);
    }

    [Authorize(Roles = AppRoles.Member)]
    [HttpGet]
    public async Task<IActionResult> Edit(string id)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user is null)
        {
            return Challenge();
        }

        var booking = await _db.Bookings
            .Include(b => b.Facility)!.ThenInclude(f => f!.InventoryItems)
            .FirstOrDefaultAsync(b => b.Id == id);

        if (booking is null)
        {
            return NotFound();
        }

        if (booking.MemberId != user.Id)
        {
            return Forbid();
        }

        if (booking.Status is BookingStatus.Cancelled or BookingStatus.Completed or BookingStatus.NoShow)
        {
            TempData["Error"] = "This booking can no longer be updated.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var subscription = await _bookingService.GetActiveSubscriptionAsync(user.Id);
        if (subscription?.MembershipPlan is null)
        {
            TempData["Error"] = "An active membership is required to update bookings.";
            return RedirectToAction("Plans", "Membership");
        }

        var day = booking.StartUtc.ToLocalTime().Date;
        var dayStart = DateTime.SpecifyKind(day, DateTimeKind.Local).ToUniversalTime();
        var dayEnd = dayStart.AddDays(1);
        var bookings = await _db.Bookings
            .Where(b => b.FacilityId == booking.FacilityId && b.Id != booking.Id && b.StartUtc < dayEnd && b.EndUtc > dayStart)
            .ToListAsync();
        var blockOuts = await _db.FacilityBlockOuts
            .Where(b => b.FacilityId == booking.FacilityId && b.StartUtc < dayEnd && b.EndUtc > dayStart)
            .ToListAsync();
        var slots = _bookingService.GetDaySlots(booking.Facility!, day, bookings, blockOuts);

        var bookingStart = booking.StartUtc.ToLocalTime().ToString("HH:mm");
        var model = new BookingCreateViewModel
        {
            FacilityId = booking.FacilityId,
            FacilityName = booking.Facility?.Name ?? string.Empty,
            FacilityImageUrl = booking.Facility?.ImageUrl,
            BookingMode = booking.Facility?.BookingMode ?? BookingMode.InstantConfirmation,
            HourlyRate = booking.Facility?.HourlyRate ?? 0,
            FacilityCapacity = Math.Max(1, booking.Facility?.Capacity ?? 1),
            UnitLabel = booking.Facility?.UnitLabel,
            RequiresUnitSelection = booking.Facility?.RequiresUnitSelection ?? false,
            MemberDisplayName = user.FullName,
            MembershipPlanName = subscription.MembershipPlan.Name,
            DiscountPercent = subscription.MembershipPlan.DiscountPercent,
            Date = day,
            SlotStart = bookingStart,
            SlotEnd = booking.EndUtc.ToLocalTime().ToString("HH:mm"),
            UnitNumber = booking.UnitNumber,
            Notes = booking.Notes,
            AvailableSlots = slots.Select(s =>
            {
                var startKey = s.Start.ToString("HH:mm");
                var isCurrent = startKey == bookingStart;
                var taken = s.TakenUnitNumbers.ToList();
                if (isCurrent && booking.UnitNumber is int ownUnit)
                {
                    taken = taken.Where(n => n != ownUnit).ToList();
                }

                return new SlotOption
                {
                    Start = startKey,
                    End = s.End.ToString("HH:mm"),
                    Available = s.Available || isCurrent,
                    State = s.State,
                    Capacity = s.Capacity,
                    RemainingPlaces = isCurrent ? s.RemainingPlaces + 1 : s.RemainingPlaces,
                    TakenUnitNumbers = taken
                };
            }).ToList()
        };

        ViewBag.BookingId = booking.Id;
        return View(model);
    }

    [Authorize(Roles = AppRoles.Member)]
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(string id, BookingCreateViewModel model)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user is null)
        {
            return Challenge();
        }

        if (!TimeSpan.TryParse(model.SlotStart, out var startTs) || !TimeSpan.TryParse(model.SlotEnd, out var endTs))
        {
            TempData["Error"] = "Please select a valid time slot.";
            return RedirectToAction(nameof(Edit), new { id });
        }

        var startLocal = model.Date.Date.Add(startTs);
        var endLocal = model.Date.Date.Add(endTs);
        var notes = model.Notes?.Trim();

        var (ok, error) = await _bookingService.UpdateBookingAsync(
            id,
            user.Id,
            startLocal,
            endLocal,
            notes,
            model.UnitNumber);

        TempData[ok ? "Success" : "Error"] = ok ? "Booking updated." : error;
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(string id, string? reason)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user is null)
        {
            return Challenge();
        }

        var byClubhouse = User.IsInRole(AppRoles.Staff) || User.IsInRole(AppRoles.Administrator);
        var result = await _paymentService.RequestRefundAsync(
            id,
            user.Id,
            reason ?? "Member cancellation",
            byClubhouse);

        if (!result.Ok)
        {
            TempData["Error"] = result.Error;
        }
        else
        {
            TempData["Success"] = BuildCancelSuccessMessage(result);
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    [Authorize(Roles = AppRoles.Administrator)]
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(string id)
    {
        var booking = await _db.Bookings
            .Include(b => b.Facility)
            .Include(b => b.Invoice)
            .Include(b => b.EquipmentRentals)
            .FirstOrDefaultAsync(b => b.Id == id);
        if (booking is null)
        {
            return NotFound();
        }

        if (booking.Status != BookingStatus.Cancelled)
        {
            TempData["Error"] = "Only cancelled bookings can be hard-deleted.";
            return RedirectToAction(nameof(Details), new { id });
        }

        foreach (var rental in booking.EquipmentRentals)
        {
            rental.BookingId = null;
        }

        if (booking.Invoice is not null)
        {
            booking.Invoice.BookingId = null;
        }

        _db.Bookings.Remove(booking);
        _db.AuditLogs.Add(StaffActivityActions.Entry(
            StaffActivityActionType.BookingDeleted,
            User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,
            $"Booking:{booking.Id}",
            $"Cancelled booking {booking.Facility?.Name} {booking.StartUtc:u} - {booking.EndUtc:u} deleted"));
        await _db.SaveChangesAsync();
        TempData["Success"] = $"Cancelled booking #{id} deleted.";
        return RedirectToAction("Index", "Admin", new { tab = "bookings" });
    }

    [Authorize]
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> JoinWaitingList(string facilityId, DateTime date, string start, string end)
    {
        var adminBlock = RejectAdministratorBooking(facilityId, date);
        if (adminBlock is not null)
        {
            return adminBlock;
        }

        if (!User.IsInRole(AppRoles.Member))
        {
            return Forbid();
        }

        var user = await _userManager.GetUserAsync(User);
        if (user is null)
        {
            return Challenge();
        }

        if (!TimeSpan.TryParse(start, out var startTs) || !TimeSpan.TryParse(end, out var endTs))
        {
            TempData["Error"] = "Invalid slot.";
            return RedirectToAction("Details", "Facilities", new { id = facilityId, date = date.ToString("yyyy-MM-dd") });
        }

        var startLocal = date.Date.Add(startTs);
        var endLocal = date.Date.Add(endTs);

        _db.WaitingListEntries.Add(new WaitingListEntry
        {
            MemberId = user.Id,
            FacilityId = facilityId,
            DesiredStartUtc = DateTime.SpecifyKind(startLocal, DateTimeKind.Local).ToUniversalTime(),
            DesiredEndUtc = DateTime.SpecifyKind(endLocal, DateTimeKind.Local).ToUniversalTime()
        });
        await _db.SaveChangesAsync();
        TempData["Success"] = "You have been added to the waiting list for this slot.";
        return RedirectToAction("Details", "Facilities", new { id = facilityId, date = date.ToString("yyyy-MM-dd") });
    }

    /// <summary>
    /// Administrators may browse facilities but must not create bookings or join waitlists.
    /// Friendlier than AccessDenied: flash + redirect back to the facility details page.
    /// Staff without Member role continue to hit Forbid() from the caller.
    /// </summary>
    private IActionResult? RejectAdministratorBooking(string? facilityId, DateTime? date)
    {
        if (!User.IsInRole(AppRoles.Administrator))
        {
            return null;
        }

        TempData["Error"] = "Administrators can view facilities but cannot make bookings.";
        if (string.IsNullOrWhiteSpace(facilityId))
        {
            return RedirectToAction("Index", "Facilities");
        }

        return RedirectToAction("Details", "Facilities", new
        {
            id = facilityId,
            date = (date ?? DateTime.Today).ToString("yyyy-MM-dd")
        });
    }

    private static string BuildCancelSuccessMessage(CancelBookingResult result)
    {
        if (result.InvoiceWasPaid && result.RefundAmount > 0)
        {
            return result.RefundStatus is RefundStatus.Pending
                ? $"Booking cancelled. Refund of MYR {result.RefundAmount:N2} is pending admin approval."
                : $"Booking cancelled. Refund of MYR {result.RefundAmount:N2} is queued for admin approval.";
        }

        if (result.InvoiceWasPaid && result.NoRefundWithinHours is int hours)
        {
            return $"Booking cancelled. No refund applies (booking starts in less than {hours} hours).";
        }

        return "Booking cancelled.";
    }

    private async Task<string> BuildCancelConfirmMessageAsync(Booking booking, bool byClubhouse)
    {
        var baseText = $"Cancel booking {booking.Id}? This cannot be undone.";

        if (booking.Invoice is null ||
            booking.Invoice.Status is InvoiceStatus.Unpaid or InvoiceStatus.Overdue or InvoiceStatus.Cancelled)
        {
            return $"{baseText} No payment was made, so no refund is due.";
        }

        if (booking.Invoice.Status != InvoiceStatus.Paid)
        {
            return $"{baseText} Paid bookings may generate a refund per club policy.";
        }

        var settings = await _db.SystemSettings.ToListAsync();
        var policy = RefundPolicy.FromSettings(settings);
        var amount = _paymentService.CalculateRefundAmount(booking, settings, byClubhouse);
        if (amount > 0)
        {
            return byClubhouse
                ? $"{baseText} A refund of MYR {amount:N2} will be queued for admin approval."
                : $"{baseText} A refund of MYR {amount:N2} will be requested (pending admin approval).";
        }

        return $"{baseText} No refund applies (booking starts in less than {policy.LowHours} hours).";
    }

}
