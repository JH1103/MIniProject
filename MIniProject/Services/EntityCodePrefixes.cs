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
    public const string MemberCheckIn = "H";
    public const string WaitingListEntry = "W";
    public const string FacilityBlockOut = "D";
    public const string AuditLog = "L";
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
            [MemberCheckIn] = "MemberCheckIn",
            [WaitingListEntry] = "WaitingListEntry",
            [FacilityBlockOut] = "FacilityBlockOut",
            [AuditLog] = "AuditLog",
            [SystemSetting] = "SystemSetting",
        };

    /// <summary>
    /// Formats PREFIX + zero-padded number (min <see cref="NumericWidth"/> digits).
    /// Values above 9999 widen automatically (e.g. F10000).
    /// </summary>
    public static string Format(string prefix, int number)
    {
        if (number < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(number), number, "Prefixed IDs start at 1.");
        }

        var digits = number.ToString();
        if (digits.Length < NumericWidth)
        {
            digits = digits.PadLeft(NumericWidth, '0');
        }

        return prefix + digits;
    }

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
