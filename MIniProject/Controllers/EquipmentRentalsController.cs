using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using MIniProject.Data;
using MIniProject.Models;
using MIniProject.Services;
using MIniProject.ViewModels;

namespace MIniProject.Controllers;

[Authorize]
public class EquipmentRentalsController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly BookingService _bookingService;
    private readonly UserManager<ApplicationUser> _userManager;

    public EquipmentRentalsController(
        ApplicationDbContext db,
        BookingService bookingService,
        UserManager<ApplicationUser> userManager)
    {
        _db = db;
        _bookingService = bookingService;
        _userManager = userManager;
    }

    public async Task<IActionResult> Index()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user is null)
        {
            return Challenge();
        }

        var isStaff = User.IsInRole(AppRoles.Staff) || User.IsInRole(AppRoles.Administrator);
        var query = _db.EquipmentRentals
            .Include(r => r.InventoryItem)!.ThenInclude(i => i!.Facility)
            .Include(r => r.Member)
            .Include(r => r.Booking)!.ThenInclude(b => b!.Invoice)
            .AsQueryable();

        if (!isStaff)
        {
            query = query.Where(r => r.MemberId == user.Id);
        }

        if (User.IsInRole(AppRoles.Member))
        {
            ViewBag.CanCreateRental = await HasLinkableBookingAsync(user.Id);
        }

        var rentals = await query.OrderByDescending(r => r.CreatedAt).Take(100).ToListAsync();
        await SyncRentalStatusesAsync(rentals);
        if (isStaff)
        {
            ViewBag.PickupBlockedUnpaidIds = await GetPickupBlockedUnpaidIdsAsync(rentals);
        }

        return View(rentals);
    }

    public async Task<IActionResult> Details(string id)
    {
        var rental = await LoadRentalAsync(id);
        if (rental is null)
        {
            return NotFound();
        }

        if (!await CanAccessAsync(rental))
        {
            return Forbid();
        }

        await SyncRentalStatusesAsync([rental]);
        ViewBag.UnpaidInvoiceId = await FindUnpaidEquipmentInvoiceIdAsync(rental);
        ViewBag.PickupBlockedUnpaid = await IsPickupBlockedForUnpaidAsync(rental);
        return View(rental);
    }

    [Authorize(Roles = AppRoles.Member)]
    [HttpGet]
    public async Task<IActionResult> Create()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user is null)
        {
            return Challenge();
        }

        var sub = await _bookingService.GetActiveSubscriptionAsync(user.Id);
        if (sub is null)
        {
            TempData["Error"] = "An active membership is required to rent equipment.";
            return RedirectToAction("Plans", "Membership");
        }

        if (!await HasLinkableBookingAsync(user.Id))
        {
            TempData["Error"] = NoEligibleBookingMessage;
            return RedirectToAction(nameof(Index));
        }

        return View(await BuildFormAsync(
            user.Id,
            new EquipmentRentalFormViewModel
            {
                Lines = [new EquipmentRentalLineViewModel()]
            },
            requireBookingLink: true));
    }

    [Authorize(Roles = AppRoles.Member)]
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(EquipmentRentalFormViewModel model)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user is null)
        {
            return Challenge();
        }

        var sub = await _bookingService.GetActiveSubscriptionAsync(user.Id);
        if (sub is null)
        {
            TempData["Error"] = "An active membership is required to rent equipment.";
            return RedirectToAction("Plans", "Membership");
        }

        // Create uses Lines; ignore single-item edit fields that are not posted.
        ModelState.Remove(nameof(model.InventoryItemId));
        ModelState.Remove(nameof(model.Quantity));

        // Members may only create rentals linked to an eligible future/current booking.
        var linkableBookings = await LoadLinkableBookingsAsync(user.Id);
        if (linkableBookings.Count == 0)
        {
            TempData["Error"] = NoEligibleBookingMessage;
            return RedirectToAction(nameof(Index));
        }

        // When the member has exactly one linkable booking, always bind it (chooser is hidden).
        if (linkableBookings.Count == 1)
        {
            model.BookingId = linkableBookings[0].Id;
        }

        model.Lines ??= [];
        // Drop blank template rows the client may leave after remove.
        model.Lines = model.Lines
            .Where(l => !string.IsNullOrWhiteSpace(l.InventoryItemId) || l.Quantity > 0)
            .ToList();

        if (model.Lines.Count == 0)
        {
            ModelState.AddModelError(nameof(model.Lines), "Add at least one equipment line.");
            model.Lines = [new EquipmentRentalLineViewModel()];
        }

        if (model.BookingId is not string bookingId)
        {
            ModelState.AddModelError(nameof(model.BookingId),
                "Select a facility booking to link. Equipment rentals cannot be created without a booking.");
            return View(await BuildFormAsync(user.Id, model, requireBookingLink: true));
        }

        var linkedBooking = linkableBookings.FirstOrDefault(b => b.Id == bookingId);
        if (linkedBooking is null)
        {
            ModelState.AddModelError(nameof(model.BookingId),
                "Linked booking was not found or is no longer eligible. Choose a current facility booking.");
            return View(await BuildFormAsync(user.Id, model, requireBookingLink: true));
        }

        // Rental window is locked to the linked booking schedule.
        ApplyBookingSchedule(model, linkedBooking);

        if (!TryParseWindow(model, out var startUtc, out var dueUtc, out var windowError))
        {
            ModelState.AddModelError(string.Empty, windowError!);
        }

        if (!ModelState.IsValid)
        {
            return View(await BuildFormAsync(user.Id, model, requireBookingLink: true));
        }

        var requestedIds = model.Lines.Select(l => l.InventoryItemId).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
        var items = await _db.InventoryItems
            .Include(i => i.Facility)
            .Where(i => requestedIds.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id);

        // Track remaining stock so duplicate lines for the same item share one pool.
        var remainingStock = items.ToDictionary(kv => kv.Key, kv => kv.Value.Quantity);

        for (var i = 0; i < model.Lines.Count; i++)
        {
            var line = model.Lines[i];
            var prefix = $"{nameof(model.Lines)}[{i}]";

            if (string.IsNullOrWhiteSpace(line.InventoryItemId))
            {
                ModelState.AddModelError($"{prefix}.{nameof(line.InventoryItemId)}", "Select equipment.");
                continue;
            }

            if (line.Quantity < 1 || line.Quantity > 50)
            {
                ModelState.AddModelError($"{prefix}.{nameof(line.Quantity)}", "Quantity must be between 1 and 50.");
                continue;
            }

            if (!items.TryGetValue(line.InventoryItemId, out var item) ||
                item.Condition == InventoryCondition.Retired)
            {
                ModelState.AddModelError($"{prefix}.{nameof(line.InventoryItemId)}",
                    "Selected equipment is not available.");
                continue;
            }

            if (item.FacilityId != linkedBooking.FacilityId)
            {
                ModelState.AddModelError($"{prefix}.{nameof(line.InventoryItemId)}",
                    $"Equipment must belong to {linkedBooking.Facility?.Name ?? "the linked booking's facility"}.");
                continue;
            }

            var available = remainingStock[item.Id];
            if (line.Quantity > available)
            {
                // Inventory.Quantity already reflects other active/reserved rentals.
                ModelState.AddModelError($"{prefix}.{nameof(line.Quantity)}",
                    InsufficientStockMessage(item.Name, available, line.Quantity));
                continue;
            }

            remainingStock[item.Id] = available - line.Quantity;
        }

        if (!ModelState.IsValid)
        {
            return View(await BuildFormAsync(user.Id, model, requireBookingLink: true));
        }

        var createdNames = new List<string>();
        decimal totalFee = 0m;
        var guidance = BuildEquipmentGuidance(
            linkedBooking.Facility?.Name ?? "facility",
            (linkedBooking.Facility?.InventoryItems ?? [])
                .Where(i => i.Condition != InventoryCondition.Retired)
                .Select(i => i.Name));

        foreach (var line in model.Lines)
        {
            var item = items[line.InventoryItemId];
            var fee = EquipmentPricing.CalculateFee(line.Quantity, startUtc, dueUtc);
            totalFee += fee;
            item.Quantity -= line.Quantity;

            _db.EquipmentRentals.Add(new EquipmentRental
            {
                MemberId = user.Id,
                InventoryItemId = item.Id,
                BookingId = linkedBooking.Id,
                Quantity = line.Quantity,
                StartUtc = startUtc,
                DueUtc = dueUtc,
                Status = EquipmentRentalStatus.Active,
                Fee = fee,
                Notes = guidance
            });
            createdNames.Add($"{item.Name} × {line.Quantity}");
        }

        // Equipment is always full price (EquipmentPricing); require invoice/pay like the booking wizard.
        var payableInvoiceId = await ApplyEquipmentFeeAndEnsurePayableInvoiceAsync(
            linkedBooking.Id,
            user.Id,
            totalFee,
            createdNames);

        await _db.SaveChangesAsync();

        TempData["Success"] = createdNames.Count == 1
            ? $"Rental created for {createdNames[0]} (MYR {totalFee:N2})."
            : $"Created {createdNames.Count} rentals: {string.Join(", ", createdNames)} (MYR {totalFee:N2}).";

        if (payableInvoiceId is string invoiceId)
        {
            TempData["Success"] += " Complete payment to confirm the equipment charge.";
            return RedirectToAction("Pay", "Payments", new { id = invoiceId });
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(string id)
    {
        var rental = await LoadRentalAsync(id);
        if (rental is null)
        {
            return NotFound();
        }

        if (!await CanAccessAsync(rental))
        {
            return Forbid();
        }

        await SyncRentalStatusesAsync([rental]);

        if (rental.Status is EquipmentRentalStatus.Returned
            or EquipmentRentalStatus.Cancelled
            or EquipmentRentalStatus.Inactive)
        {
            TempData["Error"] = "Returned or inactive rentals cannot be edited.";
            return RedirectToAction(nameof(Details), new { id });
        }

        if (await IsLinkedBookingCancelledAsync(rental))
        {
            await ForceCancelRentalAsync(rental);
            TempData["Error"] = "This rental is linked to a cancelled booking and is now inactive.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var model = new EquipmentRentalFormViewModel
        {
            Id = rental.Id,
            InventoryItemId = rental.InventoryItemId,
            Quantity = rental.Quantity,
            StockBaselineQuantity = rental.Quantity,
            BookingId = rental.BookingId,
            Notes = rental.Notes,
            Status = rental.Status
        };
        ApplyExistingRentalSchedule(model, rental);

        return View(await BuildEditFormAsync(rental.MemberId, model));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(EquipmentRentalFormViewModel model)
    {
        var rental = await _db.EquipmentRentals
            .Include(r => r.InventoryItem)
            .FirstOrDefaultAsync(r => r.Id == model.Id);
        if (rental is null)
        {
            return NotFound();
        }

        if (!await CanAccessAsync(rental))
        {
            return Forbid();
        }

        await SyncRentalStatusesAsync([rental]);

        if (rental.Status is EquipmentRentalStatus.Returned
            or EquipmentRentalStatus.Cancelled
            or EquipmentRentalStatus.Inactive)
        {
            TempData["Error"] = "Returned or inactive rentals cannot be edited.";
            return RedirectToAction(nameof(Details), new { id = rental.Id });
        }

        if (await IsLinkedBookingCancelledAsync(rental))
        {
            await ForceCancelRentalAsync(rental);
            TempData["Error"] = "This rental is linked to a cancelled booking and is now inactive.";
            return RedirectToAction(nameof(Details), new { id = rental.Id });
        }

        // Schedule is owned by the linked booking (Update Booking). Never trust posted date/time.
        ModelState.Remove(nameof(model.StartDate));
        ModelState.Remove(nameof(model.StartTime));
        ModelState.Remove(nameof(model.DueDate));
        ModelState.Remove(nameof(model.DueTime));
        ApplyExistingRentalSchedule(model, rental);
        model.StockBaselineQuantity = rental.Quantity;

        if (string.IsNullOrWhiteSpace(model.InventoryItemId))
        {
            ModelState.AddModelError(nameof(model.InventoryItemId), "Select equipment.");
        }

        if (!TryParseWindow(model, out var startUtc, out var dueUtc, out var windowError))
        {
            ModelState.AddModelError(string.Empty, windowError!);
        }

        if (!ModelState.IsValid)
        {
            return View(await BuildEditFormAsync(rental.MemberId, model));
        }

        // Restore previous stock, then apply new quantity against current item
        // (stock is reserved while Active / held while Rented or NotReturned).
        // Invalid/Inactive/Cancelled already restored stock when they transitioned.
        if (rental.InventoryItem is not null &&
            rental.Status is EquipmentRentalStatus.Active
                or EquipmentRentalStatus.Rented
                or EquipmentRentalStatus.NotReturned)
        {
            rental.InventoryItem.Quantity += rental.Quantity;
        }

        var item = await _db.InventoryItems.FirstOrDefaultAsync(i => i.Id == model.InventoryItemId);
        if (item is null || item.Condition == InventoryCondition.Retired)
        {
            ModelState.AddModelError(nameof(model.InventoryItemId), "Selected equipment is not available.");
            return View(await BuildEditFormAsync(rental.MemberId, model));
        }

        // After restoring this rental's reservation, remaining stock must cover the new qty.
        if (model.Quantity > item.Quantity)
        {
            var message = InsufficientStockMessage(item.Name, item.Quantity, model.Quantity);
            ModelState.AddModelError(nameof(model.Quantity), message);
            // Put reserved stock back for a consistent redisplay of available qty.
            if (rental.InventoryItem is not null &&
                rental.InventoryItemId == item.Id &&
                rental.Status is EquipmentRentalStatus.Active
                    or EquipmentRentalStatus.Rented
                    or EquipmentRentalStatus.NotReturned)
            {
                rental.InventoryItem.Quantity -= rental.Quantity;
            }

            return View(await BuildEditFormAsync(rental.MemberId, model));
        }

        // Cannot reactivate or keep Active when linking to a cancelled booking.
        if (!string.IsNullOrWhiteSpace(model.BookingId))
        {
            var linked = await _db.Bookings.AsNoTracking()
                .FirstOrDefaultAsync(b => b.Id == model.BookingId && b.MemberId == rental.MemberId);
            if (linked is null)
            {
                ModelState.AddModelError(nameof(model.BookingId), "Linked booking was not found.");
                return View(await BuildEditFormAsync(rental.MemberId, model));
            }

            if (linked.Status == BookingStatus.Cancelled)
            {
                ModelState.AddModelError(nameof(model.BookingId), "Cannot link a rental to a cancelled booking.");
                return View(await BuildEditFormAsync(rental.MemberId, model));
            }
        }

        item.Quantity -= model.Quantity;
        var previousFee = rental.Fee;
        var previousBookingId = rental.BookingId;
        rental.InventoryItemId = item.Id;
        rental.Quantity = model.Quantity;
        // Keep original rental schedule (ignore any posted/tampered date-time values).
        rental.StartUtc = startUtc;
        rental.DueUtc = dueUtc;
        rental.BookingId = model.BookingId;
        rental.Notes = model.Notes;
        rental.Fee = EquipmentPricing.CalculateFee(model.Quantity, startUtc, dueUtc);

        if (!string.IsNullOrWhiteSpace(previousBookingId) && previousBookingId != model.BookingId)
        {
            await ApplyEquipmentFeeToBookingAsync(previousBookingId, -previousFee);
        }
        else if (!string.IsNullOrWhiteSpace(previousBookingId))
        {
            await ApplyEquipmentFeeToBookingAsync(previousBookingId, rental.Fee - previousFee);
        }

        if (!string.IsNullOrWhiteSpace(model.BookingId) && model.BookingId != previousBookingId)
        {
            await ApplyEquipmentFeeToBookingAsync(model.BookingId, rental.Fee);
        }
        if (User.IsInRole(AppRoles.Staff) || User.IsInRole(AppRoles.Administrator))
        {
            // Staff cannot mark Cancelled-booking rentals Active/Rented via status override.
            if ((model.Status is EquipmentRentalStatus.Active or EquipmentRentalStatus.Rented) &&
                await IsLinkedBookingCancelledAsync(rental))
            {
                ModelState.AddModelError(nameof(model.Status), "Rentals linked to cancelled bookings cannot be active or rented.");
                return View(await BuildEditFormAsync(rental.MemberId, model));
            }

            // Confirming pickup via status override requires payment, same as MarkPickedUp.
            if (model.Status == EquipmentRentalStatus.Rented &&
                rental.Status != EquipmentRentalStatus.Rented &&
                await IsPickupBlockedForUnpaidAsync(rental))
            {
                ModelState.AddModelError(nameof(model.Status), PickupBlockedUnpaidMessage);
                return View(await BuildEditFormAsync(rental.MemberId, model));
            }

            if (model.Status == EquipmentRentalStatus.Rented && rental.PickedUpAt is null)
            {
                var actor = await _userManager.GetUserAsync(User);
                rental.PickedUpAt = DateTime.UtcNow;
                rental.PickedUpByUserId = actor?.Id;
                rental.PickedUpByName = actor?.FullName;
            }

            var statusBeforeEdit = rental.Status;
            var returnedNow = model.Status == EquipmentRentalStatus.Returned && rental.ReturnedAt is null;
            if (returnedNow)
            {
                rental.ReturnedAt = DateTime.UtcNow;
            }

            var pickedUpNow = model.Status == EquipmentRentalStatus.Rented && statusBeforeEdit != EquipmentRentalStatus.Rented;
            rental.Status = model.Status;

            // Pickup is audited from the rental's own pickup record; everything else gets an audit row here.
            if (!pickedUpNow)
            {
                var edited = $"{item.Name} × {model.Quantity}" +
                             (statusBeforeEdit != model.Status ? $" · status {statusBeforeEdit} → {model.Status}" : string.Empty);
                _db.AuditLogs.Add(StaffActivityActions.Entry(
                    returnedNow ? StaffActivityActionType.EquipmentReturned : StaffActivityActionType.EquipmentRentalEdited,
                    User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,
                    $"EquipmentRental:{rental.Id}",
                    edited));
            }
        }

        await _db.SaveChangesAsync();
        TempData["Success"] = "Rental updated.";
        return RedirectToAction(nameof(Details), new { id = rental.Id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(string id)
    {
        var rental = await _db.EquipmentRentals
            .Include(r => r.InventoryItem)
            .Include(r => r.Booking)!.ThenInclude(b => b!.Invoice)
            .FirstOrDefaultAsync(r => r.Id == id);
        if (rental is null)
        {
            return NotFound();
        }

        if (!await CanAccessAsync(rental))
        {
            return Forbid();
        }

        await SyncRentalStatusesAsync([rental]);

        if (!EquipmentRentalLifecycle.CanCancel(rental.Status))
        {
            TempData["Error"] = "Only awaiting-pickup rentals can be cancelled. Once equipment is taken, cancel is unavailable.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var fee = rental.Fee;
        var bookingId = rental.BookingId;
        var memberId = rental.MemberId;

        rental.Status = EquipmentRentalStatus.Cancelled;
        EquipmentRentalLifecycle.RestoreStock(rental);
        LogStaffRentalAction(StaffActivityActionType.EquipmentRentalCancelledByStaff, rental,
            fee > 0 ? $"MYR {fee:N2} removed from unpaid charges" : null);

        if (bookingId is string bid && fee > 0)
        {
            await ReverseEquipmentFeeAsync(bid, memberId, fee, rental.Id);
        }

        await _db.SaveChangesAsync();
        TempData["Success"] = "Equipment rental cancelled. Stock restored" +
                              (fee > 0 ? $" and MYR {fee:N2} removed from unpaid charges." : ".");
        return RedirectToAction(nameof(Details), new { id });
    }

    [Authorize(Roles = AppRoles.Staff + "," + AppRoles.Administrator)]
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkPickedUp(string id)
    {
        var rental = await _db.EquipmentRentals
            .Include(r => r.InventoryItem)
            .Include(r => r.Booking)!.ThenInclude(b => b!.Invoice)
            .FirstOrDefaultAsync(r => r.Id == id);
        if (rental is null)
        {
            return NotFound();
        }

        await SyncRentalStatusesAsync([rental]);

        if (await IsLinkedBookingCancelledAsync(rental))
        {
            await ForceCancelRentalAsync(rental);
            TempData["Error"] = "This rental is linked to a cancelled booking and is now inactive.";
            return RedirectToAction(nameof(Details), new { id });
        }

        if (!EquipmentRentalLifecycle.CanMarkPickedUp(rental.Status))
        {
            TempData["Error"] = "Only awaiting-pickup rentals can be marked as taken.";
            return RedirectToAction(nameof(Details), new { id });
        }

        if (await IsPickupBlockedForUnpaidAsync(rental))
        {
            TempData["Error"] = PickupBlockedUnpaidMessage;
            return RedirectToAction(nameof(Details), new { id });
        }

        var actor = await _userManager.GetUserAsync(User);
        if (actor is null)
        {
            return Challenge();
        }

        EquipmentRentalLifecycle.MarkPickedUp(rental, DateTime.UtcNow, actor.Id, actor.FullName);
        await _db.SaveChangesAsync();
        TempData["Success"] = "Equipment marked as taken by the member (Rented).";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Return(string id)
    {
        var rental = await _db.EquipmentRentals
            .Include(r => r.InventoryItem)
            .FirstOrDefaultAsync(r => r.Id == id);
        if (rental is null)
        {
            return NotFound();
        }

        if (!await CanAccessAsync(rental))
        {
            return Forbid();
        }

        await SyncRentalStatusesAsync([rental]);

        if (await IsLinkedBookingCancelledAsync(rental))
        {
            await ForceCancelRentalAsync(rental);
            TempData["Error"] = "This rental is linked to a cancelled booking and is now inactive.";
            return RedirectToAction(nameof(Details), new { id });
        }

        if (!EquipmentRentalLifecycle.CanMarkReturned(rental.Status))
        {
            TempData["Error"] = "Only picked-up equipment (Rented) can be marked as returned. Staff must confirm pickup first.";
            return RedirectToAction(nameof(Details), new { id });
        }

        EquipmentRentalLifecycle.MarkReturned(rental, DateTime.UtcNow);
        LogStaffRentalAction(StaffActivityActionType.EquipmentReturned, rental);
        await _db.SaveChangesAsync();
        TempData["Success"] = "Equipment marked as returned.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(string id)
    {
        var rental = await _db.EquipmentRentals
            .Include(r => r.InventoryItem)
            .FirstOrDefaultAsync(r => r.Id == id);
        if (rental is null)
        {
            return NotFound();
        }

        var isStaff = User.IsInRole(AppRoles.Staff) || User.IsInRole(AppRoles.Administrator);
        if (!isStaff && rental.MemberId != (await _userManager.GetUserAsync(User))?.Id)
        {
            return Forbid();
        }

        await SyncRentalStatusesAsync([rental]);

        // Members may delete only invalid/cancelled/inactive records; staff may also delete returned.
        var deletable = rental.Status is EquipmentRentalStatus.Invalid
                            or EquipmentRentalStatus.Cancelled
                            or EquipmentRentalStatus.Inactive
                        || (isStaff && rental.Status == EquipmentRentalStatus.Returned);
        if (!deletable)
        {
            // Mark not-returned overdue rentals as Invalid then allow cleanup, or block.
            if (rental.Status == EquipmentRentalStatus.NotReturned && isStaff)
            {
                EquipmentRentalLifecycle.RestoreStock(rental);
                rental.Status = EquipmentRentalStatus.Invalid;
                await _db.SaveChangesAsync();
            }

            if (rental.Status is not (EquipmentRentalStatus.Invalid
                    or EquipmentRentalStatus.Cancelled
                    or EquipmentRentalStatus.Inactive)
                && !(isStaff && rental.Status == EquipmentRentalStatus.Returned))
            {
                TempData["Error"] = "Only invalid or inactive rental records can be deleted.";
                return RedirectToAction(nameof(Details), new { id });
            }
        }

        if ((rental.Status is EquipmentRentalStatus.Active
                or EquipmentRentalStatus.Rented
                or EquipmentRentalStatus.NotReturned)
            && rental.InventoryItem is not null)
        {
            EquipmentRentalLifecycle.RestoreStock(rental);
        }

        LogStaffRentalAction(StaffActivityActionType.EquipmentRentalDeleted, rental, $"was {rental.Status}");
        _db.EquipmentRentals.Remove(rental);
        await _db.SaveChangesAsync();
        TempData["Success"] = "Invalid rental record deleted.";
        return RedirectToAction(nameof(Index));
    }

    [Authorize(Roles = AppRoles.Staff + "," + AppRoles.Administrator)]
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkInvalid(string id)
    {
        var rental = await _db.EquipmentRentals
            .Include(r => r.InventoryItem)
            .FirstOrDefaultAsync(r => r.Id == id);
        if (rental is null)
        {
            return NotFound();
        }

        await SyncRentalStatusesAsync([rental]);

        if (rental.Status is EquipmentRentalStatus.Active
            or EquipmentRentalStatus.Rented
            or EquipmentRentalStatus.NotReturned)
        {
            EquipmentRentalLifecycle.RestoreStock(rental);
        }

        var statusBeforeInvalid = rental.Status;
        rental.Status = EquipmentRentalStatus.Invalid;
        LogStaffRentalAction(StaffActivityActionType.EquipmentRentalMarkedInvalid, rental, $"was {statusBeforeInvalid}");
        await _db.SaveChangesAsync();
        TempData["Success"] = "Rental marked as invalid.";
        return RedirectToAction(nameof(Details), new { id });
    }

    private bool IsStaffActor() => User.IsInRole(AppRoles.Staff) || User.IsInRole(AppRoles.Administrator);

    /// <summary>Audit row for a staff / admin action on a rental; members acting on their own rentals are not audited here.</summary>
    private void LogStaffRentalAction(StaffActivityActionType type, EquipmentRental rental, string? extra = null)
    {
        if (!IsStaffActor())
        {
            return;
        }

        var detail = $"{rental.InventoryItem?.Name ?? "equipment"} × {rental.Quantity}";
        _db.AuditLogs.Add(StaffActivityActions.Entry(
            type,
            User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,
            $"EquipmentRental:{rental.Id}",
            string.IsNullOrWhiteSpace(extra) ? detail : $"{detail} · {extra}"));
    }

    private async Task<EquipmentRental?> LoadRentalAsync(string id) =>
        await _db.EquipmentRentals
            .Include(r => r.InventoryItem)!.ThenInclude(i => i!.Facility)
            .Include(r => r.Member)
            .Include(r => r.Booking)!.ThenInclude(b => b!.Invoice)
            .FirstOrDefaultAsync(r => r.Id == id);

    private const string PickupBlockedUnpaidMessage =
        "Cannot confirm pickup — the member has not paid for this equipment rental.";

    /// <summary>
    /// Unpaid invoice covering this rental: linked booking invoice, or standalone EQ invoice.
    /// </summary>
    private async Task<string?> FindUnpaidEquipmentInvoiceIdAsync(EquipmentRental rental)
    {
        if (rental.Status is EquipmentRentalStatus.Cancelled
            or EquipmentRentalStatus.Inactive
            or EquipmentRentalStatus.Invalid
            or EquipmentRentalStatus.Returned)
        {
            return null;
        }

        if (rental.Booking?.Invoice is { } bookingInvoice &&
            bookingInvoice.Status is InvoiceStatus.Unpaid or InvoiceStatus.Overdue)
        {
            return bookingInvoice.Id;
        }

        if (rental.BookingId is not string bookingId)
        {
            return null;
        }

        var marker = $"booking #{bookingId}";
        var standalone = await _db.Invoices
            .AsNoTracking()
            .Where(i =>
                i.UserId == rental.MemberId &&
                i.BookingId == null &&
                (i.Status == InvoiceStatus.Unpaid || i.Status == InvoiceStatus.Overdue) &&
                i.Description.Contains(marker))
            .OrderByDescending(i => i.IssuedAt)
            .Select(i => i.Id)
            .FirstOrDefaultAsync();

        return standalone;
    }

    /// <summary>
    /// Pickup is blocked while equipment charges are unpaid (booking or standalone EQ invoice),
    /// or when a positive fee has no paid invoice covering it yet.
    /// </summary>
    private async Task<bool> IsPickupBlockedForUnpaidAsync(EquipmentRental rental)
    {
        if (await FindUnpaidEquipmentInvoiceIdAsync(rental) is not null)
        {
            return true;
        }

        if (rental.Fee <= 0)
        {
            return false;
        }

        // Positive fee with a paid booking invoice that already covers equipment.
        if (rental.Booking?.Invoice is { Status: InvoiceStatus.Paid })
        {
            return false;
        }

        if (rental.BookingId is not string bookingId)
        {
            // Orphan fee with no booking/invoice path — treat as unpaid.
            return true;
        }

        var marker = $"booking #{bookingId}";
        var hasPaidCoveringInvoice = await _db.Invoices
            .AsNoTracking()
            .AnyAsync(i =>
                i.UserId == rental.MemberId &&
                i.Status == InvoiceStatus.Paid &&
                (i.BookingId == bookingId ||
                 (i.BookingId == null && i.Description.Contains(marker))));

        // Fee > 0 and nothing paid yet (e.g. pending approval, no invoice issued).
        return !hasPaidCoveringInvoice;
    }

    private async Task<HashSet<string>> GetPickupBlockedUnpaidIdsAsync(IEnumerable<EquipmentRental> rentals)
    {
        var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rental in rentals.Where(r => EquipmentRentalLifecycle.CanMarkPickedUp(r.Status)))
        {
            if (await IsPickupBlockedForUnpaidAsync(rental))
            {
                blocked.Add(rental.Id);
            }
        }

        return blocked;
    }

    private async Task<bool> CanAccessAsync(EquipmentRental rental)
    {
        if (User.IsInRole(AppRoles.Staff) || User.IsInRole(AppRoles.Administrator))
        {
            return true;
        }

        var user = await _userManager.GetUserAsync(User);
        return user is not null && rental.MemberId == user.Id;
    }

    private async Task<bool> IsLinkedBookingCancelledAsync(EquipmentRental rental)
    {
        if (rental.BookingId is null)
        {
            return false;
        }

        if (rental.Booking is not null)
        {
            return rental.Booking.Status == BookingStatus.Cancelled;
        }

        return await _db.Bookings.AnyAsync(b =>
            b.Id == rental.BookingId && b.Status == BookingStatus.Cancelled);
    }

    private async Task ForceCancelRentalAsync(EquipmentRental rental)
    {
        // Only release reserved / not-yet-taken stock. Out-on-loan items stay tracked.
        if (rental.Status != EquipmentRentalStatus.Active)
        {
            return;
        }

        if (rental.InventoryItem is null)
        {
            await _db.Entry(rental).Reference(r => r.InventoryItem).LoadAsync();
        }

        rental.Status = EquipmentRentalStatus.Cancelled;
        EquipmentRentalLifecycle.RestoreStock(rental);
        await _db.SaveChangesAsync();
    }

    private async Task SyncRentalStatusesAsync(IEnumerable<EquipmentRental> rentals)
    {
        var now = DateTime.UtcNow;
        var changed = false;
        foreach (var rental in rentals)
        {
            if (EquipmentRentalLifecycle.ApplyTimeBasedTransitions(rental, now))
            {
                changed = true;
            }
        }

        if (changed)
        {
            await _db.SaveChangesAsync();
        }
    }

    private const string NoEligibleBookingMessage =
        "You are not allowed to have any equipment rental.";

    /// <summary>
    /// Eligible linked bookings are non-cancelled / non-completed / non-no-show
    /// slots whose end time has not yet passed (future or currently in progress).
    /// </summary>
    private async Task<bool> HasLinkableBookingAsync(string memberId) =>
        await _db.Bookings.AnyAsync(b =>
            b.MemberId == memberId &&
            b.Status != BookingStatus.Cancelled &&
            b.Status != BookingStatus.Completed &&
            b.Status != BookingStatus.NoShow &&
            b.EndUtc >= DateTime.UtcNow);

    private async Task<List<Booking>> LoadLinkableBookingsAsync(string memberId) =>
        await _db.Bookings
            .Include(b => b.Facility)!.ThenInclude(f => f!.InventoryItems)
            .Where(b => b.MemberId == memberId &&
                        b.Status != BookingStatus.Cancelled &&
                        b.Status != BookingStatus.Completed &&
                        b.Status != BookingStatus.NoShow &&
                        b.EndUtc >= DateTime.UtcNow)
            .OrderBy(b => b.StartUtc)
            .ToListAsync();

    private async Task<EquipmentRentalFormViewModel> BuildFormAsync(
        string memberId,
        EquipmentRentalFormViewModel model,
        bool requireBookingLink = false)
    {
        var inventory = await _db.InventoryItems
            .Include(i => i.Facility)
            .Where(i => i.Condition != InventoryCondition.Retired && i.Facility!.IsActive)
            .OrderBy(i => i.Facility!.Name).ThenBy(i => i.Name)
            .ToListAsync();

        if (requireBookingLink && (model.Lines is null || model.Lines.Count == 0))
        {
            model.Lines = [new EquipmentRentalLineViewModel()];
        }

        model.EquipmentCatalog = inventory.Select(i => new EquipmentCatalogItem
        {
            Id = i.Id,
            FacilityId = i.FacilityId,
            FacilityName = i.Facility!.Name,
            Name = i.Name,
            Quantity = i.Quantity
        }).ToList();

        var bookings = await LoadLinkableBookingsAsync(memberId);

        model.LinkedBookingSchedules = bookings.Select(b =>
        {
            var startLocal = b.StartUtc.ToLocalTime();
            var endLocal = b.EndUtc.ToLocalTime();
            return new LinkedBookingSchedule
            {
                Id = b.Id,
                FacilityId = b.FacilityId,
                FacilityName = b.Facility?.Name ?? string.Empty,
                StartDate = startLocal.ToString("yyyy-MM-dd"),
                StartTime = startLocal.ToString("HH:mm"),
                DueDate = endLocal.ToString("yyyy-MM-dd"),
                DueTime = endLocal.ToString("HH:mm"),
                EquipmentNames = b.Facility?.InventoryItems
                    .Where(i => i.Condition != InventoryCondition.Retired)
                    .OrderBy(i => i.Name)
                    .Select(i => i.Name)
                    .ToList() ?? []
            };
        }).ToList();

        model.LinkableBookingCount = bookings.Count;
        model.RequiresLinkedBooking = requireBookingLink;

        // Sole linkable booking: auto-select and skip the chooser in the view.
        if (bookings.Count == 1)
        {
            var sole = bookings[0];
            model.BookingId = sole.Id;
            model.SoleLinkedBookingLabel =
                $"#{sole.Id} · {sole.Facility!.Name} · {sole.StartUtc.ToLocalTime():dd MMM HH:mm}";
        }
        else
        {
            model.SoleLinkedBookingLabel = null;
        }

        model.BookingOptions = bookings.Select(b => new SelectListItem
        {
            Value = b.Id.ToString(),
            Text = $"#{b.Id} · {b.Facility!.Name} · {b.StartUtc.ToLocalTime():dd MMM HH:mm}",
            Selected = b.Id == model.BookingId
        }).ToList();

        if (!requireBookingLink)
        {
            model.BookingOptions.Insert(0, new SelectListItem
            {
                Value = "",
                Text = "(No linked booking)",
                Selected = model.BookingId is null
            });
        }
        else if (model.BookingId is null && bookings.Count > 1)
        {
            model.BookingOptions.Insert(0, new SelectListItem
            {
                Value = "",
                Text = "Select a booking…",
                Selected = true
            });
        }

        string? facilityFilter = null;
        if (!string.IsNullOrWhiteSpace(model.BookingId))
        {
            var schedule = model.LinkedBookingSchedules.FirstOrDefault(s => s.Id == model.BookingId);
            if (schedule is not null)
            {
                facilityFilter = schedule.FacilityId;
                model.ScheduleLocked = true;
                model.StartDate = DateTime.Parse(schedule.StartDate);
                model.StartTime = schedule.StartTime;
                model.DueDate = DateTime.Parse(schedule.DueDate);
                model.DueTime = schedule.DueTime;
                model.EquipmentGuidance = BuildEquipmentGuidance(schedule.FacilityName, schedule.EquipmentNames);
            }
        }

        if (!model.ScheduleLocked)
        {
            model.EquipmentGuidance = requireBookingLink
                ? "Select a linked booking to lock the rental window and show equipment for that facility."
                : "Select a linked booking to see which equipment you can rent for that facility, or leave unlinked to browse all club inventory.";
        }

        var filtered = facilityFilter is string fid
            ? inventory.Where(i => i.FacilityId == fid)
            : inventory;

        model.EquipmentOptions = filtered.Select(i => new SelectListItem
        {
            Value = i.Id.ToString(),
            Text = facilityFilter is null
                ? $"{i.Facility!.Name} · {i.Name} (qty {i.Quantity})"
                : $"{i.Name} (qty {i.Quantity})",
            Selected = i.Id == model.InventoryItemId
        }).ToList();

        if (facilityFilter is not null && model.EquipmentOptions.Count == 0)
        {
            model.EquipmentOptions.Insert(0, new SelectListItem
            {
                Value = "",
                Text = "(No rentable equipment for this facility)"
            });
        }

        return model;
    }

    /// <summary>
    /// Rolls equipment fees into the linked booking and ensures an unpaid invoice exists
    /// so create-from-Equipment-rentals cannot skip payment. Uses <see cref="EquipmentPricing"/>
    /// (full price; member facility discount never applies).
    /// Returns the invoice id that must be paid now, or null when nothing is payable yet
    /// (e.g. pending approval with no invoice, or zero fee).
    /// </summary>
    private async Task<string?> ApplyEquipmentFeeAndEnsurePayableInvoiceAsync(
        string bookingId,
        string memberId,
        decimal feeDelta,
        IReadOnlyList<string> equipmentNames)
    {
        if (feeDelta == 0)
        {
            return null;
        }

        var booking = await _db.Bookings
            .Include(b => b.Invoice)
            .Include(b => b.Facility)
            .FirstOrDefaultAsync(b => b.Id == bookingId);
        if (booking is null)
        {
            return null;
        }

        if (booking.Status is BookingStatus.Cancelled or BookingStatus.Completed or BookingStatus.NoShow)
        {
            return null;
        }

        booking.Amount = Math.Max(0, Math.Round(booking.Amount + feeDelta, 2));
        var equipmentLabel = equipmentNames.Count == 0
            ? "equipment rental"
            : string.Join(", ", equipmentNames);
        var equipmentDesc = $"Equipment rental for booking #{booking.Id}: {equipmentLabel}";

        if (booking.Invoice is not null &&
            booking.Invoice.Status is InvoiceStatus.Unpaid or InvoiceStatus.Overdue)
        {
            booking.Invoice.Amount = booking.Amount;
            if (!booking.Invoice.Description.Contains("equipment", StringComparison.OrdinalIgnoreCase))
            {
                booking.Invoice.Description = string.IsNullOrWhiteSpace(booking.Invoice.Description)
                    ? equipmentDesc
                    : $"{booking.Invoice.Description} + equipment rental";
            }

            return booking.Invoice.Id;
        }

        // Booking already paid (or refunded state): issue a separate unpaid invoice for the new fee.
        // Booking↔Invoice is 1:1, so this invoice is not linked via BookingId.
        if (booking.Invoice is not null)
        {
            var eqInvoice = new Invoice
            {
                InvoiceNumber = $"EQ-{DateTime.UtcNow:yyyyMMddHHmmss}-{booking.Id}",
                UserId = memberId,
                BookingId = null,
                Amount = Math.Round(feeDelta, 2),
                Status = InvoiceStatus.Unpaid,
                Description = equipmentDesc,
                DueAt = DateTime.UtcNow.AddHours(2),
                IssuedAt = DateTime.UtcNow
            };
            _db.Invoices.Add(eqInvoice);
            await _db.SaveChangesAsync();
            return eqInvoice.Id;
        }

        // No invoice yet (e.g. approval-required still Pending): keep Amount updated;
        // ApproveBookingAsync will invoice the full booking.Amount including equipment.
        if (booking.Status == BookingStatus.Pending)
        {
            return null;
        }

        // Awaiting payment / confirmed without invoice — create the booking invoice now.
        var invoice = new Invoice
        {
            InvoiceNumber = $"INV-{DateTime.UtcNow:yyyyMMdd}-{booking.Id}",
            UserId = memberId,
            BookingId = booking.Id,
            Amount = booking.Amount,
            Status = booking.Amount == 0 ? InvoiceStatus.Paid : InvoiceStatus.Unpaid,
            Description = string.IsNullOrWhiteSpace(booking.Facility?.Name)
                ? equipmentDesc
                : $"Booking for {booking.Facility.Name} + equipment rental",
            DueAt = booking.PaymentHoldExpiresAt ?? DateTime.UtcNow.AddHours(2),
            PaidAt = booking.Amount == 0 ? DateTime.UtcNow : null
        };
        _db.Invoices.Add(invoice);
        await _db.SaveChangesAsync();

        if (invoice.Status == InvoiceStatus.Paid)
        {
            return null;
        }

        if (booking.Status == BookingStatus.Confirmed)
        {
            booking.Status = BookingStatus.AwaitingPayment;
        }

        return invoice.Id;
    }

    /// <summary>
    /// Used by Edit to adjust booking totals when fee/window/link changes.
    /// Does not create invoices (edit keeps existing payment state).
    /// </summary>
    private async Task ApplyEquipmentFeeToBookingAsync(string bookingId, decimal feeDelta)
    {
        if (feeDelta == 0)
        {
            return;
        }

        var booking = await _db.Bookings
            .Include(b => b.Invoice)
            .FirstOrDefaultAsync(b => b.Id == bookingId);
        if (booking is null)
        {
            return;
        }

        if (booking.Status is BookingStatus.Cancelled or BookingStatus.Completed or BookingStatus.NoShow)
        {
            return;
        }

        booking.Amount = Math.Max(0, Math.Round(booking.Amount + feeDelta, 2));

        if (booking.Invoice is not null &&
            booking.Invoice.Status is InvoiceStatus.Unpaid or InvoiceStatus.Overdue)
        {
            booking.Invoice.Amount = booking.Amount;
        }
    }

    /// <summary>
    /// On cancel before pickup: reduce unpaid booking invoice, or cancel/reduce a
    /// standalone unpaid equipment invoice created after a paid booking.
    /// </summary>
    private async Task ReverseEquipmentFeeAsync(string bookingId, string memberId, decimal fee, string rentalId)
    {
        fee = Math.Round(fee, 2);
        if (fee <= 0)
        {
            return;
        }

        var booking = await _db.Bookings
            .Include(b => b.Invoice)
            .FirstOrDefaultAsync(b => b.Id == bookingId);
        if (booking is null)
        {
            return;
        }

        if (booking.Status is not (BookingStatus.Cancelled or BookingStatus.Completed or BookingStatus.NoShow))
        {
            booking.Amount = Math.Max(0, Math.Round(booking.Amount - fee, 2));
        }

        if (booking.Invoice is not null &&
            booking.Invoice.Status is InvoiceStatus.Unpaid or InvoiceStatus.Overdue)
        {
            booking.Invoice.Amount = booking.Amount;
            if (booking.Invoice.Amount <= 0)
            {
                booking.Invoice.Status = InvoiceStatus.Cancelled;
            }

            return;
        }

        // Standalone equipment invoices (paid booking path) — match by booking id in description.
        var marker = $"booking #{bookingId}";
        var standalone = await _db.Invoices
            .Where(i =>
                i.UserId == memberId &&
                i.BookingId == null &&
                (i.Status == InvoiceStatus.Unpaid || i.Status == InvoiceStatus.Overdue) &&
                i.Description.Contains(marker))
            .OrderByDescending(i => i.IssuedAt)
            .FirstOrDefaultAsync();

        if (standalone is null)
        {
            return;
        }

        standalone.Amount = Math.Max(0, Math.Round(standalone.Amount - fee, 2));
        if (standalone.Amount <= 0)
        {
            standalone.Status = InvoiceStatus.Cancelled;
            standalone.Description = $"{standalone.Description} (cancelled rental #{rentalId})";
        }
    }

    private static void ApplyBookingSchedule(EquipmentRentalFormViewModel model, Booking booking)
    {
        var startLocal = booking.StartUtc.ToLocalTime();
        var endLocal = booking.EndUtc.ToLocalTime();
        model.StartDate = startLocal.Date;
        model.StartTime = startLocal.ToString("HH:mm");
        model.DueDate = endLocal.Date;
        model.DueTime = endLocal.ToString("HH:mm");
        model.ScheduleLocked = true;
    }

    /// <summary>
    /// Edit pages never accept client schedule changes — keep the rental's stored window
    /// (booking updates propagate via <see cref="BookingService.UpdateBookingAsync"/>).
    /// </summary>
    private static void ApplyExistingRentalSchedule(EquipmentRentalFormViewModel model, EquipmentRental rental)
    {
        var startLocal = rental.StartUtc.ToLocalTime();
        var dueLocal = rental.DueUtc.ToLocalTime();
        model.StartDate = startLocal.Date;
        model.StartTime = startLocal.ToString("HH:mm");
        model.DueDate = dueLocal.Date;
        model.DueTime = dueLocal.ToString("HH:mm");
        model.ScheduleLocked = true;
    }

    private async Task<EquipmentRentalFormViewModel> BuildEditFormAsync(
        string memberId,
        EquipmentRentalFormViewModel model)
    {
        model.ScheduleLocked = true;
        return await BuildFormAsync(memberId, model);
    }

    private static string InsufficientStockMessage(string itemName, int available, int requested) =>
        $"Only {available} {itemName} available, you requested {requested}";

    private static string BuildEquipmentGuidance(string facilityName, IEnumerable<string> equipmentNames)
    {
        var names = equipmentNames.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList();
        if (names.Count == 0)
        {
            return $"No equipment inventory is listed for {facilityName}. Ask staff if other gear is available for this booking.";
        }

        return $"For {facilityName}, you can rent: {string.Join(", ", names)}. Only inventory tied to this facility is shown below.";
    }

    private static bool TryParseWindow(
        EquipmentRentalFormViewModel model,
        out DateTime startUtc,
        out DateTime dueUtc,
        out string? error)
    {
        startUtc = default;
        dueUtc = default;
        error = null;

        if (!TimeSpan.TryParse(model.StartTime, out var startTs) || !TimeSpan.TryParse(model.DueTime, out var dueTs))
        {
            error = "Enter valid start and due times.";
            return false;
        }

        var startLocal = model.StartDate.Date.Add(startTs);
        var dueLocal = model.DueDate.Date.Add(dueTs);
        startUtc = DateTime.SpecifyKind(startLocal, DateTimeKind.Local).ToUniversalTime();
        dueUtc = DateTime.SpecifyKind(dueLocal, DateTimeKind.Local).ToUniversalTime();

        if (dueUtc <= startUtc)
        {
            error = "Due time must be after start time.";
            return false;
        }

        return true;
    }
}
