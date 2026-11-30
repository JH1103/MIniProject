using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace MIniProject.Models;

public class Booking
{
    [StringLength(16)]
    public string Id { get; set; } = string.Empty;

    [Required]
    public string MemberId { get; set; } = string.Empty;
    public ApplicationUser? Member { get; set; }

    [StringLength(16)]
    public string FacilityId { get; set; } = string.Empty;
    public Facility? Facility { get; set; }

    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }

    public BookingStatus Status { get; set; } = BookingStatus.Pending;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ConfirmedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public DateTime? PaymentHoldExpiresAt { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal Amount { get; set; }

    [StringLength(500)]
    public string? Notes { get; set; }

    public bool IsRecurring { get; set; }
    public string? RecurrenceGroupId { get; set; }

    public string? ApprovedByUserId { get; set; }
    public DateTime? ApprovedAt { get; set; }

    public Invoice? Invoice { get; set; }
    public ICollection<BookingGuest> Guests { get; set; } = new List<BookingGuest>();
    public ICollection<EquipmentRental> EquipmentRentals { get; set; } = new List<EquipmentRental>();
}

public class BookingGuest
{
    [StringLength(16)]
    public string Id { get; set; } = string.Empty;

    [StringLength(16)]
    public string BookingId { get; set; } = string.Empty;
    public Booking? Booking { get; set; }

    [StringLength(16)]
    public string GuestId { get; set; } = string.Empty;
    public Guest? Guest { get; set; }
}

public class WaitingListEntry
{
    [StringLength(16)]
    public string Id { get; set; } = string.Empty;

    [Required]
    public string MemberId { get; set; } = string.Empty;
    public ApplicationUser? Member { get; set; }

    [StringLength(16)]
    public string FacilityId { get; set; } = string.Empty;
    public Facility? Facility { get; set; }

    public DateTime DesiredStartUtc { get; set; }
    public DateTime DesiredEndUtc { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public bool IsNotified { get; set; }
}
