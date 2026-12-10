using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MIniProject.Data;
using MIniProject.Models;
using MIniProject.ViewModels;

namespace MIniProject.Services;

public class BookingService
{
    public const string SlotJustBookedMessage = "This slot/court was just booked, please choose another";

    private readonly ApplicationDbContext _db;
    private readonly BookingNotificationService _notifications;
    private readonly MembershipExpiryService _membershipExpiry;

    public BookingService(
        ApplicationDbContext db,
        BookingNotificationService notifications,
        MembershipExpiryService membershipExpiry)
    {
        _db = db;
        _notifications = notifications;
        _membershipExpiry = membershipExpiry;
    }

    public async Task ReleaseExpiredHoldsAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var expired = await _db.Bookings
            .Where(b =>
                (b.Status == BookingStatus.AwaitingPayment || b.Status == BookingStatus.Pending) &&
                b.PaymentHoldExpiresAt != null &&
                b.PaymentHoldExpiresAt < now)
            .ToListAsync(ct);

        foreach (var booking in expired)
        {
            booking.Status = BookingStatus.Cancelled;
            booking.CancelledAt = now;

        }

        var unpaidInvoices = await _db.Invoices
            .Where(i => i.Status == InvoiceStatus.Unpaid && i.BookingId != null)
            .Include(i => i.Booking)
            .Where(i => i.Booking != null && i.Booking.Status == BookingStatus.Cancelled)
            .ToListAsync(ct);

        foreach (var invoice in unpaidInvoices)
        {
            invoice.Status = InvoiceStatus.Cancelled;
        }

        if (expired.Count > 0)
        {
            await CancelLinkedEquipmentRentalsAsync(expired.Select(b => b.Id), ct);
            await _db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// Marks active equipment rentals linked to the given bookings as Cancelled (inactive)
    /// and restores inventory stock so members cannot keep using them.
    /// </summary>
    public async Task CancelLinkedEquipmentRentalsAsync(IEnumerable<string> bookingIds, CancellationToken ct = default)
    {
        var ids = bookingIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return;
        }

        var rentals = await _db.EquipmentRentals
            .Include(r => r.InventoryItem)
            .Where(r =>
                r.BookingId != null &&
                ids.Contains(r.BookingId) &&
                r.Status == EquipmentRentalStatus.Active)
            .ToListAsync(ct);

        foreach (var rental in rentals)
        {
            rental.Status = EquipmentRentalStatus.Cancelled;
            if (rental.InventoryItem is not null)
            {
                rental.InventoryItem.Quantity += rental.Quantity;
            }
        }
    }

