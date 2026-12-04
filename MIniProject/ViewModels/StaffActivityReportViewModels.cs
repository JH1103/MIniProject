using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace MIniProject.ViewModels;

/// <summary>
/// Every staff / admin action the Activity audit can show and filter on. This enum is the single list the
/// Action filter, the table labels and the PDF export are built from (see <c>StaffActivityActions</c>).
/// Except for the three record-backed actions, the member name is the <c>AuditLog.Action</c> value written
/// when the action happens. Add a new action here (with a <see cref="DisplayAttribute"/> label and group)
/// and log it with the same name; it then appears in the filter automatically. Never rename or renumber
/// existing members: stored audit rows and bookmarked filter URLs depend on them.
/// </summary>
public enum StaffActivityActionType
{
    [Display(Name = "All actions")]
    All = 0,

    // Recorded on the check-in / rental rows themselves (actor id + name), not in AuditLogs.
    [Display(Name = "Member checked in", GroupName = "Check-in and equipment")]
    MemberCheckIn = 1,
    [Display(Name = "Equipment pickup confirmed", GroupName = "Check-in and equipment")]
    EquipmentPickup = 2,
    [Display(Name = "Member checked out", GroupName = "Check-in and equipment")]
    MemberCheckOut = 3,

    [Display(Name = "Equipment return confirmed", GroupName = "Check-in and equipment")]
    EquipmentReturned = 10,
    [Display(Name = "Equipment rental edited", GroupName = "Check-in and equipment")]
    EquipmentRentalEdited = 11,
    [Display(Name = "Equipment rental cancelled", GroupName = "Check-in and equipment")]
    EquipmentRentalCancelledByStaff = 12,
    [Display(Name = "Equipment rental marked invalid", GroupName = "Check-in and equipment")]
    EquipmentRentalMarkedInvalid = 13,
    [Display(Name = "Equipment rental deleted", GroupName = "Check-in and equipment")]
    EquipmentRentalDeleted = 14,

    [Display(Name = "Booking approved", GroupName = "Bookings")]
    BookingApproved = 20,
    [Display(Name = "Booking cancelled", GroupName = "Bookings")]
    BookingCancelledByStaff = 21,
    [Display(Name = "Booking deleted", GroupName = "Bookings")]
    BookingDeleted = 22,

    [Display(Name = "Facility status changed", GroupName = "Facilities and inventory")]
    FacilityStatusChanged = 30,
    [Display(Name = "Facility created", GroupName = "Facilities and inventory")]
    FacilityCreated = 31,
    [Display(Name = "Facility updated", GroupName = "Facilities and inventory")]
    FacilityUpdated = 32,
    [Display(Name = "Facility deactivated", GroupName = "Facilities and inventory")]
    FacilitySoftDeleted = 33,
    [Display(Name = "Facility deleted", GroupName = "Facilities and inventory")]
    FacilityDeleted = 34,
    [Display(Name = "Facility block-out added", GroupName = "Facilities and inventory")]
    FacilityBlockOutAdded = 35,
    [Display(Name = "Inventory added", GroupName = "Facilities and inventory")]
    InventoryAdded = 40,
    [Display(Name = "Inventory condition changed", GroupName = "Facilities and inventory")]
    InventoryStatusChanged = 41,
    [Display(Name = "Inventory updated", GroupName = "Facilities and inventory")]
    InventoryUpdated = 42,
    [Display(Name = "Inventory deleted", GroupName = "Facilities and inventory")]
    InventoryDeleted = 43,
    [Display(Name = "Equipment catalog item created", GroupName = "Facilities and inventory")]
    EquipmentCatalogCreated = 50,
    [Display(Name = "Equipment catalog item updated", GroupName = "Facilities and inventory")]
    EquipmentCatalogUpdated = 51,
    [Display(Name = "Equipment catalog item deactivated", GroupName = "Facilities and inventory")]
    EquipmentCatalogDeactivated = 52,
    [Display(Name = "Equipment catalog item deleted", GroupName = "Facilities and inventory")]
    EquipmentCatalogDeleted = 53,

    [Display(Name = "Membership plan created", GroupName = "Members and plans")]
    MembershipPlanCreated = 60,
    [Display(Name = "Membership plan updated", GroupName = "Members and plans")]
    MembershipPlanUpdated = 61,
    [Display(Name = "Membership plan deactivated", GroupName = "Members and plans")]
    MembershipPlanDeactivated = 62,
    [Display(Name = "Membership plan deleted", GroupName = "Members and plans")]
    MembershipPlanDeleted = 63,
    [Display(Name = "Staff account created", GroupName = "Members and plans")]
    StaffCreated = 64,
    [Display(Name = "Member status updated", GroupName = "Members and plans")]
    MemberStatusUpdated = 65,
    [Display(Name = "Member deactivated", GroupName = "Members and plans")]
    MemberDeactivated = 66,
    [Display(Name = "Subscription cancelled", GroupName = "Members and plans")]
    SubscriptionCancelled = 67,
    [Display(Name = "Subscription deleted", GroupName = "Members and plans")]
    SubscriptionDeleted = 68,

    [Display(Name = "Refund approved", GroupName = "Payments and settings")]
    RefundApproved = 70,
    [Display(Name = "Refund rejected", GroupName = "Payments and settings")]
    RefundRejected = 71,
    [Display(Name = "System setting updated", GroupName = "Payments and settings")]
    SystemSettingUpdated = 72
}

public class StaffActivityFilterViewModel
{
    [DataType(DataType.Date)]
    [Display(Name = "From")]
    public DateTime? FromDate { get; set; }

    [DataType(DataType.Date)]
    [Display(Name = "To")]
    public DateTime? ToDate { get; set; }

    [Display(Name = "Staff / admin")]
    public string? StaffUserId { get; set; }

    [Display(Name = "Member")]
    public string? MemberQuery { get; set; }

    [Display(Name = "Action type")]
    public StaffActivityActionType ActionType { get; set; } = StaffActivityActionType.All;

    public List<SelectListItem> StaffOptions { get; set; } = [];
}

public class StaffActivityRowViewModel
{
    public DateTime OccurredAtUtc { get; set; }
    public string ActionType { get; set; } = string.Empty;
    public string ActionTypeKey { get; set; } = string.Empty;
    public string StaffUserId { get; set; } = string.Empty;
    public string StaffName { get; set; } = string.Empty;
    public string MemberName { get; set; } = string.Empty;
    public string? MemberId { get; set; }
    public string Reference { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
}

public class StaffActivityReportViewModel
{
    public StaffActivityFilterViewModel Filter { get; set; } = new();
    public List<StaffActivityRowViewModel> Rows { get; set; } = [];
    public int TotalCount => Rows.Count;
    public int MemberCheckInCount { get; set; }
    public int EquipmentPickupCount { get; set; }
}
