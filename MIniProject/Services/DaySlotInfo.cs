namespace MIniProject.Services;

/// <summary>One bookable window on a facility's day calendar, with capacity-aware availability.</summary>
public class DaySlotInfo
{
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public bool Available { get; set; }
    /// <summary>available | pending | booked | blocked</summary>
    public string State { get; set; } = "available";
    public int Capacity { get; set; }
    public int BookedCount { get; set; }
    public int RemainingPlaces { get; set; }
    public IReadOnlyList<int> TakenUnitNumbers { get; set; } = [];
}
