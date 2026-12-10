namespace MIniProject.Services;

/// <summary>
/// Runs membership expiry once at startup, then about once per day.
/// No configuration required — delay is a fixed 24 hours after each run.
/// </summary>
public sealed class MembershipExpiryHostedService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MembershipExpiryHostedService> _logger;

    public MembershipExpiryHostedService(
        IServiceScopeFactory scopeFactory,
        ILogger<MembershipExpiryHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Startup pass so long-running hosts catch up without waiting a day.
        await RunOnceSafeAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            await RunOnceSafeAsync(stoppingToken);
        }
    }

    private async Task RunOnceSafeAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var expiry = scope.ServiceProvider.GetRequiredService<MembershipExpiryService>();
            var count = await expiry.ExpirePastDueSubscriptionsAsync(ct);
            if (count > 0)
            {
                _logger.LogInformation("Membership expiry pass completed; {Count} subscription(s) expired.", count);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            // Keep the host alive; lazy GetActiveSubscriptionAsync still corrects per member.
            _logger.LogError(ex, "Membership expiry pass failed.");
        }
    }
}
