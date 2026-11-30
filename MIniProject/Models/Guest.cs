using System.ComponentModel.DataAnnotations;

namespace MIniProject.Models;

public class Guest
{
    [StringLength(16)]
    public string Id { get; set; } = string.Empty;

    [Required, StringLength(120)]
    public string FullName { get; set; } = string.Empty;

    [StringLength(50)]
    public string? IdentificationNumber { get; set; }

    [StringLength(30)]
    public string? Phone { get; set; }

    [EmailAddress, StringLength(120)]
    public string? Email { get; set; }

    [Required]
    public string HostMemberId { get; set; } = string.Empty;
    public ApplicationUser? HostMember { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<VisitorPass> Passes { get; set; } = new List<VisitorPass>();
    public ICollection<BookingGuest> BookingGuests { get; set; } = new List<BookingGuest>();
}

public class VisitorPass
{
    [StringLength(16)]
    public string Id { get; set; } = string.Empty;

    [StringLength(16)]
    public string GuestId { get; set; } = string.Empty;
    public Guest? Guest { get; set; }

    [StringLength(16)]
    public string? BookingId { get; set; }
    public Booking? Booking { get; set; }

    [Required, StringLength(64)]
    public string PassCode { get; set; } = string.Empty;

    public DateTime ValidFrom { get; set; }
    public DateTime ValidTo { get; set; }

    public bool IsRevoked { get; set; }

    public ICollection<CheckInRecord> CheckIns { get; set; } = new List<CheckInRecord>();
}

public class CheckInRecord
{
    [StringLength(16)]
    public string Id { get; set; } = string.Empty;

    [StringLength(16)]
    public string VisitorPassId { get; set; } = string.Empty;
    public VisitorPass? VisitorPass { get; set; }

    public DateTime CheckedInAt { get; set; }
    public DateTime? CheckedOutAt { get; set; }

    public ClearanceStatus Status { get; set; } = ClearanceStatus.CheckedIn;

    public string? CheckedInByUserId { get; set; }

    [StringLength(100)]
    public string? CheckedInByName { get; set; }

    public string? CheckedOutByUserId { get; set; }

    [StringLength(100)]
    public string? CheckedOutByName { get; set; }
}

/// <summary>Front-desk check-in for members using their digital membership QR.</summary>
public class MemberCheckIn
{
    [StringLength(16)]
    public string Id { get; set; } = string.Empty;

    [Required]
    public string MemberId { get; set; } = string.Empty;
    public ApplicationUser? Member { get; set; }

    [StringLength(16)]
    public string? BookingId { get; set; }
    public Booking? Booking { get; set; }

    [StringLength(16)]
    public string? FacilityId { get; set; }
    public Facility? Facility { get; set; }

    public DateTime CheckedInAt { get; set; }
    public DateTime? CheckedOutAt { get; set; }

    public ClearanceStatus Status { get; set; } = ClearanceStatus.CheckedIn;

    public string? CheckedInByUserId { get; set; }

    [StringLength(100)]
    public string? CheckedInByName { get; set; }

    public string? CheckedOutByUserId { get; set; }

    [StringLength(100)]
    public string? CheckedOutByName { get; set; }
}
