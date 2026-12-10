using System.ComponentModel.DataAnnotations;
using MIniProject.Models;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace MIniProject.ViewModels;

public class EquipmentRentalLineViewModel
{
    [Required]
    [Display(Name = "Equipment")]
    public string InventoryItemId { get; set; } = string.Empty;

    [Range(1, 50)]
    [Display(Name = "Qty")]
    public int Quantity { get; set; } = 1;
}

public class EquipmentRentalFormViewModel
{
    public string Id { get; set; } = string.Empty;

    /// <summary>Single-item edit form. Create uses <see cref="Lines"/> instead.</summary>
    [Display(Name = "Equipment")]
    public string InventoryItemId { get; set; } = string.Empty;

    [Range(1, 50)]
    public int Quantity { get; set; } = 1;

    /// <summary>
    /// Units this rental currently holds in inventory (for edit stock hints).
    /// Not the posted requested qty — used so client max mirrors server restore-before-check.
    /// </summary>
    public int StockBaselineQuantity { get; set; }

    /// <summary>Create form: one rental line per equipment type + quantity.</summary>
    public List<EquipmentRentalLineViewModel> Lines { get; set; } = [];

    [Required, DataType(DataType.Date)]
    [Display(Name = "Start date")]
    public DateTime StartDate { get; set; } = DateTime.Today;

    [Required]
    [Display(Name = "Start time")]
    public string StartTime { get; set; } = "09:00";

    [Required, DataType(DataType.Date)]
    [Display(Name = "Due date")]
    public DateTime DueDate { get; set; } = DateTime.Today;

    [Required]
    [Display(Name = "Due time")]
    public string DueTime { get; set; } = "18:00";

    public string? BookingId { get; set; }

    [StringLength(500)]
    public string? Notes { get; set; }

    public EquipmentRentalStatus Status { get; set; } = EquipmentRentalStatus.Active;

    /// <summary>When true, start/due fields mirror the linked booking and cannot be edited.</summary>
    public bool ScheduleLocked { get; set; }

    /// <summary>When true (member create), a linked booking is required — no orphan rentals.</summary>
    public bool RequiresLinkedBooking { get; set; }

    /// <summary>Count of future/current (not yet ended) linkable bookings for this member.</summary>
    public int LinkableBookingCount { get; set; }

    /// <summary>Display label when exactly one booking is auto-selected (chooser hidden).</summary>
    public string? SoleLinkedBookingLabel { get; set; }

    /// <summary>Guidance on what equipment can be rented for the linked booking's facility.</summary>
    public string EquipmentGuidance { get; set; } =
        "Select a linked booking to lock the rental window and show equipment for that facility.";

    public List<SelectListItem> EquipmentOptions { get; set; } = [];
    public List<SelectListItem> BookingOptions { get; set; } = [];

    /// <summary>Client-side catalog for filtering equipment by facility when a booking is linked.</summary>
    public List<EquipmentCatalogItem> EquipmentCatalog { get; set; } = [];

    /// <summary>Client-side booking schedules used to lock the rental window.</summary>
    public List<LinkedBookingSchedule> LinkedBookingSchedules { get; set; } = [];
}

public class EquipmentCatalogItem
{
    public string Id { get; set; } = string.Empty;
    public string FacilityId { get; set; } = string.Empty;
    public string FacilityName { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public string Label => $"{FacilityName} · {Name} (qty {Quantity})";
}

public class LinkedBookingSchedule
{
    public string Id { get; set; } = string.Empty;
    public string FacilityId { get; set; } = string.Empty;
    public string FacilityName { get; set; } = string.Empty;
    public string StartDate { get; set; } = string.Empty;
    public string StartTime { get; set; } = string.Empty;
    public string DueDate { get; set; } = string.Empty;
    public string DueTime { get; set; } = string.Empty;
    public List<string> EquipmentNames { get; set; } = [];
}

public class AdminMemberFormViewModel
{
    public string? Id { get; set; }

    [Required, EmailAddress]
    public string Email { get; set; } = string.Empty;

    [Required, StringLength(100)]
    [Display(Name = "Full name")]
    public string FullName { get; set; } = string.Empty;

    [Phone, StringLength(30)]
    public string? PhoneNumber { get; set; }

    [StringLength(50)]
    [Display(Name = "Identification number")]
    public string? IdentificationNumber { get; set; }

    [StringLength(200)]
    public string? Address { get; set; }

    [DataType(DataType.Password)]
    [StringLength(100, MinimumLength = 8)]
    public string? Password { get; set; }

    public MembershipStatus MembershipStatus { get; set; } = MembershipStatus.Expired;
}

public class AdminMemberDetailsViewModel
{
    public string Id { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? PhoneNumber { get; set; }
    public MembershipStatus MembershipStatus { get; set; }
    public Subscription? CurrentSubscription { get; set; }
    public List<Subscription> Subscriptions { get; set; } = [];
    public List<Booking> RecentBookings { get; set; } = [];
    public List<Invoice> Invoices { get; set; } = [];
    public decimal PaidInvoiceTotal { get; set; }
    public decimal UnpaidInvoiceTotal { get; set; }
    public int CompletedPaymentCount { get; set; }
}
