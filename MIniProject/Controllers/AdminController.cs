using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MIniProject.Data;
using MIniProject.Models;
using MIniProject.Services;
using MIniProject.ViewModels;

namespace MIniProject.Controllers;

[Authorize(Roles = AppRoles.Administrator)]
public class AdminController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly ReportService _reportService;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly PrefixedIdGenerator _ids;
    private readonly FacilityOperationsService _facilityOps;

    public AdminController(
        ApplicationDbContext db,
        ReportService reportService,
        UserManager<ApplicationUser> userManager,
        PrefixedIdGenerator ids,
        FacilityOperationsService facilityOps)
    {
        _db = db;
        _reportService = reportService;
        _userManager = userManager;
        _ids = ids;
        _facilityOps = facilityOps;
    }

    public async Task<IActionResult> Index(string? tab)
    {
        var selectedTab = string.IsNullOrWhiteSpace(tab) ? "facilities" : tab.Trim().ToLowerInvariant();
        ViewBag.SelectedTab = selectedTab;
        ViewBag.Stats = await _reportService.GetDashboardStatsAsync();
        ViewBag.Facilities = await _db.Facilities.Include(f => f.InventoryItems).OrderBy(f => f.Name).ToListAsync();
        ViewBag.EquipmentCatalog = await _db.EquipmentCatalogEntries
            .OrderByDescending(e => e.IsActive)
            .ThenBy(e => e.Name)
            .ToListAsync();
        ViewBag.Members = await _db.Users.OrderBy(u => u.FullName).Take(40).ToListAsync();
        ViewBag.Plans = await _db.MembershipPlans.OrderByDescending(p => p.IsActive).ThenBy(p => p.AnnualFee).ToListAsync();
        ViewBag.Subscriptions = await _db.Subscriptions
            .Include(s => s.MembershipPlan)
            .Include(s => s.User)
            .OrderByDescending(s => s.CreatedAt)
            .Take(50)
            .ToListAsync();
        ViewBag.Bookings = await _db.Bookings
            .Include(b => b.Facility)
            .Include(b => b.Member)
            .OrderByDescending(b => b.CreatedAt)
            .Take(30)
            .ToListAsync();
        ViewBag.Invoices = await _db.Invoices
            .Include(i => i.User)
            .OrderByDescending(i => i.IssuedAt)
            .Take(30)
            .ToListAsync();
        ViewBag.Refunds = await _db.RefundRequests
            .Include(r => r.Invoice!).ThenInclude(i => i!.User)
            .Include(r => r.Invoice!).ThenInclude(i => i!.Booking)
            .OrderByDescending(r => r.RequestedAt)
            .Take(20)
            .ToListAsync();
        ViewBag.Settings = await _db.SystemSettings.OrderBy(s => s.Key).ToListAsync();
        ViewBag.AuditLogs = await _db.AuditLogs.OrderByDescending(a => a.CreatedAt).Take(40).ToListAsync();
        return View();
    }

    [HttpGet]
    public async Task<IActionResult> EditFacility(string? id)
    {
        if (id is null)
        {
            await PopulateFacilityCategoryOptionsAsync();
            await PopulateEquipmentCatalogOptionsAsync();
            return View(new Facility());
        }

        var facility = await _db.Facilities.Include(f => f.InventoryItems).FirstOrDefaultAsync(f => f.Id == id);
        if (facility is null)
        {
            return NotFound();
        }

        await PopulateFacilityCategoryOptionsAsync(facility.Category);
        await PopulateEquipmentCatalogOptionsAsync();
        return View(facility);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> EditFacility(Facility model)
    {
        // Empty hidden Id posts as null/"" ; NRT marks string Id as required, and EF cannot
        // track a null PK. Normalize to "" and drop the spurious required error — prefixed
        // ids are assigned when the entity is tracked / on SaveChanges.
        model.Id ??= string.Empty;
        if (string.IsNullOrEmpty(model.Id))
        {
            ModelState.Remove(nameof(model.Id));
        }

        model.Name = model.Name?.Trim() ?? string.Empty;
        model.Description = model.Description?.Trim() ?? string.Empty;
        model.ImageUrl = string.IsNullOrWhiteSpace(model.ImageUrl) ? null : model.ImageUrl.Trim();
        model.Category = model.Category?.Trim() ?? string.Empty;
        var categoryOptions = await GetFacilityCategoryOptionsAsync(model.Category);
        if (string.IsNullOrWhiteSpace(model.Category) ||
            !categoryOptions.Contains(model.Category, StringComparer.OrdinalIgnoreCase))
        {
            ModelState.AddModelError(nameof(model.Category), "Select a category from the list.");
        }
        else
        {
            // Normalize to the canonical casing from the option list.
            model.Category = categoryOptions.First(c =>
                string.Equals(c, model.Category, StringComparison.OrdinalIgnoreCase));
        }

        if (!ModelState.IsValid)
        {
            ViewBag.Categories = categoryOptions;
            await PopulateEquipmentCatalogOptionsAsync();
            if (!string.IsNullOrEmpty(model.Id))
            {
                model.InventoryItems = await _db.InventoryItems
                    .Where(i => i.FacilityId == model.Id)
                    .ToListAsync();
            }

            return View(model);
        }

        var isNewFacility = string.IsNullOrEmpty(model.Id);
        Facility? auditedFacility;
        if (isNewFacility)
        {
            model.UnitLabel = string.IsNullOrWhiteSpace(model.UnitLabel) ? null : model.UnitLabel.Trim();
            if (model.Capacity < 1)
            {
                model.Capacity = 1;
            }

            _db.Facilities.Add(model);
            auditedFacility = model;
        }
        else
        {
            var existing = await _db.Facilities.FirstOrDefaultAsync(f => f.Id == model.Id);
            if (existing is null)
            {
                return NotFound();
            }

            auditedFacility = existing;

            existing.Name = model.Name;
            existing.Category = model.Category;
            existing.Description = model.Description ?? string.Empty;
            existing.ImageUrl = model.ImageUrl;
            existing.Capacity = model.Capacity;
            existing.UnitLabel = string.IsNullOrWhiteSpace(model.UnitLabel) ? null : model.UnitLabel.Trim();
            existing.RequiresUnitSelection = model.RequiresUnitSelection;
            existing.HourlyRate = model.HourlyRate;
            existing.OpenTime = model.OpenTime;
            existing.CloseTime = model.CloseTime;
            existing.SlotDurationMinutes = model.SlotDurationMinutes;
            existing.BookingMode = model.BookingMode;
            existing.Status = model.Status;
            existing.IsActive = model.IsActive;
            existing.PaymentHoldMinutes = model.PaymentHoldMinutes;
        }

        // A new facility only gets its id when saved, so write the audit row afterwards.
        await _db.SaveChangesAsync();
        _db.AuditLogs.Add(StaffActivityActions.Entry(
            isNewFacility ? StaffActivityActionType.FacilityCreated : StaffActivityActionType.FacilityUpdated,
            CurrentUserId(),
            $"Facility:{auditedFacility.Id}",
            $"{auditedFacility.Name} · {auditedFacility.Category} · {auditedFacility.Status}"));
        await _db.SaveChangesAsync();
        TempData["Success"] = "Facility saved.";
        return RedirectToAction(nameof(Index), new { tab = "facilities" });
    }

    private async Task PopulateFacilityCategoryOptionsAsync(string? current = null)
    {
        ViewBag.Categories = await GetFacilityCategoryOptionsAsync(current);
    }

    private async Task<List<string>> GetFacilityCategoryOptionsAsync(string? current = null)
    {
        var existing = await _db.Facilities
            .Select(f => f.Category)
            .Where(c => c != null && c != "")
            .Distinct()
            .ToListAsync();
        return FacilityCategories.MergeWithExisting(existing, current);
    }

    private async Task PopulateEquipmentCatalogOptionsAsync(string? current = null)
    {
        ViewBag.EquipmentCatalogOptions = await GetEquipmentCatalogOptionsAsync(current);
    }

    private async Task<List<string>> GetEquipmentCatalogOptionsAsync(string? current = null)
    {
        var names = await _db.EquipmentCatalogEntries
            .Where(e => e.IsActive)
            .OrderBy(e => e.Name)
            .Select(e => e.Name)
            .ToListAsync();

        if (!string.IsNullOrWhiteSpace(current) &&
            !names.Contains(current, StringComparer.OrdinalIgnoreCase))
        {
            names.Add(current.Trim());
            names = names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        return names;
    }

    [HttpGet]
    public async Task<IActionResult> EditEquipment(string? id)
    {
        if (id is null)
        {
            return View(new EquipmentCatalogEntry());
        }

        var item = await _db.EquipmentCatalogEntries.FirstOrDefaultAsync(e => e.Id == id);
        return item is null ? NotFound() : View(item);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> EditEquipment(EquipmentCatalogEntry model)
    {
        model.Id ??= string.Empty;
        if (string.IsNullOrEmpty(model.Id))
        {
            ModelState.Remove(nameof(model.Id));
        }

        model.Name = model.Name?.Trim() ?? string.Empty;
        model.Description = string.IsNullOrWhiteSpace(model.Description) ? null : model.Description.Trim();

        if (string.IsNullOrWhiteSpace(model.Name))
        {
            ModelState.AddModelError(nameof(model.Name), "Equipment name is required.");
        }
        else
        {
            var duplicate = await _db.EquipmentCatalogEntries.AnyAsync(e =>
                e.Id != model.Id &&
                e.Name.ToLower() == model.Name.ToLower());
            if (duplicate)
            {
                ModelState.AddModelError(nameof(model.Name), "An equipment item with this name already exists.");
            }
        }

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        if (string.IsNullOrEmpty(model.Id))
        {
            _db.EquipmentCatalogEntries.Add(model);
            _db.AuditLogs.Add(StaffActivityActions.Entry(
                StaffActivityActionType.EquipmentCatalogCreated,
                CurrentUserId(),
                "EquipmentCatalogEntry",
                model.Name));
            await _db.SaveChangesAsync();
            TempData["Success"] = $"Equipment “{model.Name}” added to catalog.";
        }
        else
        {
            var existing = await _db.EquipmentCatalogEntries.FirstOrDefaultAsync(e => e.Id == model.Id);
            if (existing is null)
            {
                return NotFound();
            }

            var previousName = existing.Name;
            existing.Name = model.Name;
            existing.Description = model.Description;
            existing.IsActive = model.IsActive;

            // Keep facility inventory labels in sync when catalog name changes.
            if (!string.Equals(previousName, model.Name, StringComparison.Ordinal))
            {
                var linked = await _db.InventoryItems
                    .Where(i => i.Name == previousName)
                    .ToListAsync();
                foreach (var inv in linked)
                {
                    inv.Name = model.Name;
                }
            }

            _db.AuditLogs.Add(StaffActivityActions.Entry(
                StaffActivityActionType.EquipmentCatalogUpdated,
                CurrentUserId(),
                $"EquipmentCatalogEntry:{existing.Id}",
                existing.Name));
            await _db.SaveChangesAsync();
            TempData["Success"] = $"Equipment “{existing.Name}” updated.";
        }

        return RedirectToAction(nameof(Index), new { tab = "facilities" });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteEquipment(string id)
    {
        var item = await _db.EquipmentCatalogEntries.FirstOrDefaultAsync(e => e.Id == id);
        if (item is null)
        {
            return NotFound();
        }

        var linkedCount = await _db.InventoryItems.CountAsync(i => i.Name == item.Name);
        if (linkedCount > 0)
        {
            item.IsActive = false;
            _db.AuditLogs.Add(StaffActivityActions.Entry(
                StaffActivityActionType.EquipmentCatalogDeactivated,
                CurrentUserId(),
                $"EquipmentCatalogEntry:{item.Id}",
                $"{item.Name} (linked to {linkedCount} facility inventory row(s))"));
            await _db.SaveChangesAsync();
            TempData["Success"] = $"“{item.Name}” is linked to facility inventory, so it was deactivated instead of deleted.";
            return RedirectToAction(nameof(Index), new { tab = "facilities" });
        }

        _db.EquipmentCatalogEntries.Remove(item);
        _db.AuditLogs.Add(StaffActivityActions.Entry(
            StaffActivityActionType.EquipmentCatalogDeleted,
            CurrentUserId(),
            $"EquipmentCatalogEntry:{id}",
            item.Name));
        await _db.SaveChangesAsync();
        TempData["Success"] = $"Equipment “{item.Name}” removed from catalog.";
        return RedirectToAction(nameof(Index), new { tab = "facilities" });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SetFacilityStatus(string id, FacilityStatus status)
    {
        var actorId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var (ok, message) = await _facilityOps.SetFacilityStatusAsync(id, status, actorId);
        if (!ok)
        {
            return NotFound();
        }

        TempData["Success"] = message;
        return RedirectToAction(nameof(Index), new { tab = "facilities" });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteFacility(string id)
    {
        var facility = await _db.Facilities
            .Include(f => f.Bookings)
            .FirstOrDefaultAsync(f => f.Id == id);
        if (facility is null)
        {
            return NotFound();
        }

        var hasFutureBookings = facility.Bookings.Any(b =>
            b.Status != BookingStatus.Cancelled && b.EndUtc >= DateTime.UtcNow);

        if (hasFutureBookings)
        {
            facility.IsActive = false;
            facility.Status = FacilityStatus.Closed;
            _db.AuditLogs.Add(StaffActivityActions.Entry(
                StaffActivityActionType.FacilitySoftDeleted,
                CurrentUserId(),
                $"Facility:{facility.Id}",
                $"{facility.Name} deactivated (has upcoming bookings)."));
            await _db.SaveChangesAsync();
            TempData["Success"] = $"“{facility.Name}” has upcoming bookings, so it was deactivated instead of deleted.";
            return RedirectToAction(nameof(Index), new { tab = "facilities" });
        }

        _db.Facilities.Remove(facility);
        _db.AuditLogs.Add(StaffActivityActions.Entry(
            StaffActivityActionType.FacilityDeleted,
            CurrentUserId(),
            $"Facility:{id}",
            facility.Name));
        await _db.SaveChangesAsync();
        TempData["Success"] = $"Facility “{facility.Name}” deleted.";
        return RedirectToAction(nameof(Index), new { tab = "facilities" });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AddInventory(string facilityId, string name, int quantity, InventoryCondition condition = InventoryCondition.Good, string? notes = null)
    {
        var actorId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var (ok, message) = await _facilityOps.AddInventoryAsync(facilityId, name, quantity, condition, notes, actorId);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(EditFacility), new { id = facilityId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateInventory(string id, string name, int quantity, InventoryCondition condition, string? notes)
    {
        var item = await _db.InventoryItems.FirstOrDefaultAsync(i => i.Id == id);
        if (item is null)
        {
            return NotFound();
        }

        var catalogName = await ResolveCatalogEquipmentNameAsync(name, allowInactive: true);
        if (catalogName is null &&
            !string.IsNullOrWhiteSpace(name) &&
            string.Equals(name.Trim(), item.Name, StringComparison.OrdinalIgnoreCase))
        {
            // Preserve legacy inventory names not yet present in the catalog.
            catalogName = item.Name;
        }

        if (catalogName is null || quantity < 0)
        {
            TempData["Error"] = catalogName is null
                ? "Select equipment from the catalog."
                : "Quantity cannot be negative.";
            return RedirectToAction(nameof(EditFacility), new { id = item.FacilityId });
        }

        var duplicate = await _db.InventoryItems.AnyAsync(i =>
            i.FacilityId == item.FacilityId &&
            i.Id != id &&
            i.Name.ToLower() == catalogName.ToLower());
        if (duplicate)
        {
            TempData["Error"] = $"“{catalogName}” is already linked to this facility.";
            return RedirectToAction(nameof(EditFacility), new { id = item.FacilityId });
        }

        var before = $"{item.Name} × {item.Quantity} · {item.Condition}";
        item.Name = catalogName;
        item.Quantity = quantity;
        item.Condition = condition;
        item.Notes = notes;
        _db.AuditLogs.Add(StaffActivityActions.Entry(
            StaffActivityActionType.InventoryUpdated,
            CurrentUserId(),
            $"InventoryItem:{item.Id}",
            $"{before} → {item.Name} × {item.Quantity} · {item.Condition}"));
        await _db.SaveChangesAsync();
        TempData["Success"] = $"Inventory “{item.Name}” updated.";
        return RedirectToAction(nameof(EditFacility), new { id = item.FacilityId });
    }

    private string? CurrentUserId() => User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

    private async Task<string?> ResolveCatalogEquipmentNameAsync(string? name, bool allowInactive = false)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var trimmed = name.Trim();
        var match = await _db.EquipmentCatalogEntries.FirstOrDefaultAsync(e =>
            e.Name.ToLower() == trimmed.ToLower());
        if (match is null)
        {
            return null;
        }

        if (!match.IsActive && !allowInactive)
        {
            return null;
        }

        return match.Name;
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteInventory(string id)
    {
        var item = await _db.InventoryItems.FirstOrDefaultAsync(i => i.Id == id);
        if (item is null)
        {
            return NotFound();
        }

        var facilityId = item.FacilityId;
        var hasOpenRentals = await _db.EquipmentRentals.AnyAsync(r =>
            r.InventoryItemId == id &&
            (r.Status == EquipmentRentalStatus.Active ||
             r.Status == EquipmentRentalStatus.Rented ||
             r.Status == EquipmentRentalStatus.NotReturned));
        if (hasOpenRentals)
        {
            TempData["Error"] = "Cannot delete equipment while open rentals exist. Mark rentals returned or invalid first.";
            return RedirectToAction(nameof(EditFacility), new { id = facilityId });
        }

        _db.InventoryItems.Remove(item);
        _db.AuditLogs.Add(StaffActivityActions.Entry(
            StaffActivityActionType.InventoryDeleted,
            CurrentUserId(),
            $"InventoryItem:{item.Id}",
            $"{item.Name} × {item.Quantity} removed from facility {facilityId}"));
        await _db.SaveChangesAsync();
        TempData["Success"] = $"Inventory “{item.Name}” deleted.";
        return RedirectToAction(nameof(EditFacility), new { id = facilityId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> BlockOut(string facilityId, DateTime start, DateTime end, string reason)
    {
        var blockStartUtc = DateTime.SpecifyKind(start, DateTimeKind.Local).ToUniversalTime();
        var blockEndUtc = DateTime.SpecifyKind(end, DateTimeKind.Local).ToUniversalTime();
        _db.FacilityBlockOuts.Add(new FacilityBlockOut
        {
            FacilityId = facilityId,
            StartUtc = blockStartUtc,
            EndUtc = blockEndUtc,
            Reason = reason
        });
        _db.AuditLogs.Add(StaffActivityActions.Entry(
            StaffActivityActionType.FacilityBlockOutAdded,
            CurrentUserId(),
            $"Facility:{facilityId}",
            $"{blockStartUtc:u} - {blockEndUtc:u} · {reason}"));
        await _db.SaveChangesAsync();
        TempData["Success"] = "Block-out saved.";
        return RedirectToAction(nameof(EditFacility), new { id = facilityId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ProcessRefund(string id, bool approve)
    {
        var refund = await _db.RefundRequests
            .Include(r => r.Invoice)
            .FirstOrDefaultAsync(r => r.Id == id);
        if (refund is null)
        {
            return NotFound();
        }

        // Pending (member cancel) and Approved (staff/admin cancel) both finish on one Approve click.
        if (refund.Status is RefundStatus.Completed or RefundStatus.Rejected)
        {
            TempData["Error"] = "This refund request was already processed.";
            return RedirectToAction(nameof(Index), new { tab = "invoices" });
        }

        var adminId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        refund.Status = approve ? RefundStatus.Completed : RefundStatus.Rejected;
        refund.ProcessedAt = DateTime.UtcNow;
        refund.ProcessedByUserId = adminId;

        if (approve && refund.Invoice is not null)
        {
            refund.Invoice.Status = refund.Amount >= refund.Invoice.Amount
                ? InvoiceStatus.Refunded
                : InvoiceStatus.PartiallyRefunded;

            foreach (var payment in await _db.PaymentTransactions
                         .Where(p => p.InvoiceId == refund.InvoiceId && p.Status == PaymentStatus.Completed)
                         .ToListAsync())
            {
                if (refund.Amount >= payment.Amount)
                {
                    payment.Status = PaymentStatus.Refunded;
                }
            }
        }

        _db.AuditLogs.Add(StaffActivityActions.Entry(
            approve ? StaffActivityActionType.RefundApproved : StaffActivityActionType.RefundRejected,
            adminId,
            $"RefundRequest:{refund.Id}",
            $"Invoice {refund.Invoice?.InvoiceNumber} · MYR {refund.Amount:N2} · {refund.Reason}"));

        await _db.SaveChangesAsync();
        if (approve)
        {
            TempData["Success"] = $"Refund approved (MYR {refund.Amount:N2}). Download the refund receipt below.";
            TempData["RefundReceiptDownloadId"] = refund.Id;
        }
        else
        {
            TempData["Success"] = $"Refund rejected (MYR {refund.Amount:N2}).";
        }

        return RedirectToAction(nameof(Index), new { tab = "invoices" });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateSetting(string id, string value)
    {
        var setting = await _db.SystemSettings.FirstOrDefaultAsync(s => s.Id == id);
        if (setting is null)
        {
            return NotFound();
        }

        var previousValue = setting.Value;
        setting.Value = value;
        _db.AuditLogs.Add(StaffActivityActions.Entry(
            StaffActivityActionType.SystemSettingUpdated,
            CurrentUserId(),
            $"SystemSetting:{setting.Id}",
            $"{setting.Key}: {previousValue} → {value}"));
        await _db.SaveChangesAsync();
        TempData["Success"] = "Setting updated.";
        return RedirectToAction(nameof(Index), new { tab = "audit" });
    }

    [HttpGet]
    public async Task<IActionResult> EditPlan(string? id)
    {
        if (id is null)
        {
            return View(new MembershipPlan
            {
                IsActive = true,
                AdvanceBookingDays = 14,
                MaxGuestsPerBooking = 4
            });
        }

        var plan = await _db.MembershipPlans.FirstOrDefaultAsync(p => p.Id == id);
        return plan is null ? NotFound() : View(plan);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> EditPlan(MembershipPlan model)
    {
        model.Id ??= string.Empty;
        if (string.IsNullOrEmpty(model.Id))
        {
            ModelState.Remove(nameof(model.Id));
        }

        model.Name = model.Name?.Trim() ?? string.Empty;
        model.Description = model.Description?.Trim() ?? string.Empty;

        if (model.AnnualFee < 0 || model.DiscountPercent < 0 || model.DiscountPercent > 100)
        {
            ModelState.AddModelError(string.Empty, "Fee must be ≥ 0 and discount must be between 0 and 100.");
        }

        if (model.AdvanceBookingDays < 0 || model.MaxGuestsPerBooking < 0)
        {
            ModelState.AddModelError(string.Empty, "Advance booking days and guest limit cannot be negative.");
        }

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        if (string.IsNullOrEmpty(model.Id))
        {
            _db.MembershipPlans.Add(model);
            _db.AuditLogs.Add(StaffActivityActions.Entry(
                StaffActivityActionType.MembershipPlanCreated,
                CurrentUserId(),
                "MembershipPlan",
                $"{model.Name} · MYR {model.AnnualFee:N2}"));
            await _db.SaveChangesAsync();
            TempData["Success"] = $"Membership plan “{model.Name}” created.";
        }
        else
        {
            var existing = await _db.MembershipPlans.FirstOrDefaultAsync(p => p.Id == model.Id);
            if (existing is null)
            {
                return NotFound();
            }

            existing.Name = model.Name;
            existing.Description = model.Description ?? string.Empty;
            existing.AnnualFee = model.AnnualFee;
            existing.AdvanceBookingDays = model.AdvanceBookingDays;
            existing.MaxGuestsPerBooking = model.MaxGuestsPerBooking;
            existing.DiscountPercent = model.DiscountPercent;
            existing.IsActive = model.IsActive;

            _db.AuditLogs.Add(StaffActivityActions.Entry(
                StaffActivityActionType.MembershipPlanUpdated,
                CurrentUserId(),
                $"MembershipPlan:{existing.Id}",
                $"{existing.Name} · MYR {existing.AnnualFee:N2} · active={existing.IsActive}"));
            await _db.SaveChangesAsync();
            TempData["Success"] = $"Membership plan “{existing.Name}” updated.";
        }

        return RedirectToAction(nameof(Index), new { tab = "membership" });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeletePlan(string id)
    {
        var plan = await _db.MembershipPlans
            .Include(p => p.Subscriptions)
            .FirstOrDefaultAsync(p => p.Id == id);

        if (plan is null)
        {
            return NotFound();
        }

        var hasSubscriptions = plan.Subscriptions.Any();
        if (hasSubscriptions)
        {
            // Soft-delete so historical subscriptions remain valid.
            plan.IsActive = false;
            _db.AuditLogs.Add(StaffActivityActions.Entry(
                StaffActivityActionType.MembershipPlanDeactivated,
                CurrentUserId(),
                $"MembershipPlan:{plan.Id}",
                $"{plan.Name} deactivated (has existing subscriptions)."));
            await _db.SaveChangesAsync();
            TempData["Success"] = $"“{plan.Name}” has subscriptions, so it was deactivated instead of deleted.";
        }
        else
        {
            _db.MembershipPlans.Remove(plan);
            _db.AuditLogs.Add(StaffActivityActions.Entry(
                StaffActivityActionType.MembershipPlanDeleted,
                CurrentUserId(),
                $"MembershipPlan:{id}",
                plan.Name));
            await _db.SaveChangesAsync();
            TempData["Success"] = $"Membership plan “{plan.Name}” deleted.";
        }

        return RedirectToAction(nameof(Index), new { tab = "membership" });
    }

    [HttpGet]
    public IActionResult CreateStaff()
    {
        return View(new AdminMemberFormViewModel
        {
            MembershipStatus = MembershipStatus.Expired
        });
    }

    /// <summary>Legacy route — admin creates staff accounts only.</summary>
    [HttpGet]
    public IActionResult CreateMember() => RedirectToAction(nameof(CreateStaff));

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateStaff(AdminMemberFormViewModel model)
    {
        if (string.IsNullOrWhiteSpace(model.Password))
        {
            ModelState.AddModelError(nameof(model.Password), "Password is required for new staff accounts.");
        }

        // Staff accounts are operational logins, not club members.
        model.MembershipStatus = MembershipStatus.Expired;
        ModelState.Remove(nameof(model.MembershipStatus));

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var user = new ApplicationUser
        {
            Id = await _ids.NextForRoleAsync(AppRoles.Staff),
            UserName = model.Email.Trim(),
            Email = model.Email.Trim(),
            FullName = model.FullName.Trim(),
            PhoneNumber = model.PhoneNumber,
            IdentificationNumber = model.IdentificationNumber,
            Address = model.Address,
            MembershipStatus = MembershipStatus.Expired,
            EmailConfirmed = true,
            PdpaConsent = true,
            PdpaConsentAt = DateTime.UtcNow
        };

        var result = await _userManager.CreateAsync(user, model.Password!);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(string.Empty, error.Description);
            }

            return View(model);
        }

        await _userManager.AddToRoleAsync(user, AppRoles.Staff);
        _db.AuditLogs.Add(StaffActivityActions.Entry(
            StaffActivityActionType.StaffCreated,
            CurrentUserId(),
            $"User:{user.Id}",
            user.Email));
        await _db.SaveChangesAsync();
        TempData["Success"] = $"Staff account “{user.FullName}” created.";
        return RedirectToAction(nameof(Index), new { tab = "membership" });
    }

    [HttpGet]
    public async Task<IActionResult> MemberDetails(string id)
    {
        var user = await _userManager.FindByIdAsync(id);
        if (user is null)
        {
            return NotFound();
        }

        if (await _userManager.IsInRoleAsync(user, AppRoles.Administrator) ||
            await _userManager.IsInRoleAsync(user, AppRoles.Staff))
        {
            TempData["Error"] = "Staff and administrator accounts do not have member details here.";
            return RedirectToAction(nameof(Index), new { tab = "membership" });
        }

        var subscriptions = await _db.Subscriptions
            .AsNoTracking()
            .Include(s => s.MembershipPlan)
            .Where(s => s.UserId == id)
            .OrderByDescending(s => s.CreatedAt)
            .ToListAsync();

        var today = DateTime.UtcNow.Date;
        // Include period-end unsubscribes (CancelledAt set, Status still Active until EndDate).
        var currentSubscription = subscriptions.FirstOrDefault(s =>
            s.Status == MembershipStatus.Active &&
            s.EndDate >= today);

        var bookings = await _db.Bookings
            .AsNoTracking()
            .Include(b => b.Facility)
            .Where(b => b.MemberId == id)
            .OrderByDescending(b => b.StartUtc)
            .Take(15)
            .ToListAsync();

        var invoices = await _db.Invoices
            .AsNoTracking()
            .Include(i => i.Payments)
            .Where(i => i.UserId == id)
            .OrderByDescending(i => i.IssuedAt)
            .Take(20)
            .ToListAsync();

        var paidTotal = invoices
            .Where(i => i.Status is InvoiceStatus.Paid or InvoiceStatus.PartiallyRefunded or InvoiceStatus.Refunded)
            .Sum(i => i.Amount);
        var unpaidTotal = invoices
            .Where(i => i.Status is InvoiceStatus.Unpaid or InvoiceStatus.Overdue)
            .Sum(i => i.Amount);
        var paymentCount = invoices.SelectMany(i => i.Payments)
            .Count(p => p.Status == PaymentStatus.Completed);

        return View(new AdminMemberDetailsViewModel
        {
            Id = user.Id,
            FullName = user.FullName,
            Email = user.Email ?? string.Empty,
            PhoneNumber = user.PhoneNumber,
            MembershipStatus = user.MembershipStatus,
            CurrentSubscription = currentSubscription,
            Subscriptions = subscriptions,
            RecentBookings = bookings,
            Invoices = invoices,
            PaidInvoiceTotal = paidTotal,
            UnpaidInvoiceTotal = unpaidTotal,
            CompletedPaymentCount = paymentCount
        });
    }

    [HttpGet]
    public async Task<IActionResult> EditMember(string id)
    {
        var user = await _userManager.FindByIdAsync(id);
        if (user is null)
        {
            return NotFound();
        }

        return View(new AdminMemberFormViewModel
        {
            Id = user.Id,
            Email = user.Email ?? string.Empty,
            FullName = user.FullName,
            PhoneNumber = user.PhoneNumber,
            IdentificationNumber = user.IdentificationNumber,
            Address = user.Address,
            MembershipStatus = user.MembershipStatus
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> EditMember(AdminMemberFormViewModel model)
    {
        if (string.IsNullOrWhiteSpace(model.Id))
        {
            return NotFound();
        }

        var user = await _userManager.FindByIdAsync(model.Id);
        if (user is null)
        {
            return NotFound();
        }

        // Profile fields are read-only in admin edit; only membership status can change.
        ModelState.Remove(nameof(model.FullName));
        ModelState.Remove(nameof(model.Email));
        ModelState.Remove(nameof(model.PhoneNumber));
        ModelState.Remove(nameof(model.IdentificationNumber));
        ModelState.Remove(nameof(model.Address));
        ModelState.Remove(nameof(model.Password));

        model.FullName = user.FullName;
        model.Email = user.Email ?? string.Empty;
        model.PhoneNumber = user.PhoneNumber;
        model.IdentificationNumber = user.IdentificationNumber;
        model.Address = user.Address;
        model.Password = null;

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        user.MembershipStatus = model.MembershipStatus;
        await _userManager.UpdateAsync(user);
        _db.AuditLogs.Add(StaffActivityActions.Entry(
            StaffActivityActionType.MemberStatusUpdated,
            CurrentUserId(),
            $"User:{user.Id}",
            $"{user.Email} → {user.MembershipStatus}"));
        await _db.SaveChangesAsync();
        TempData["Success"] = $"Membership status for “{user.FullName}” updated.";
        return RedirectToAction(nameof(Index), new { tab = "membership" });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteMember(string id)
    {
        var user = await _userManager.FindByIdAsync(id);
        if (user is null)
        {
            return NotFound();
        }

        if (await _userManager.IsInRoleAsync(user, AppRoles.Administrator) ||
            await _userManager.IsInRoleAsync(user, AppRoles.Staff))
        {
            TempData["Error"] = "Staff and administrator accounts cannot be deleted here.";
            return RedirectToAction(nameof(Index), new { tab = "membership" });
        }

        var openSubs = await _db.Subscriptions
            .Where(s => s.UserId == id && s.Status == MembershipStatus.Active && s.CancelledAt == null && s.EndDate >= DateTime.UtcNow.Date)
            .ToListAsync();
        foreach (var sub in openSubs)
        {
            sub.CancelledAt = DateTime.UtcNow;
            sub.AutoRenew = false;
            sub.Status = MembershipStatus.Suspended;
        }

        user.MembershipStatus = MembershipStatus.Suspended;
        await _userManager.UpdateAsync(user);

        // Soft-delete: deactivate rather than hard-remove identity history.
        user.LockoutEnabled = true;
        user.LockoutEnd = DateTimeOffset.MaxValue;
        await _userManager.UpdateAsync(user);

        _db.AuditLogs.Add(StaffActivityActions.Entry(
            StaffActivityActionType.MemberDeactivated,
            CurrentUserId(),
            $"User:{user.Id}",
            user.Email));
        await _db.SaveChangesAsync();
        TempData["Success"] = $"Member “{user.FullName}” deactivated and locked out.";
        return RedirectToAction(nameof(Index), new { tab = "membership" });
    }

    /// <summary>
    /// Locked down: admins must not cancel member plans from the membership table.
    /// Members cancel from their own membership manage page.
    /// </summary>
    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult CancelSubscription(string id)
    {
        _ = id;
        TempData["Error"] = "Administrators cannot cancel member subscriptions here. Members manage cancellation from Membership.";
        return RedirectToAction(nameof(Index), new { tab = "membership" });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteSubscription(string id)
    {
        var sub = await _db.Subscriptions.FirstOrDefaultAsync(s => s.Id == id);
        if (sub is null)
        {
            return NotFound();
        }

        // UI and server both allow delete only for Inactive display status.
        if (!string.Equals(MembershipChangeHelper.DisplayStatus(sub), "Inactive", StringComparison.Ordinal))
        {
            TempData["Error"] = "Only inactive subscriptions can be deleted.";
            return RedirectToAction(nameof(Index), new { tab = "membership" });
        }

        _db.Subscriptions.Remove(sub);
        _db.AuditLogs.Add(StaffActivityActions.Entry(
            StaffActivityActionType.SubscriptionDeleted,
            CurrentUserId(),
            $"Subscription:{id}",
            "Removed inactive subscription record"));
        await _db.SaveChangesAsync();
        TempData["Success"] = "Inactive subscription record deleted.";
        return RedirectToAction(nameof(Index), new { tab = "membership" });
    }
}
