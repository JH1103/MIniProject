using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MIniProject.Data;
using MIniProject.Models;
using MIniProject.Services;

static async Task<(int success, int fail, List<int?> units)> RunWaveAsync(
    string dbPath,
    string facilityId,
    int parallel,
    Func<int, int?> unitChooser)
{
    var cs = new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();
    await using var keepAlive = new SqliteConnection(cs);
    await keepAlive.OpenAsync();

    var services = new ServiceCollection();
    services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
    services.AddDbContext<ApplicationDbContext>(o => o.UseSqlite(keepAlive));
    services.AddIdentityCore<ApplicationUser>()
        .AddRoles<IdentityRole>()
        .AddEntityFrameworkStores<ApplicationDbContext>();
    services.AddSingleton<IAppEmailSender, NoopEmail>();
    services.AddScoped<BookingNotificationService>();
    services.AddScoped<MembershipExpiryService>();
    services.AddScoped<BookingService>();
    services.AddScoped<PrefixedIdGenerator>();
    await using var sp = services.BuildServiceProvider();

    using (var scope = sp.CreateScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.EnsureCreatedAsync();
        if (!await db.Facilities.AnyAsync())
        {
            await SeedAsync(db);
        }
    }

    var members = new List<string>();
    using (var scope = sp.CreateScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        members = await db.Users.Where(u => u.Email!.StartsWith("probe")).Select(u => u.Id).OrderBy(id => id).Take(parallel).ToListAsync();
    }

    var startLocal = DateTime.Today.AddDays(2).AddHours(10);
    var endLocal = startLocal.AddHours(1);
    var successes = 0;
    var fails = 0;
    var units = new List<int?>();
    var gate = new object();

    await Task.WhenAll(Enumerable.Range(0, parallel).Select(async i =>
    {
        await using var scope = sp.CreateAsyncScope();
        var bookingService = scope.ServiceProvider.GetRequiredService<BookingService>();
        var unit = unitChooser(i);
        var (ok, error, booking, _) = await bookingService.CreateBookingAsync(
            members[i % members.Count],
            facilityId,
            startLocal,
            endLocal,
            notes: $"probe-{i}",
            unitNumber: unit);
        lock (gate)
        {
            if (ok)
            {
                successes++;
                units.Add(booking?.UnitNumber);
            }
            else
            {
                fails++;
                Console.WriteLine($"  fail[{i}]: {error}");
            }
        }
    }));

    return (successes, fails, units);
}

static async Task SeedAsync(ApplicationDbContext db)
{
    var plan = new MembershipPlan
    {
        Id = "P0001",
        Name = "Probe",
        Description = "Probe plan",
        AnnualFee = 0,
        DiscountPercent = 0,
        AdvanceBookingDays = 30,
        IsActive = true
    };
    db.MembershipPlans.Add(plan);

    db.Facilities.AddRange(
        new Facility
        {
            Id = "FROOM",
            Name = "Probe Exclusive Room",
            Category = "Meeting",
            Description = "Capacity 1",
            Capacity = 1,
            RequiresUnitSelection = false,
            HourlyRate = 0,
            OpenTime = TimeSpan.FromHours(8),
            CloseTime = TimeSpan.FromHours(22),
            SlotDurationMinutes = 60,
            BookingMode = BookingMode.InstantConfirmation,
            Status = FacilityStatus.Available,
            IsActive = true
        },
        new Facility
        {
            Id = "FCOURT",
            Name = "Probe Courts",
            Category = "Sports",
            Description = "Capacity 3 with unit selection",
            Capacity = 3,
            UnitLabel = "Court",
            RequiresUnitSelection = true,
            HourlyRate = 0,
            OpenTime = TimeSpan.FromHours(8),
            CloseTime = TimeSpan.FromHours(22),
            SlotDurationMinutes = 60,
            BookingMode = BookingMode.InstantConfirmation,
            Status = FacilityStatus.Available,
            IsActive = true
        });

    for (var i = 1; i <= 12; i++)
    {
        var user = new ApplicationUser
        {
            Id = $"M{i:D4}",
            UserName = $"probe{i}@test.local",
            NormalizedUserName = $"PROBE{i}@TEST.LOCAL",
            Email = $"probe{i}@test.local",
            NormalizedEmail = $"PROBE{i}@TEST.LOCAL",
            EmailConfirmed = true,
            FullName = $"Probe {i}",
            MembershipStatus = MembershipStatus.Active,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };
        db.Users.Add(user);
        db.Subscriptions.Add(new Subscription
        {
            Id = $"S{i:D4}",
            UserId = user.Id,
            MembershipPlanId = plan.Id,
            StartDate = DateTime.UtcNow.Date.AddMonths(-1),
            EndDate = DateTime.UtcNow.Date.AddYears(1),
            Status = MembershipStatus.Active,
            AutoRenew = false
        });
    }

    await db.SaveChangesAsync();
}

var dbPath = "/tmp/kp-capacity-probe/probe.db";
if (File.Exists(dbPath)) File.Delete(dbPath);

Console.WriteLine("=== Capacity-1 exclusive room: 8 parallel booking requests ===");
var roomWave = await RunWaveAsync(dbPath, "FROOM", 8, _ => null);
Console.WriteLine($"Result: {roomWave.success} success, {roomWave.fail} fail (expect 1 success)");

var dbPath2 = "/tmp/kp-capacity-probe/probe-courts.db";
if (File.Exists(dbPath2)) File.Delete(dbPath2);
Console.WriteLine();
Console.WriteLine("=== Capacity-3 courts: 8 parallel requests with preferred courts cycling 1..3 ===");
var courtWave = await RunWaveAsync(dbPath2, "FCOURT", 8, i => (i % 3) + 1);
Console.WriteLine($"Result: {courtWave.success} success, {courtWave.fail} fail (expect 3 success)");
Console.WriteLine($"Units booked: {string.Join(", ", courtWave.units.OrderBy(u => u).Select(u => u?.ToString() ?? "-"))}");

var ok = roomWave.success == 1 && courtWave.success == 3
    && courtWave.units.Where(u => u.HasValue).Select(u => u!.Value).Distinct().Count() == 3;
Console.WriteLine();
Console.WriteLine(ok ? "PASS" : "FAIL");
Environment.Exit(ok ? 0 : 1);

sealed class NoopEmail : IAppEmailSender
{
    public Task<EmailSendResult> SendAsync(string toEmail, string subject, string plainTextBody, CancellationToken ct = default)
        => Task.FromResult(new EmailSendResult { Success = true, Mode = EmailDeliveryMode.Smtp });
}
