using MIniProject.Models;

namespace MIniProject.Services;

public static class MembershipChangeHelper
{
    public const decimal DowngradeRefundRate = 0.75m;

    public static string DisplayStatus(Subscription subscription)
    {
        // Past EndDate with Status still Active (before expiry sync) should read Inactive.
        if (subscription.Status == MembershipStatus.Active &&
            subscription.EndDate.Date < DateTime.UtcNow.Date)
        {
            return "Inactive";
        }

        return subscription.Status switch
        {
            // Unsubscribed at period end: still usable until EndDate — keep Active for access-aligned UI.
            MembershipStatus.Active when subscription.CancelledAt is not null => "Active",
            MembershipStatus.Active => "Active",
            MembershipStatus.Suspended => "Pending payment",
            MembershipStatus.Expired => "Inactive",
            _ => subscription.Status.ToString()
        };
    }

    public static void DeactivateSubscription(Subscription subscription, DateTime? endDate = null)
    {
        subscription.Status = MembershipStatus.Expired;
        subscription.AutoRenew = false;
        subscription.CancelledAt ??= DateTime.UtcNow;
        if (endDate.HasValue)
        {
            subscription.EndDate = endDate.Value.Date;
        }
    }
}
