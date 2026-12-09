using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MIniProject.Data;
using MIniProject.Models;

namespace MIniProject.Services;

public sealed class GlobalSearchResult
{
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty;
}

public sealed class GlobalSearchResponse
{
    public bool Ok { get; init; }
    public string? Error { get; init; }
    public string Query { get; init; } = string.Empty;
    public IReadOnlyList<GlobalSearchResult> Results { get; init; } = Array.Empty<GlobalSearchResult>();
}

/// <summary>
/// Role-scoped lookup for the shared page search bar (IDs like B0001 / F0001 and name matches).
/// </summary>
public class GlobalSearchService
{
    public const int MaxQueryLength = 80;
    public const int MaxResults = 12;

    private static readonly Regex PrefixedIdPattern = new(
        @"^[A-Za-z]\d{1,8}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex HasAlphanumeric = new(
        @"[A-Za-z0-9]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly ApplicationDbContext _db;
    private readonly UserManager<ApplicationUser> _userManager;

    public GlobalSearchService(ApplicationDbContext db, UserManager<ApplicationUser> userManager)
    {
        _db = db;
        _userManager = userManager;
    }

    public static string? ValidateQuery(string? raw, out string query)
    {
        query = (raw ?? string.Empty).Trim();
        if (query.Length == 0)
        {
            return null;
        }

        if (query.Length > MaxQueryLength)
        {
            return $"Invalid search: query is too long (max {MaxQueryLength} characters).";
        }

        if (!HasAlphanumeric.IsMatch(query))
        {
            return "Invalid search: enter letters, numbers, or an ID like B0001.";
        }

        return null;
    }

    public async Task<GlobalSearchResponse> SearchAsync(
        System.Security.Claims.ClaimsPrincipal user,
        string? rawQuery,
        CancellationToken cancellationToken = default)
    {
        var validationError = ValidateQuery(rawQuery, out var query);
        if (validationError is not null)
        {
            return new GlobalSearchResponse
            {
                Ok = false,
                Error = validationError,
                Query = query
            };
        }

        if (query.Length == 0)
        {
            return new GlobalSearchResponse { Ok = true, Query = query };
        }

        if (user.Identity?.IsAuthenticated != true)
        {
            return new GlobalSearchResponse
            {
                Ok = false,
                Error = "Sign in to search.",
                Query = query
            };
        }

        var isAdmin = user.IsInRole(AppRoles.Administrator);
        var isStaff = user.IsInRole(AppRoles.Staff) || isAdmin;
        var isMember = user.IsInRole(AppRoles.Member);

        var appUser = await _userManager.GetUserAsync(user);
        var userId = appUser?.Id;

        var results = new List<GlobalSearchResult>();
        var needle = query.ToLowerInvariant();
        var looksLikeId = PrefixedIdPattern.IsMatch(query);

        // Static destinations (pages) first for short queries / name hits.
        AddPageHits(results, needle, isAdmin, isStaff, isMember);

        if (isMember && !isStaff && userId is not null)
        {
            await AddMemberScopedAsync(results, userId, needle, looksLikeId, query, cancellationToken);
        }

        if (isStaff)
        {
            await AddStaffScopedAsync(results, needle, looksLikeId, query, isAdmin, cancellationToken);
        }

        // Deduplicate by URL, keep first (higher priority) hits.
        var deduped = results
            .GroupBy(r => r.Url, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Take(MaxResults)
            .ToList();

        if (deduped.Count == 0)
        {
            return new GlobalSearchResponse
            {
                Ok = false,
                Error = $"No results found for '{query}'.",
                Query = query,
                Results = Array.Empty<GlobalSearchResult>()
            };
        }

        return new GlobalSearchResponse
        {
            Ok = true,
            Query = query,
            Results = deduped
        };
    }

    private static void AddPageHits(
        List<GlobalSearchResult> results,
        string needle,
        bool isAdmin,
        bool isStaff,
        bool isMember)
    {
        void Add(string title, string subtitle, string url, params string[] keywords)
        {
            if (keywords.Any(k => k.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                                  needle.Contains(k, StringComparison.OrdinalIgnoreCase) ||
                                  title.Contains(needle, StringComparison.OrdinalIgnoreCase)))
            {
                results.Add(new GlobalSearchResult
                {
                    Title = title,
                    Subtitle = subtitle,
                    Url = url,
                    Kind = "Page"
                });
            }
        }

        if (isMember && !isAdmin)
        {
            Add("My Dashboard", "Member home", "/Member/Dashboard", "dashboard", "member", "bookings");
            Add("Membership", "Manage your plan", "/Membership/Manage", "membership", "plan", "subscribe");
            Add("Facilities", "Browse and book", "/Facilities", "facilities", "book", "court");
            Add("Equipment rentals", "Your rentals", "/EquipmentRentals", "equipment", "rental", "rent");
            Add("Invoices & payments", "Payment history", "/Payments/History", "invoice", "payment", "pay", "refund");
        }

        if (isStaff)
        {
            Add("Staff home", "Check-in and operations", "/", "staff", "check-in", "checkin", "ops");
            Add("Staff membership", "Plans and subscriptions", "/Staff/Membership", "membership", "plan", "subscription");
            Add("Facility inventory", "Stock and condition", "/Staff/Inventory", "inventory", "stock", "equipment");
            Add("Equipment rentals", "Pickup and returns", "/EquipmentRentals", "equipment", "rental");
            Add("Invoices & payments", "Clubhouse invoices", "/Payments/History", "invoice", "payment", "refund");
        }

        if (isAdmin)
        {
            Add("Admin governance", "Facilities, members, bookings", "/Admin", "admin", "governance", "audit");
            Add("Reports & analytics", "Module reports", "/Reports", "reports", "analytics");
            Add("Activity audit", "Staff activity report", "/Reports/StaffActivity", "activity", "audit");
            Add("Facilities catalogue", "View facilities", "/Facilities", "facilities");
            Add("Membership plans", "View plans", "/Membership/Plans", "membership", "plans");
        }
    }

    private async Task AddMemberScopedAsync(
        List<GlobalSearchResult> results,
        string userId,
        string needle,
        bool looksLikeId,
        string raw,
        CancellationToken ct)
    {
        var bookings = await _db.Bookings.AsNoTracking()
            .Include(b => b.Facility)
            .Where(b => b.MemberId == userId)
            .Where(b => b.Id.ToLower().Contains(needle) ||
                        (b.Facility != null && b.Facility.Name.ToLower().Contains(needle)))
            .OrderByDescending(b => b.StartUtc)
            .Take(6)
            .ToListAsync(ct);

        foreach (var b in bookings)
        {
            results.Add(new GlobalSearchResult
            {
                Title = $"Booking {b.Id}",
                Subtitle = $"{BookingUnitDisplay.FormatWithFacility(b)} · {b.Status}",
                Url = $"/Bookings/Details/{b.Id}",
                Kind = "Booking"
            });
        }

        var rentals = await _db.EquipmentRentals.AsNoTracking()
            .Include(r => r.InventoryItem)
            .Where(r => r.MemberId == userId)
            .Where(r => r.Id.ToLower().Contains(needle) ||
                        (r.InventoryItem != null && r.InventoryItem.Name.ToLower().Contains(needle)))
            .OrderByDescending(r => r.StartUtc)
            .Take(6)
            .ToListAsync(ct);

        foreach (var r in rentals)
        {
            results.Add(new GlobalSearchResult
            {
                Title = $"Rental {r.Id}",
                Subtitle = $"{r.InventoryItem?.Name} · {r.Status}",
                Url = $"/EquipmentRentals/Details/{r.Id}",
                Kind = "Rental"
            });
        }

        var invoices = await _db.Invoices.AsNoTracking()
            .Where(i => i.UserId == userId)
            .Where(i => i.Id.ToLower().Contains(needle) ||
                        i.InvoiceNumber.ToLower().Contains(needle) ||
                        i.Description.ToLower().Contains(needle))
            .OrderByDescending(i => i.IssuedAt)
            .Take(6)
            .ToListAsync(ct);

        foreach (var i in invoices)
        {
            var url = i.Status == InvoiceStatus.Unpaid || i.Status == InvoiceStatus.Overdue
                ? $"/Payments/Pay/{i.Id}"
                : "/Payments/History";
            results.Add(new GlobalSearchResult
            {
                Title = $"Invoice {i.InvoiceNumber}",
                Subtitle = $"{i.Description} · {i.Status}",
                Url = url,
                Kind = "Invoice"
            });
        }

        // Facilities catalogue is visible to members.
        await AddFacilitiesAsync(results, needle, facility => $"/Facilities/Details/{facility.Id}", ct);

        var plans = await _db.MembershipPlans.AsNoTracking()
            .Where(p => p.IsActive)
            .Where(p => p.Id.ToLower().Contains(needle) || p.Name.ToLower().Contains(needle))
            .Take(4)
            .ToListAsync(ct);

        foreach (var p in plans)
        {
            results.Add(new GlobalSearchResult
            {
                Title = $"Plan {p.Name}",
                Subtitle = p.Id,
                Url = "/Membership/Plans",
                Kind = "Plan"
            });
        }

        if (looksLikeId && results.Count == 0)
        {
            // Exact ID misses stay as "no results" — do not probe other members' rows.
            _ = raw;
        }
    }

    private async Task AddStaffScopedAsync(
        List<GlobalSearchResult> results,
        string needle,
        bool looksLikeId,
        string raw,
        bool isAdmin,
        CancellationToken ct)
    {
        await AddFacilitiesAsync(
            results,
            needle,
            facility => isAdmin
                ? $"/Facilities/Details/{facility.Id}"
                : $"/Staff/Inventory?facilityId={facility.Id}",
            ct);

        var bookings = await _db.Bookings.AsNoTracking()
            .Include(b => b.Facility)
            .Include(b => b.Member)
            .Where(b => b.Id.ToLower().Contains(needle) ||
                        (b.Facility != null && b.Facility.Name.ToLower().Contains(needle)) ||
                        (b.Member != null && (
                            b.Member.FullName.ToLower().Contains(needle) ||
                            (b.Member.Email != null && b.Member.Email.ToLower().Contains(needle)) ||
                            b.Member.Id.ToLower().Contains(needle))))
            .OrderByDescending(b => b.StartUtc)
            .Take(8)
            .ToListAsync(ct);

        foreach (var b in bookings)
        {
            results.Add(new GlobalSearchResult
            {
                Title = $"Booking {b.Id}",
                Subtitle = $"{BookingUnitDisplay.FormatWithFacility(b)} · {b.Member?.FullName} · {b.Status}",
                Url = $"/Bookings/Details/{b.Id}",
                Kind = "Booking"
            });
        }

        var rentals = await _db.EquipmentRentals.AsNoTracking()
            .Include(r => r.InventoryItem)
            .Include(r => r.Member)
            .Where(r => r.Id.ToLower().Contains(needle) ||
                        (r.InventoryItem != null && r.InventoryItem.Name.ToLower().Contains(needle)) ||
                        (r.Member != null && r.Member.FullName.ToLower().Contains(needle)))
            .OrderByDescending(r => r.StartUtc)
            .Take(8)
            .ToListAsync(ct);

        foreach (var r in rentals)
        {
            results.Add(new GlobalSearchResult
            {
                Title = $"Rental {r.Id}",
                Subtitle = $"{r.InventoryItem?.Name} · {r.Member?.FullName}",
                Url = $"/EquipmentRentals/Details/{r.Id}",
                Kind = "Rental"
            });
        }

        var members = await _userManager.GetUsersInRoleAsync(AppRoles.Member);
        foreach (var m in members
                     .Where(m => m.Id.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                                 (!string.IsNullOrEmpty(m.FullName) && m.FullName.Contains(needle, StringComparison.OrdinalIgnoreCase)) ||
                                 (!string.IsNullOrEmpty(m.Email) && m.Email.Contains(needle, StringComparison.OrdinalIgnoreCase)))
                     .Take(6))
        {
            var url = isAdmin
                ? $"/Admin/EditMember/{m.Id}"
                : "/Staff/Membership";
            results.Add(new GlobalSearchResult
            {
                Title = m.FullName,
                Subtitle = $"{m.Id} · {m.Email}",
                Url = url,
                Kind = "Member"
            });
        }

        var invoices = await _db.Invoices.AsNoTracking()
            .Include(i => i.User)
            .Where(i => i.Id.ToLower().Contains(needle) ||
                        i.InvoiceNumber.ToLower().Contains(needle) ||
                        i.Description.ToLower().Contains(needle) ||
                        (i.User != null && i.User.FullName.ToLower().Contains(needle)))
            .OrderByDescending(i => i.IssuedAt)
            .Take(6)
            .ToListAsync(ct);

        foreach (var i in invoices)
        {
            results.Add(new GlobalSearchResult
            {
                Title = $"Invoice {i.InvoiceNumber}",
                Subtitle = $"{i.User?.FullName} · {i.Status}",
                Url = $"/Payments/Pay/{i.Id}",
                Kind = "Invoice"
            });
        }

        var plans = await _db.MembershipPlans.AsNoTracking()
            .Where(p => p.Id.ToLower().Contains(needle) || p.Name.ToLower().Contains(needle))
            .Take(4)
            .ToListAsync(ct);

        foreach (var p in plans)
        {
            results.Add(new GlobalSearchResult
            {
                Title = $"Plan {p.Name}",
                Subtitle = p.Id,
                Url = isAdmin ? $"/Admin/EditPlan/{p.Id}" : "/Staff/Membership",
                Kind = "Plan"
            });
        }

        var inventory = await _db.InventoryItems.AsNoTracking()
            .Include(i => i.Facility)
            .Where(i => i.Id.ToLower().Contains(needle) ||
                        i.Name.ToLower().Contains(needle) ||
                        (i.Facility != null && i.Facility.Name.ToLower().Contains(needle)))
            .Take(6)
            .ToListAsync(ct);

        foreach (var item in inventory)
        {
            results.Add(new GlobalSearchResult
            {
                Title = item.Name,
                Subtitle = $"{item.Id} · {item.Facility?.Name}",
                Url = $"/Staff/Inventory?facilityId={item.FacilityId}",
                Kind = "Inventory"
            });
        }

        if (isAdmin)
        {
            var equipment = await _db.EquipmentCatalogEntries.AsNoTracking()
                .Where(e => e.Id.ToLower().Contains(needle) || e.Name.ToLower().Contains(needle))
                .Take(4)
                .ToListAsync(ct);

            foreach (var e in equipment)
            {
                results.Add(new GlobalSearchResult
                {
                    Title = $"Equipment {e.Name}",
                    Subtitle = e.Id,
                    Url = $"/Admin/EditEquipment/{e.Id}",
                    Kind = "Equipment"
                });
            }
        }

        _ = looksLikeId;
        _ = raw;
    }

    private async Task AddFacilitiesAsync(
        List<GlobalSearchResult> results,
        string needle,
        Func<Facility, string> urlFor,
        CancellationToken ct)
    {
        var facilities = await _db.Facilities.AsNoTracking()
            .Where(f => f.Id.ToLower().Contains(needle) ||
                        f.Name.ToLower().Contains(needle) ||
                        f.Category.ToLower().Contains(needle))
            .OrderBy(f => f.Name)
            .Take(6)
            .ToListAsync(ct);

        foreach (var f in facilities)
        {
            results.Add(new GlobalSearchResult
            {
                Title = f.Name,
                Subtitle = $"{f.Id} · {f.Category}",
                Url = urlFor(f),
                Kind = "Facility"
            });
        }
    }
}
