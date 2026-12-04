using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Microsoft.AspNetCore.Mvc.Rendering;
using MIniProject.Models;
using MIniProject.ViewModels;

namespace MIniProject.Services;

/// <summary>
/// One place that knows every staff / admin action the Activity audit covers: the Action filter options,
/// friendly labels (page table and PDF) and the <c>AuditLog.Action</c> names that map to each action.
/// Everything is derived from <see cref="StaffActivityActionType"/>, so a new action only has to be added there.
/// </summary>
public static class StaffActivityActions
{
    /// <summary>Actions recorded on MemberCheckIns / EquipmentRentals rows (with actor id and name) instead of AuditLogs.</summary>
    private static readonly HashSet<StaffActivityActionType> RecordBacked =
    [
        StaffActivityActionType.MemberCheckIn,
        StaffActivityActionType.MemberCheckOut,
        StaffActivityActionType.EquipmentPickup
    ];

    private sealed record Info(StaffActivityActionType Type, string Label, string Group);

    private static readonly IReadOnlyList<Info> Catalog = BuildCatalog();

    private static readonly IReadOnlyDictionary<string, StaffActivityActionType> ByAuditName =
        Catalog
            .Where(i => i.Type != StaffActivityActionType.All && !RecordBacked.Contains(i.Type))
            .ToDictionary(i => i.Type.ToString(), i => i.Type, StringComparer.Ordinal);

    private static IReadOnlyList<Info> BuildCatalog()
    {
        var list = new List<Info>();
        foreach (var type in Enum.GetValues<StaffActivityActionType>())
        {
            var display = typeof(StaffActivityActionType)
                .GetField(type.ToString())!
                .GetCustomAttribute<DisplayAttribute>();
            if (string.IsNullOrWhiteSpace(display?.Name))
            {
                throw new InvalidOperationException(
                    $"StaffActivityActionType.{type} needs a [Display(Name = ...)] friendly label.");
            }

            if (type != StaffActivityActionType.All && string.IsNullOrWhiteSpace(display.GroupName))
            {
                throw new InvalidOperationException(
                    $"StaffActivityActionType.{type} needs a [Display(GroupName = ...)] filter group.");
            }

            list.Add(new Info(type, display.Name, display.GroupName ?? string.Empty));
        }

        return list;
    }

    /// <summary>All concrete actions (everything except "All actions"), in declaration order.</summary>
    public static IEnumerable<StaffActivityActionType> AllActions =>
        Catalog.Select(i => i.Type).Where(t => t != StaffActivityActionType.All);

    public static string Label(StaffActivityActionType type) =>
        Catalog.FirstOrDefault(i => i.Type == type)?.Label ?? Humanize(type.ToString());

    /// <summary>Friendly label for a stored <c>AuditLog.Action</c> name; unknown names are shown humanised.</summary>
    public static string LabelForAuditName(string? auditAction) =>
        TryFromAuditName(auditAction, out var type) ? Label(type) : Humanize(auditAction);

    public static bool IsRecordBacked(StaffActivityActionType type) => RecordBacked.Contains(type);

    public static bool TryFromAuditName(string? auditAction, out StaffActivityActionType type)
    {
        if (!string.IsNullOrEmpty(auditAction) && ByAuditName.TryGetValue(auditAction, out type))
        {
            return true;
        }

        type = StaffActivityActionType.All;
        return false;
    }

    /// <summary>The <c>AuditLog.Action</c> names the filter selects: every audit-backed action for "All", otherwise one.</summary>
    public static IReadOnlyCollection<string> AuditNamesFor(StaffActivityActionType filter) =>
        filter == StaffActivityActionType.All
            ? ByAuditName.Keys.ToList()
            : ByAuditName.ContainsKey(filter.ToString()) ? [filter.ToString()] : [];

    /// <summary>Action filter options grouped for an optgroup select; "All actions" first.</summary>
    public static List<SelectListItem> BuildSelectItems(StaffActivityActionType selected)
    {
        var groups = new Dictionary<string, SelectListGroup>(StringComparer.Ordinal);
        var items = new List<SelectListItem>();
        foreach (var info in Catalog)
        {
            SelectListGroup? group = null;
            if (info.Type != StaffActivityActionType.All && !groups.TryGetValue(info.Group, out group))
            {
                group = groups[info.Group] = new SelectListGroup { Name = info.Group };
            }

            items.Add(new SelectListItem(info.Label, ((int)info.Type).ToString())
            {
                Selected = info.Type == selected,
                Group = group
            });
        }

        return items;
    }

    /// <summary>Builds an audit row for a staff / admin action, trimming text to the column limits.</summary>
    public static AuditLog Entry(StaffActivityActionType type, string? actorUserId, string? entity, string? details)
    {
        if (type == StaffActivityActionType.All || IsRecordBacked(type))
        {
            throw new ArgumentException($"{type} is not written to the audit log.", nameof(type));
        }

        return new AuditLog
        {
            UserId = actorUserId,
            Action = type.ToString(),
            Entity = Truncate(entity, 200),
            Details = Truncate(details, 500)
        };
    }

    private static string? Truncate(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..(max - 1)] + "…";

    private static string Humanize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "(unknown action)";
        }

        var chars = new List<char>();
        foreach (var c in name.Trim())
        {
            if (chars.Count > 0 && char.IsUpper(c) && !char.IsUpper(chars[^1]) && chars[^1] != ' ')
            {
                chars.Add(' ');
                chars.Add(char.ToLowerInvariant(c));
            }
            else
            {
                chars.Add(chars.Count == 0 ? char.ToUpperInvariant(c) : c);
            }
        }

        return new string(chars.ToArray());
    }
}
