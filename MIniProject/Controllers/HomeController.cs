using System.Diagnostics;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MIniProject.Data;
using MIniProject.Models;
using MIniProject.Services;
using MIniProject.ViewModels;
using QRCoder;

namespace MIniProject.Controllers;

public class HomeController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly ReportService _reportService;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly BookingService _bookingService;

    public HomeController(
        ApplicationDbContext db,
        ReportService reportService,
        UserManager<ApplicationUser> userManager,
        BookingService bookingService)
    {
        _db = db;
        _reportService = reportService;
        _userManager = userManager;
        _bookingService = bookingService;
    }

    public async Task<IActionResult> Index()
    {
        // Only Administrators see the operational stats dashboard.
        if (User.Identity?.IsAuthenticated == true && User.IsInRole(AppRoles.Administrator))
        {
            var dashboard = await _reportService.GetAdminHomeDashboardAsync();
            return View("AdminDashboard", dashboard);
        }

        // Signed-in Member / Staff get a personal welcome hero instead of the public marketing page.
        if (User.Identity?.IsAuthenticated == true &&
            (User.IsInRole(AppRoles.Member) || User.IsInRole(AppRoles.Staff)))
        {
            var user = await _userManager.GetUserAsync(User);
            var displayName = !string.IsNullOrWhiteSpace(user?.FullName)
                ? user!.FullName.Trim()
                : (user?.Email ?? User.Identity?.Name ?? "there");

            ViewBag.WelcomeName = displayName;
            // Prefer Staff CTAs when the account is staff (staff may also hold Member).
            ViewBag.WelcomeRole = User.IsInRole(AppRoles.Staff) ? AppRoles.Staff : AppRoles.Member;

            // Digital membership card lives on the welcome home for signed-in members.
            if (User.IsInRole(AppRoles.Member) && !User.IsInRole(AppRoles.Staff) && user is not null)
            {
                var subscription = await _bookingService.GetActiveSubscriptionAsync(user.Id);
                ViewBag.HasActiveMembership = subscription?.MembershipPlan is not null;

                if (subscription?.MembershipPlan is not null)
                {
                    var passCode = MemberPassHelper.BuildPassCode(user.Id);
                    using var generator = new QRCodeGenerator();
                    using var data = generator.CreateQrCode(passCode, QRCodeGenerator.ECCLevel.Q);
                    var qr = new PngByteQRCode(data);

                    ViewBag.MemberCard = new MemberDigitalCardViewModel
                    {
                        FullName = displayName,
                        UserId = user.Id,
                        Plan = subscription.MembershipPlan,
                        ValidUntil = subscription.EndDate,
                        PassCode = passCode,
                        QrBase64 = Convert.ToBase64String(qr.GetGraphic(8))
                    };
                }
            }

            // Staff welcome home embeds operations + check-in (former Staff/Index + CheckIn clearance).
            if (User.IsInRole(AppRoles.Staff))
            {
                await _bookingService.ReleaseExpiredHoldsAsync();

                var today = DateTime.UtcNow.Date;
                var tomorrow = today.AddDays(1);

                ViewBag.TodayBookings = await _db.Bookings
                    .Include(b => b.Facility)
                    .Include(b => b.Member)
                    .Where(b => b.StartUtc >= today && b.StartUtc < tomorrow && b.Status != BookingStatus.Cancelled)
                    .OrderBy(b => b.StartUtc)
                    .ToListAsync();

                ViewBag.PendingApprovals = await _db.Bookings
                    .Include(b => b.Facility)
                    .Include(b => b.Member)
                    .Where(b => b.Status == BookingStatus.Pending)
                    .OrderBy(b => b.StartUtc)
                    .ToListAsync();

                ViewBag.FacilityStatus = await _db.Facilities
                    .Where(f => f.IsActive)
                    .OrderBy(f => f.Name)
                    .ToListAsync();

                ViewBag.InsideMembers = await _db.MemberCheckIns
                    .Include(c => c.Member)
                    .Include(c => c.Facility)
                    .Include(c => c.Booking)!.ThenInclude(b => b!.Facility)
                    .Where(c => c.CheckedOutAt == null)
                    .OrderByDescending(c => c.CheckedInAt)
                    .Take(30)
                    .ToListAsync();

                StaffCheckInTempData.RestoreToViewBag(TempData, ViewBag);
            }
        }

        var facilities = await _db.Facilities
            .Where(f => f.IsActive)
            .OrderBy(f => f.Name)
            .Take(8)
            .ToListAsync();

        return View(facilities);
    }

    // Legacy Contact & announcements page removed; contact lives in the site footer.
    public IActionResult Contact() => RedirectToAction(nameof(Index));

    public IActionResult Privacy() => View();

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }
}