    public async Task<Subscription?> GetActiveSubscriptionAsync(string userId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow.Date;
        // Persist Expired for past-due Active rows so UI/status match access without waiting for the daily job.
        await _membershipExpiry.ExpirePastDueForUserAsync(userId, ct);

        // Period-end unsubscribe sets CancelledAt but keeps Status Active until EndDate — still usable.
        // Replaced plans are Status Expired via MembershipChangeHelper.DeactivateSubscription.
        return await _db.Subscriptions
            .Include(s => s.MembershipPlan)
            .Where(s => s.UserId == userId &&
                        s.Status == MembershipStatus.Active &&
                        s.StartDate <= now &&
                        s.EndDate >= now)
            .OrderByDescending(s => s.CreatedAt)
            .ThenByDescending(s => s.EndDate)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<(bool Ok, string? Error, Booking? Booking, string? EmailWarning)> CreateBookingAsync(
        string memberId,
        string facilityId,
        DateTime startLocal,
        DateTime endLocal,
        string? notes = null,
        bool isRecurring = false,
        IEnumerable<string>? selectedEquipmentIds = null,
        int? unitNumber = null,
        CancellationToken ct = default)
    {
        await ReleaseExpiredHoldsAsync(ct);

        var facility = await _db.Facilities.FirstOrDefaultAsync(f => f.Id == facilityId && f.IsActive, ct);
        if (facility is null)
        {
            return (false, "Facility not found.", null, null);
        }

        if (facility.Status != FacilityStatus.Available)
        {
            return (false, "Facility is currently unavailable.", null, null);
        }

        var subscription = await GetActiveSubscriptionAsync(memberId, ct);
        if (subscription?.MembershipPlan is null)
        {
            return (false, "An active membership is required to book facilities.", null, null);
        }

        var startUtc = DateTime.SpecifyKind(startLocal, DateTimeKind.Local).ToUniversalTime();
        var endUtc = DateTime.SpecifyKind(endLocal, DateTimeKind.Local).ToUniversalTime();

        if (endUtc <= startUtc)
        {
            return (false, "End time must be after start time.", null, null);
        }

        if (startUtc < DateTime.UtcNow)
        {
            return (false, "Cannot book a slot in the past.", null, null);
        }

        var maxAdvance = DateTime.UtcNow.Date.AddDays(subscription.MembershipPlan.AdvanceBookingDays);
        if (startUtc.Date > maxAdvance)
        {
            return (false, $"Your plan allows bookings up to {subscription.MembershipPlan.AdvanceBookingDays} days in advance.", null, null);
        }

        var localDate = startLocal.Date;
        var open = localDate.Add(facility.OpenTime);
        var close = localDate.Add(facility.CloseTime);
        if (startLocal < open || endLocal > close)
        {
            return (false, "Selected time is outside facility operating hours.", null, null);
        }

        var unitValidation = ValidateUnitSelection(facility, unitNumber);
        if (unitValidation is not null)
        {
            return (false, unitValidation, null, null);
        }

        var resolvedUnit = facility.RequiresUnitSelection ? unitNumber : null;

        // Resolve equipment before the capacity lock so we fail fast without holding locks.
        var equipmentIdList = (selectedEquipmentIds ?? Enumerable.Empty<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct()
            .ToList();
        List<InventoryItem> equipmentItems = [];
        if (equipmentIdList.Count > 0)
        {
            var candidates = await _db.InventoryItems
                .Where(i => equipmentIdList.Contains(i.Id))
                .ToListAsync(ct);
            var byId = candidates.ToDictionary(i => i.Id);
            var stockErrors = new List<string>();

            foreach (var id in equipmentIdList)
            {
                if (!byId.TryGetValue(id, out var item) ||
                    item.FacilityId != facilityId ||
                    item.Condition == InventoryCondition.Retired)
                {
                    stockErrors.Add("One or more selected equipment items are not available for this facility.");
                    continue;
                }

                if (item.Quantity < 1)
                {
                    stockErrors.Add($"Only {item.Quantity} {item.Name} available, you requested 1");
                    continue;
                }

                equipmentItems.Add(item);
            }

            if (stockErrors.Count > 0)
            {
                return (false, string.Join(" ", stockErrors.Distinct()), null, null);
            }
        }

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        try
        {
            await AcquireFacilityBookingLockAsync(facilityId, ct);

            var blocked = await _db.FacilityBlockOuts.AnyAsync(b =>
                b.FacilityId == facilityId &&
                b.StartUtc < endUtc &&
                b.EndUtc > startUtc, ct);

            if (blocked)
            {
                return (false, "Facility is blocked for maintenance or a private event.", null, null);
            }

            var capacityError = await CheckSlotCapacityAsync(
                facility, startUtc, endUtc, resolvedUnit, excludeBookingId: null, ct);
            if (capacityError is not null)
            {
                return (false, capacityError, null, null);
            }

            var hours = (decimal)(endUtc - startUtc).TotalHours;
            var baseAmount = Math.Round(facility.HourlyRate * hours, 2);
            var discount = Math.Round(baseAmount * (subscription.MembershipPlan.DiscountPercent / 100m), 2);
            var facilityAmount = Math.Max(0, baseAmount - discount);

            decimal equipmentTotal = 0m;
            foreach (var _ in equipmentItems)
            {
                equipmentTotal += EquipmentPricing.CalculateFee(1, startUtc, endUtc);
            }

            var amount = Math.Round(facilityAmount + equipmentTotal, 2);
            var equipmentNames = equipmentItems.Select(i => i.Name).ToList();
            var bookingNotes = notes;
            if (equipmentNames.Count > 0)
            {
                var equipmentNote = "Equipment: " + string.Join(", ", equipmentNames);
                bookingNotes = string.IsNullOrWhiteSpace(bookingNotes)
                    ? equipmentNote
                    : $"{bookingNotes}\n{equipmentNote}";
            }

            var booking = new Booking
            {
                MemberId = memberId,
                FacilityId = facilityId,
                StartUtc = startUtc,
                EndUtc = endUtc,
                UnitNumber = resolvedUnit,
                Amount = amount,
                Notes = bookingNotes,
                IsRecurring = isRecurring,
                RecurrenceGroupId = isRecurring ? Guid.NewGuid().ToString("N") : null,
                CreatedAt = DateTime.UtcNow,
                PaymentHoldExpiresAt = DateTime.UtcNow.AddMinutes(facility.PaymentHoldMinutes),
                Status = facility.BookingMode == BookingMode.ApprovalRequired
                    ? BookingStatus.Pending
                    : BookingStatus.AwaitingPayment
            };

            _db.Bookings.Add(booking);
            await _db.SaveChangesAsync(ct);

            foreach (var item in equipmentItems)
            {
                item.Quantity -= 1;
                _db.EquipmentRentals.Add(new EquipmentRental
                {
                    MemberId = memberId,
                    InventoryItemId = item.Id,
                    BookingId = booking.Id,
                    Quantity = 1,
                    StartUtc = startUtc,
                    DueUtc = endUtc,
                    Status = EquipmentRentalStatus.Active,
                    Fee = EquipmentPricing.CalculateFee(1, startUtc, endUtc),
                    Notes = $"Rented with booking #{booking.Id}"
                });
            }

            if (facility.BookingMode == BookingMode.InstantConfirmation)
            {
                var invoice = new Invoice
                {
                    InvoiceNumber = $"INV-{DateTime.UtcNow:yyyyMMdd}-{booking.Id}",
                    UserId = memberId,
                    BookingId = booking.Id,
                    Amount = amount,
                    Status = amount == 0 ? InvoiceStatus.Paid : InvoiceStatus.Unpaid,
                    Description = equipmentTotal > 0
                        ? $"Booking for {facility.Name} + equipment rental"
                        : $"Booking for {facility.Name}",
                    DueAt = booking.PaymentHoldExpiresAt,
                    PaidAt = amount == 0 ? DateTime.UtcNow : null
                };
                _db.Invoices.Add(invoice);

                if (amount == 0)
                {
                    booking.Status = BookingStatus.Confirmed;
                    booking.ConfirmedAt = DateTime.UtcNow;
                }
            }

            var unitDetail = resolvedUnit is int u
                ? $" · {(string.IsNullOrWhiteSpace(facility.UnitLabel) ? "Unit" : facility.UnitLabel)} {u}"
                : string.Empty;
            _db.AuditLogs.Add(new AuditLog
            {
                UserId = memberId,
                Action = "BookingCreated",
                Entity = $"Booking:{booking.Id}",
                Details = $"{facility.Name}{unitDetail} {startUtc:u} - {endUtc:u}"
            });

            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            string? emailWarning = null;
            if (booking.Status == BookingStatus.Confirmed)
            {
                var email = await _notifications.SendConfirmationAsync(booking.Id, ct);
                if (!email.Success)
                {
                    emailWarning = email.ErrorMessage
                        ?? "Booking is confirmed, but the confirmation email could not be sent.";
                }
                else if (email.Mode == EmailDeliveryMode.FileFallback)
                {
                    emailWarning =
                        "Booking is confirmed. SMTP is not configured, so the confirmation was saved under App_Data/emails (Development fallback).";
                }
            }

            return (true, null, booking, emailWarning);
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            return (false, SlotJustBookedMessage, null, null);
        }
    }

    public async Task<(bool Ok, string? Error)> UpdateBookingAsync(
        string bookingId,
        string memberId,
        DateTime startLocal,
        DateTime endLocal,
        string? notes = null,
        int? unitNumber = null,
        CancellationToken ct = default)
    {
        await ReleaseExpiredHoldsAsync(ct);

        var booking = await _db.Bookings
            .Include(b => b.Facility)
            .Include(b => b.Invoice)
            .Include(b => b.EquipmentRentals)
            .FirstOrDefaultAsync(b => b.Id == bookingId, ct);

        if (booking is null)
        {
            return (false, "Booking not found.");
        }

        if (booking.MemberId != memberId)
        {
            return (false, "You can only update your own bookings.");
        }

        if (booking.Status is BookingStatus.Cancelled or BookingStatus.Completed or BookingStatus.NoShow)
        {
            return (false, "This booking can no longer be updated.");
        }

        var facility = booking.Facility;
        if (facility is null || !facility.IsActive || facility.Status != FacilityStatus.Available)
        {
            return (false, "Facility is currently unavailable.");
        }

        var subscription = await GetActiveSubscriptionAsync(memberId, ct);
        if (subscription?.MembershipPlan is null)
        {
            return (false, "An active membership is required to update bookings.");
        }

        var startUtc = DateTime.SpecifyKind(startLocal, DateTimeKind.Local).ToUniversalTime();
        var endUtc = DateTime.SpecifyKind(endLocal, DateTimeKind.Local).ToUniversalTime();
        if (endUtc <= startUtc)
        {
            return (false, "End time must be after start time.");
        }

        if (startUtc < DateTime.UtcNow)
        {
            return (false, "Cannot move a booking into the past.");
        }

        var localDate = startLocal.Date;
        var open = localDate.Add(facility.OpenTime);
        var close = localDate.Add(facility.CloseTime);
        if (startLocal < open || endLocal > close)
        {
            return (false, "Selected time is outside facility operating hours.");
        }

        // Keep existing unit when the form omits it; still validate against facility rules.
        var requestedUnit = unitNumber ?? booking.UnitNumber;
        var unitValidation = ValidateUnitSelection(facility, requestedUnit);
        if (unitValidation is not null)
        {
            return (false, unitValidation);
        }

        var resolvedUnit = facility.RequiresUnitSelection ? requestedUnit : null;

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        try
        {
            await AcquireFacilityBookingLockAsync(facility.Id, ct);

            var blocked = await _db.FacilityBlockOuts.AnyAsync(b =>
                b.FacilityId == facility.Id &&
                b.StartUtc < endUtc &&
                b.EndUtc > startUtc, ct);
            if (blocked)
            {
                return (false, "Facility is blocked for maintenance or a private event.");
            }

            var capacityError = await CheckSlotCapacityAsync(
                facility, startUtc, endUtc, resolvedUnit, excludeBookingId: booking.Id, ct);
            if (capacityError is not null)
            {
                return (false, capacityError);
            }

            var hours = (decimal)(endUtc - startUtc).TotalHours;
            var baseAmount = Math.Round(facility.HourlyRate * hours, 2);
            var discount = Math.Round(baseAmount * (subscription.MembershipPlan.DiscountPercent / 100m), 2);
            var facilityAmount = Math.Max(0, baseAmount - discount);

            booking.StartUtc = startUtc;
            booking.EndUtc = endUtc;
            booking.UnitNumber = resolvedUnit;
            booking.Notes = notes;

            decimal equipmentTotal = 0m;
            foreach (var rental in booking.EquipmentRentals.Where(r =>
                         r.Status is EquipmentRentalStatus.Active
                             or EquipmentRentalStatus.Rented
                             or EquipmentRentalStatus.NotReturned))
            {
                rental.StartUtc = startUtc;
                rental.DueUtc = endUtc;
                rental.Fee = EquipmentPricing.CalculateFee(rental.Quantity, startUtc, endUtc);
                equipmentTotal += rental.Fee;
            }

            var amount = Math.Round(facilityAmount + equipmentTotal, 2);
            booking.Amount = amount;

            if (booking.Invoice is not null && booking.Invoice.Status == InvoiceStatus.Unpaid)
            {
                booking.Invoice.Amount = amount;
                booking.Invoice.Description = equipmentTotal > 0
                    ? $"Booking for {facility.Name} + equipment rental"
                    : $"Booking for {facility.Name}";
            }

            var unitDetail = resolvedUnit is int u
                ? $" · {(string.IsNullOrWhiteSpace(facility.UnitLabel) ? "Unit" : facility.UnitLabel)} {u}"
                : string.Empty;
            _db.AuditLogs.Add(new AuditLog
            {
                UserId = memberId,
                Action = "BookingUpdated",
                Entity = $"Booking:{booking.Id}",
                Details = $"{facility.Name}{unitDetail} {startUtc:u} - {endUtc:u}"
            });

            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return (true, null);
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            return (false, SlotJustBookedMessage);
        }
    }

    public async Task<(bool Ok, string? Error, string? EmailWarning)> ApproveBookingAsync(string bookingId, string staffUserId, CancellationToken ct = default)
    {
        var booking = await _db.Bookings.Include(b => b.Facility).FirstOrDefaultAsync(b => b.Id == bookingId, ct);
        if (booking is null)
        {
            return (false, "Booking not found.", null);
        }

        if (booking.Status != BookingStatus.Pending)
        {
            return (false, "Only pending bookings can be approved.", null);
        }

        booking.Status = BookingStatus.AwaitingPayment;
        booking.ApprovedByUserId = staffUserId;
        booking.ApprovedAt = DateTime.UtcNow;
        booking.PaymentHoldExpiresAt = DateTime.UtcNow.AddMinutes(booking.Facility?.PaymentHoldMinutes ?? 15);
        var approvedMember = await _db.Users.AsNoTracking()
            .Where(u => u.Id == booking.MemberId)
            .Select(u => u.FullName)
            .FirstOrDefaultAsync(ct);
        _db.AuditLogs.Add(StaffActivityActions.Entry(
            StaffActivityActionType.BookingApproved,
            staffUserId,
            $"Booking:{booking.Id}",
            $"{booking.Facility?.Name} {booking.StartUtc:u} - {booking.EndUtc:u} · {approvedMember}"));

        if (!await _db.Invoices.AnyAsync(i => i.BookingId == booking.Id, ct))
        {
            _db.Invoices.Add(new Invoice
            {
                InvoiceNumber = $"INV-{DateTime.UtcNow:yyyyMMdd}-{booking.Id}",
                UserId = booking.MemberId,
                BookingId = booking.Id,
                Amount = booking.Amount,
                Status = booking.Amount == 0 ? InvoiceStatus.Paid : InvoiceStatus.Unpaid,
                Description = $"Booking for {booking.Facility?.Name}",
                DueAt = booking.PaymentHoldExpiresAt,
                PaidAt = booking.Amount == 0 ? DateTime.UtcNow : null
            });

            if (booking.Amount == 0)
            {
                booking.Status = BookingStatus.Confirmed;
                booking.ConfirmedAt = DateTime.UtcNow;
            }
        }

        await _db.SaveChangesAsync(ct);

        string? emailWarning = null;
        if (booking.Status == BookingStatus.Confirmed)
        {
            var email = await _notifications.SendConfirmationAsync(booking.Id, ct);
            if (!email.Success)
            {
                emailWarning = email.ErrorMessage
                    ?? "Booking is confirmed, but the confirmation email could not be sent.";
            }
            else if (email.Mode == EmailDeliveryMode.FileFallback)
            {
                emailWarning =
                    "Booking is confirmed. SMTP is not configured, so the confirmation was saved under App_Data/emails (Development fallback).";
            }
        }

        return (true, null, emailWarning);
    }

    public List<DaySlotInfo> GetDaySlots(
        Facility facility,
        DateTime day,
        IEnumerable<Booking> bookings,
        IEnumerable<FacilityBlockOut> blockOuts)
    {
        var slots = new List<DaySlotInfo>();
        var cursor = day.Date.Add(facility.OpenTime);
        var close = day.Date.Add(facility.CloseTime);
        var duration = TimeSpan.FromMinutes(facility.SlotDurationMinutes);
        var capacity = Math.Max(1, facility.Capacity);

        while (cursor + duration <= close)
        {
            var end = cursor + duration;
            var startUtc = DateTime.SpecifyKind(cursor, DateTimeKind.Local).ToUniversalTime();
            var endUtc = DateTime.SpecifyKind(end, DateTimeKind.Local).ToUniversalTime();

            var overlapping = bookings
                .Where(b => b.Status != BookingStatus.Cancelled && b.StartUtc < endUtc && b.EndUtc > startUtc)
                .ToList();

            var takenUnits = overlapping
                .Where(b => b.UnitNumber is int n && n > 0)
                .Select(b => b.UnitNumber!.Value)
                .Distinct()
                .OrderBy(n => n)
                .ToList();

            // Unit facilities: count distinct taken units; capacity-only: count bookings.
            var bookedCount = facility.RequiresUnitSelection
                ? takenUnits.Count
                : overlapping.Count;
            var remaining = Math.Max(0, capacity - bookedCount);

            var blocked = blockOuts.Any(b => b.StartUtc < endUtc && b.EndUtc > startUtc);
            var past = startUtc < DateTime.UtcNow;
            string state;
            if (blocked || facility.Status != FacilityStatus.Available || past)
            {
                state = "blocked";
            }
            else if (remaining <= 0)
            {
                state = overlapping.All(b => b.Status == BookingStatus.Confirmed) ? "booked" : "pending";
                // Capacity-1 rooms always surface as Booked when taken (requirement).
                if (capacity == 1)
                {
                    state = overlapping.Any(b => b.Status == BookingStatus.Confirmed) ? "booked" : "pending";
                }
            }
            else if (overlapping.Any() && capacity == 1)
            {
                state = overlapping.Any(b => b.Status == BookingStatus.Confirmed) ? "booked" : "pending";
            }
            else
            {
                state = "available";
            }

            slots.Add(new DaySlotInfo
            {
                Start = cursor,
                End = end,
                Available = state == "available",
                State = state,
                Capacity = capacity,
                BookedCount = bookedCount,
                RemainingPlaces = remaining,
                TakenUnitNumbers = takenUnits
            });
            cursor = end;
        }

        return slots;
    }

    private static string? ValidateUnitSelection(Facility facility, int? unitNumber)
    {
        var capacity = Math.Max(1, facility.Capacity);
        if (facility.RequiresUnitSelection)
        {
            if (unitNumber is null or < 1 || unitNumber > capacity)
            {
                var label = string.IsNullOrWhiteSpace(facility.UnitLabel) ? "unit" : facility.UnitLabel.ToLowerInvariant();
                return $"Please choose a {label} number between 1 and {capacity}.";
            }
        }

        return null;
    }

    /// <summary>
    /// Overlap-aware capacity / unit check. Cancelled bookings do not count.
    /// </summary>
    private async Task<string?> CheckSlotCapacityAsync(
        Facility facility,
        DateTime startUtc,
        DateTime endUtc,
        int? unitNumber,
        string? excludeBookingId,
        CancellationToken ct)
    {
        var capacity = Math.Max(1, facility.Capacity);
        var overlapping = await _db.Bookings
            .Where(b =>
                b.FacilityId == facility.Id &&
                b.Status != BookingStatus.Cancelled &&
                (excludeBookingId == null || b.Id != excludeBookingId) &&
                b.StartUtc < endUtc &&
                b.EndUtc > startUtc)
            .Select(b => new { b.UnitNumber, b.Status })
            .ToListAsync(ct);

        if (facility.RequiresUnitSelection)
        {
            if (overlapping.Any(b => b.UnitNumber == unitNumber))
            {
                return SlotJustBookedMessage;
            }

            var taken = overlapping
                .Where(b => b.UnitNumber is int n && n > 0)
                .Select(b => b.UnitNumber!.Value)
                .Distinct()
                .Count();
            if (taken >= capacity)
            {
                return SlotJustBookedMessage;
            }

            return null;
        }

        if (overlapping.Count >= capacity)
        {
            return capacity == 1
                ? SlotJustBookedMessage
                : "This time slot is full. Please choose another.";
        }

        return null;
    }

    private async Task AcquireFacilityBookingLockAsync(string facilityId, CancellationToken ct)
    {
        if (_db.Database.IsSqlServer())
        {
            await _db.Database.ExecuteSqlRawAsync(
                "SELECT 1 FROM [Facilities] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {0}",
                [facilityId],
                ct);
            return;
        }

        // SQLite: touch the facility row under the open serializable/exclusive transaction.
        await _db.Database.ExecuteSqlRawAsync(
            "SELECT 1 FROM Facilities WHERE Id = {0}",
            [facilityId],
            ct);
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException ex)
    {
        for (var inner = ex.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (inner is SqliteException sqlite &&
                (sqlite.SqliteExtendedErrorCode == 2067 || sqlite.SqliteErrorCode == 19))
            {
                return true;
            }

            if (inner is SqlException sql && (sql.Number == 2601 || sql.Number == 2627))
            {
                return true;
            }

            var message = inner.Message;
            if (message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("unique index", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("IX_Bookings_Facility_Start_Unit_Active", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
