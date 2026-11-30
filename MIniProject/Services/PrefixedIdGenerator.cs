using Microsoft.EntityFrameworkCore;
using MIniProject.Data;
using MIniProject.Models;

namespace MIniProject.Services;

/// <summary>
/// Allocates next PREFIX#### codes by scanning existing Ids for the highest numeric suffix.
/// </summary>
public class PrefixedIdGenerator
{
    private readonly ApplicationDbContext _db;
    private readonly Dictionary<string, int> _nextByPrefix = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public PrefixedIdGenerator(ApplicationDbContext db)
    {
        _db = db;
    }

    public async Task<string> NextAsync(string prefix, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);

        await EnsureSeededAsync(prefix, ct);

        lock (_gate)
        {
            var next = _nextByPrefix[prefix];
            _nextByPrefix[prefix] = next + 1;
            return EntityCodePrefixes.Format(prefix, next);
        }
    }

    public string Next(string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);

        EnsureSeeded(prefix);

        lock (_gate)
        {
            var next = _nextByPrefix[prefix];
            _nextByPrefix[prefix] = next + 1;
            return EntityCodePrefixes.Format(prefix, next);
        }
    }

    /// <summary>
    /// Assigns Ids to added entities that still have an empty Id before SaveChanges.
    /// </summary>
    public void AssignMissingIds(ApplicationDbContext db)
    {
        foreach (var entry in db.ChangeTracker.Entries().Where(e => e.State == EntityState.Added))
        {
            switch (entry.Entity)
            {
                case Facility e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.Facility);
                    break;
                case Booking e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.Booking);
                    break;
                case EquipmentCatalogEntry e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.Equipment);
                    break;
                case InventoryItem e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.InventoryItem);
                    break;
                case EquipmentRental e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.EquipmentRental);
                    break;
                case Guest e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.Guest);
                    break;
                case MembershipPlan e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.MembershipPlan);
                    break;
                case Subscription e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.Subscription);
                    break;
                case Invoice e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.Invoice);
                    break;
                case PaymentTransaction e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.PaymentTransaction);
                    break;
                case RefundRequest e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.RefundRequest);
                    break;
                case VisitorPass e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.VisitorPass);
                    break;
                case CheckInRecord e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.CheckInRecord);
                    break;
                case MemberCheckIn e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.MemberCheckIn);
                    break;
                case WaitingListEntry e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.WaitingListEntry);
                    break;
                case BookingGuest e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.BookingGuest);
                    break;
                case FacilityBlockOut e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.FacilityBlockOut);
                    break;
                case AuditLog e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.AuditLog);
                    break;
                case Announcement e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.Announcement);
                    break;
                case SystemSetting e when string.IsNullOrWhiteSpace(e.Id):
                    e.Id = Next(EntityCodePrefixes.SystemSetting);
                    break;
            }
        }
    }

    public async Task<string> NextForRoleAsync(string role, CancellationToken ct = default)
    {
        var prefix = role switch
        {
            AppRoles.Administrator => EntityCodePrefixes.Administrator,
            AppRoles.Staff => EntityCodePrefixes.Staff,
            _ => EntityCodePrefixes.Member
        };

        // AspNetUsers share one Id space per role prefix; scan Users with that prefix.
        await EnsureUserSeededAsync(prefix, ct);
        lock (_gate)
        {
            var next = _nextByPrefix[prefix];
            _nextByPrefix[prefix] = next + 1;
            return EntityCodePrefixes.Format(prefix, next);
        }
    }

    private async Task EnsureSeededAsync(string prefix, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_nextByPrefix.ContainsKey(prefix))
            {
                return;
            }
        }

        var max = await LoadMaxAsync(prefix, ct);
        lock (_gate)
        {
            if (!_nextByPrefix.ContainsKey(prefix))
            {
                _nextByPrefix[prefix] = max + 1;
            }
        }
    }

    private void EnsureSeeded(string prefix)
    {
        lock (_gate)
        {
            if (_nextByPrefix.ContainsKey(prefix))
            {
                return;
            }
        }

        var max = LoadMax(prefix);
        lock (_gate)
        {
            if (!_nextByPrefix.ContainsKey(prefix))
            {
                _nextByPrefix[prefix] = max + 1;
            }
        }
    }

    private async Task EnsureUserSeededAsync(string prefix, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_nextByPrefix.ContainsKey(prefix))
            {
                return;
            }
        }

        var ids = await _db.Users
            .Select(u => u.Id)
            .Where(id => id.StartsWith(prefix))
            .ToListAsync(ct);

        var max = MaxSuffix(ids, prefix);
        lock (_gate)
        {
            if (!_nextByPrefix.ContainsKey(prefix))
            {
                _nextByPrefix[prefix] = max + 1;
            }
        }
    }

    private async Task<int> LoadMaxAsync(string prefix, CancellationToken ct)
    {
        var ids = await QueryIds(prefix).ToListAsync(ct);
        return MaxSuffix(ids, prefix);
    }

    private int LoadMax(string prefix)
    {
        var ids = QueryIds(prefix).ToList();
        return MaxSuffix(ids, prefix);
    }

    private IQueryable<string> QueryIds(string prefix) =>
        prefix switch
        {
            EntityCodePrefixes.Facility => _db.Facilities.Select(e => e.Id),
            EntityCodePrefixes.Booking => _db.Bookings.Select(e => e.Id),
            EntityCodePrefixes.Equipment => _db.EquipmentCatalogEntries.Select(e => e.Id),
            EntityCodePrefixes.InventoryItem => _db.InventoryItems.Select(e => e.Id),
            EntityCodePrefixes.EquipmentRental => _db.EquipmentRentals.Select(e => e.Id),
            EntityCodePrefixes.Guest => _db.Guests.Select(e => e.Id),
            EntityCodePrefixes.MembershipPlan => _db.MembershipPlans.Select(e => e.Id),
            EntityCodePrefixes.Subscription => _db.Subscriptions.Select(e => e.Id),
            EntityCodePrefixes.Invoice => _db.Invoices.Select(e => e.Id),
            EntityCodePrefixes.PaymentTransaction => _db.PaymentTransactions.Select(e => e.Id),
            EntityCodePrefixes.RefundRequest => _db.RefundRequests.Select(e => e.Id),
            EntityCodePrefixes.VisitorPass => _db.VisitorPasses.Select(e => e.Id),
            EntityCodePrefixes.CheckInRecord => _db.CheckInRecords.Select(e => e.Id),
            EntityCodePrefixes.MemberCheckIn => _db.MemberCheckIns.Select(e => e.Id),
            EntityCodePrefixes.WaitingListEntry => _db.WaitingListEntries.Select(e => e.Id),
            EntityCodePrefixes.BookingGuest => _db.BookingGuests.Select(e => e.Id),
            EntityCodePrefixes.FacilityBlockOut => _db.FacilityBlockOuts.Select(e => e.Id),
            EntityCodePrefixes.AuditLog => _db.AuditLogs.Select(e => e.Id),
            EntityCodePrefixes.Announcement => _db.Announcements.Select(e => e.Id),
            EntityCodePrefixes.SystemSetting => _db.SystemSettings.Select(e => e.Id),
            _ => throw new ArgumentOutOfRangeException(nameof(prefix), prefix, "Unknown entity prefix.")
        };

    private static int MaxSuffix(IEnumerable<string> ids, string prefix)
    {
        var max = 0;
        foreach (var id in ids)
        {
            if (EntityCodePrefixes.TryParseNumber(id, prefix, out var n) && n > max)
            {
                max = n;
            }
        }

        return max;
    }
}
