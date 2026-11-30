namespace MIniProject.Services;

/// <summary>
/// Single-letter prefixes for human-readable primary keys (e.g. M0001, F0001).
/// </summary>
public static class EntityCodePrefixes
{
    public const int NumericWidth = 4;

    // People (AspNetUsers Id assigned by role at create time)
    public const string Member = "M";
    public const string Staff = "S";
    public const string Administrator = "A";

    // Core domain
    public const string Facility = "F";
    public const string Booking = "B";
    public const string Equipment = "E";          // EquipmentCatalogEntry
    public const string InventoryItem = "I";
    public const string EquipmentRental = "R";
    public const string Guest = "G";
    public const string MembershipPlan = "P";
    public const string Subscription = "U";       // S taken by Staff
    public const string Invoice = "N";            // I taken by Inventory
    public const string PaymentTransaction = "T";
    public const string RefundRequest = "Q";
    public const string VisitorPass = "V";
    public const string CheckInRecord = "C";
    public const string MemberCheckIn = "H";
    public const string WaitingListEntry = "W";
    public const string BookingGuest = "K";
    public const string FacilityBlockOut = "D";
    public const string AuditLog = "L";
    public const string Announcement = "O";
    public const string SystemSetting = "Y";

    /// <summary>Letter map for docs / PR description.</summary>
    public static IReadOnlyDictionary<string, string> LetterMap { get; } =
        new Dictionary<string, string>
        {
            [Administrator] = "Administrator (AspNetUsers)",
            [Member] = "Member (AspNetUsers)",
            [Staff] = "Staff (AspNetUsers)",
            [Facility] = "Facility",
            [Booking] = "Booking",
            [Equipment] = "EquipmentCatalogEntry",
            [InventoryItem] = "InventoryItem",
            [EquipmentRental] = "EquipmentRental",
            [Guest] = "Guest",
            [MembershipPlan] = "MembershipPlan",
            [Subscription] = "Subscription",
            [Invoice] = "Invoice",
            [PaymentTransaction] = "PaymentTransaction",
            [RefundRequest] = "RefundRequest",
            [VisitorPass] = "VisitorPass",
            [CheckInRecord] = "CheckInRecord",
            [MemberCheckIn] = "MemberCheckIn",
            [WaitingListEntry] = "WaitingListEntry",
            [BookingGuest] = "BookingGuest",
            [FacilityBlockOut] = "FacilityBlockOut",
            [AuditLog] = "AuditLog",
            [Announcement] = "Announcement",
            [SystemSetting] = "SystemSetting",
        };

    public static string Format(string prefix, int number) =>
        $"{prefix}{number.ToString().PadLeft(NumericWidth, '0')}";

    public static bool TryParseNumber(string? id, string prefix, out int number)
    {
        number = 0;
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(prefix))
        {
            return false;
        }

        var trimmed = id.Trim();
        if (!trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var suffix = trimmed[prefix.Length..];
        return int.TryParse(suffix, out number) && number > 0;
    }
}
