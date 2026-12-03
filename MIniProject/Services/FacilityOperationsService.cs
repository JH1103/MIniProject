using Microsoft.EntityFrameworkCore;
using MIniProject.Data;
using MIniProject.Models;

namespace MIniProject.Services;

/// <summary>
/// Facility and inventory operations shared by Administrators and Staff:
/// adding inventory, changing inventory condition and changing facility status.
/// </summary>
public class FacilityOperationsService
{
    private readonly ApplicationDbContext _db;

    public FacilityOperationsService(ApplicationDbContext db)
    {
        _db = db;
    }

    public async Task<(bool Ok, string Message)> SetFacilityStatusAsync(string id, FacilityStatus status, string? actorUserId)
    {
        if (!Enum.IsDefined(status))
        {
            return (false, "Select a valid facility status.");
        }

        var facility = await _db.Facilities.FirstOrDefaultAsync(f => f.Id == id);
        if (facility is null)
        {
            return (false, "Facility not found.");
        }

        facility.Status = status;
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = actorUserId,
            Action = "FacilityStatusChanged",
            Entity = $"Facility:{facility.Id}",
            Details = $"{facility.Name} → {status}"
        });
        await _db.SaveChangesAsync();
        return (true, $"{facility.Name} marked as {status}.");
    }

    public async Task<(bool Ok, string Message)> AddInventoryAsync(
        string facilityId,
        string? name,
        int quantity,
        InventoryCondition condition,
        string? notes,
        string? actorUserId)
    {
        var facility = await _db.Facilities.FirstOrDefaultAsync(f => f.Id == facilityId);
        if (facility is null)
        {
            return (false, "Facility not found.");
        }

        var catalogName = await ResolveCatalogEquipmentNameAsync(name);
        if (catalogName is null || quantity < 0)
        {
            return (false, catalogName is null
                ? "Select equipment from the catalog. Use + Add equipment on the facility registry to create catalog items first."
                : "Quantity cannot be negative.");
        }

        if (!Enum.IsDefined(condition))
        {
            return (false, "Select a valid condition.");
        }

        var alreadyLinked = await _db.InventoryItems.AnyAsync(i =>
            i.FacilityId == facilityId && i.Name.ToLower() == catalogName.ToLower());
        if (alreadyLinked)
        {
            return (false, $"“{catalogName}” is already linked to this facility. Update the existing inventory row instead.");
        }

        _db.InventoryItems.Add(new InventoryItem
        {
            FacilityId = facilityId,
            Name = catalogName,
            Quantity = quantity,
            Condition = condition,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim()
        });
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = actorUserId,
            Action = "InventoryAdded",
            Entity = $"Facility:{facilityId}",
            Details = $"{catalogName} × {quantity} · {condition}"
        });
        await _db.SaveChangesAsync();
        return (true, "Inventory item added from equipment catalog.");
    }

    public async Task<(bool Ok, string Message, string? FacilityId)> UpdateInventoryConditionAsync(
        string id,
        InventoryCondition condition,
        string? actorUserId)
    {
        var item = await _db.InventoryItems.FirstOrDefaultAsync(i => i.Id == id);
        if (item is null)
        {
            return (false, "Inventory item not found.", null);
        }

        if (!Enum.IsDefined(condition))
        {
            return (false, "Select a valid condition.", item.FacilityId);
        }

        var previous = item.Condition;
        if (previous == condition)
        {
            return (true, $"“{item.Name}” is already {condition}.", item.FacilityId);
        }

        item.Condition = condition;
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = actorUserId,
            Action = "InventoryStatusChanged",
            Entity = $"InventoryItem:{item.Id}",
            Details = $"{item.Name} · {previous} → {condition}"
        });
        await _db.SaveChangesAsync();
        return (true, $"“{item.Name}” marked as {condition}.", item.FacilityId);
    }

    public async Task<string?> ResolveCatalogEquipmentNameAsync(string? name, bool allowInactive = false)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var trimmed = name.Trim();
        var match = await _db.EquipmentCatalogEntries.FirstOrDefaultAsync(e =>
            e.Name.ToLower() == trimmed.ToLower());
        if (match is null)
        {
            return null;
        }

        if (!match.IsActive && !allowInactive)
        {
            return null;
        }

        return match.Name;
    }

    public async Task<List<string>> GetActiveEquipmentCatalogNamesAsync() =>
        await _db.EquipmentCatalogEntries
            .Where(e => e.IsActive)
            .OrderBy(e => e.Name)
            .Select(e => e.Name)
            .ToListAsync();
}
