using MIniProject.Models;

namespace MIniProject.Services;

public static class BookingUnitDisplay
{
    public static string? Format(Booking booking)
    {
        if (booking.UnitNumber is null or <= 0)
        {
            return null;
        }

        var label = booking.Facility?.UnitLabel;
        if (string.IsNullOrWhiteSpace(label))
        {
            label = "Unit";
        }

        return $"{label} {booking.UnitNumber}";
    }

    public static string FormatWithFacility(Booking booking)
    {
        var unit = Format(booking);
        var name = booking.Facility?.Name ?? "Facility";
        return unit is null ? name : $"{name} · {unit}";
    }
}
