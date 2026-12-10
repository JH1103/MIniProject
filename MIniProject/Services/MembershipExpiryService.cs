using Microsoft.EntityFrameworkCore;
using MIniProject.Data;
using MIniProject.Models;

namespace MIniProject.Services;

/// <summary>
/// Marks past-due Active subscriptions as Expired and syncs ApplicationUser.MembershipStatus.
/// AutoRenew does not extend the term (no renewal billing path); past-due rows expire either way.
/// </summary>
public class MembershipExpiryService
{
    private readonly ApplicationDbContext _db;
    private readonly ILogger<MembershipExpiryService> _logger;

    public MembershipExpiryService(ApplicationDbContext db, ILogger<MembershipExpiryService> logger)
    {
        _db = db;
        _logger = logger;
    }

    /// <summary>Expire every Active subscription whose EndDate is before today's UTC date.</summary>
    public Task<int> ExpirePastDueSubscriptionsAsync(CancellationToken ct = default) =>
        ExpirePastDueAsync(userId: null, ct);

    /// <summary>Expire past-due Active subscriptions for one member (lazy path).</summary>
    public Task<int> ExpirePastDueForUserAsync(string userId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return ExpirePastDueAsync(userId, ct);
    }

    private async Task<int> ExpirePastDueAsync(string? userId, CancellationToken ct)
    {
        var today = DateTime.UtcNow.Date;
        // EndDate is stored as a calendar date (midnight); compare without .Date for provider translation.
        var query = _db.Subscriptions
            .Where(s => s.Status == MembershipStatus.Active && s.EndDate < today);

        if (userId is not null)
        {
            query = query.Where(s => s.UserId == userId);
        }

        var pastDue = await query.ToListAsync(ct);
        if (pastDue.Count == 0)
        {
            return 0;
        }

        foreach (var subscription in pastDue)
        {
            subscription.Status = MembershipStatus.Expired;
            subscription.AutoRenew = false;
            subscription.CancelledAt ??= DateTime.UtcNow;
        }

        var affectedUserIds = pastDue.Select(s => s.UserId).Distinct().ToList();
        await SyncUserMembershipStatusAsync(affectedUserIds, today, ct);
        await _db.SaveChangesAsync(ct);

        _logger.LogInformation(
            "Expired {Count} past-due subscription(s){Scope}.",
            pastDue.Count,
            userId is null ? string.Empty : $" for user {userId}");

        return pastDue.Count;
    }

    private async Task SyncUserMembershipStatusAsync(
        IReadOnlyCollection<string> userIds,
        DateTime today,
        CancellationToken ct)
    {
        if (userIds.Count == 0)
        {
            return;
        }

        var users = await _db.Users
            .Where(u => userIds.Contains(u.Id))
            .ToListAsync(ct);

        // Projection may still see pre-SaveChanges Active for rows we just marked Expired;
        // EndDate >= today is what distinguishes a still-valid Active term.
        var openSubs = await _db.Subscriptions
            .Where(s => userIds.Contains(s.UserId) &&
                        (s.Status == MembershipStatus.Active || s.Status == MembershipStatus.Suspended))
            .Select(s => new { s.UserId, s.Status, EndDate = s.EndDate.Date })
            .ToListAsync(ct);

        foreach (var user in users)
        {
            var forUser = openSubs.Where(s => s.UserId == user.Id).ToList();
            var hasActive = forUser.Any(s =>
                s.Status == MembershipStatus.Active && s.EndDate >= today);
            if (hasActive)
            {
                user.MembershipStatus = MembershipStatus.Active;
                continue;
            }

            if (forUser.Any(s => s.Status == MembershipStatus.Suspended))
            {
                user.MembershipStatus = MembershipStatus.Suspended;
                continue;
            }

            user.MembershipStatus = MembershipStatus.Expired;
        }
    }
}
