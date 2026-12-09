using System.ComponentModel.DataAnnotations;
using MIniProject.Models;

namespace MIniProject.ViewModels;

public class BookingCreateViewModel
{
    public string FacilityId { get; set; } = string.Empty;
    public string FacilityName { get; set; } = string.Empty;
    public string? FacilityImageUrl { get; set; }
    public BookingMode BookingMode { get; set; }
    public decimal HourlyRate { get; set; }
    public string MemberDisplayName { get; set; } = string.Empty;
    public string MembershipPlanName { get; set; } = string.Empty;
    public decimal DiscountPercent { get; set; }

    public int FacilityCapacity { get; set; } = 1;
    public string? UnitLabel { get; set; }
    public bool RequiresUnitSelection { get; set; }

    [Required, DataType(DataType.Date)]
    public DateTime Date { get; set; } = DateTime.Today;

    [Required]
    public string SlotStart { get; set; } = string.Empty;

    [Required]
    public string SlotEnd { get; set; } = string.Empty;

    /// <summary>Court/bay/place number when the facility requires unit selection.</summary>
    public int? UnitNumber { get; set; }

    [StringLength(500)]
    public string? Notes { get; set; }

    public bool IsRecurring { get; set; }

    public List<SlotOption> AvailableSlots { get; set; } = [];

    public List<EquipmentOption> Equipment { get; set; } = [];

    /// <summary>Inventory item IDs selected during booking (creates linked equipment rentals).</summary>
    public List<string> SelectedEquipmentIds { get; set; } = [];
}

public class SlotOption
{
    public string Start { get; set; } = string.Empty;
    public string End { get; set; } = string.Empty;
    public bool Available { get; set; }
    public string State { get; set; } = "available";
    public int Capacity { get; set; } = 1;
    public int RemainingPlaces { get; set; }
    public List<int> TakenUnitNumbers { get; set; } = [];
    public string Label => $"{Start} - {End}";
}

public class EquipmentOption
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public string Condition { get; set; } = string.Empty;

    /// <summary>Full daily rental rate (member discount does not apply).</summary>
    public decimal DailyFee { get; set; } = 15m;
}

public class MemberDashboardViewModel
{
    public ApplicationUser User { get; set; } = null!;
    public Subscription? Subscription { get; set; }
    public List<Booking> UpcomingBookings { get; set; } = [];
    public List<Booking> BookingHistory { get; set; } = [];
    public List<EquipmentRental> EquipmentRentals { get; set; } = [];
    public List<Invoice> Invoices { get; set; } = [];
    public List<RefundRequest> RecentRefunds { get; set; } = [];
}

/// <summary>Digital membership QR card shown on the member welcome home page.</summary>
public class MemberDigitalCardViewModel
{
    public string FullName { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public MembershipPlan Plan { get; set; } = null!;
    public DateTime ValidUntil { get; set; }
    public string PassCode { get; set; } = string.Empty;
    public string QrBase64 { get; set; } = string.Empty;
}
