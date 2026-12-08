using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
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

    /// <summary>
    /// Friendly in-layout page for exception handler and status-code re-execute (404/403/401/500).
    /// Keeps AccessDeniedPath (/Account/AccessDenied) for authorization redirects.
    /// </summary>
    [AllowAnonymous]
    [IgnoreAntiforgeryToken]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error(int? statusCode = null)
    {
        var code = statusCode ?? HttpContext.Response.StatusCode;
        if (code < 400)
        {
            code = 500;
        }

        var reExecute = HttpContext.Features.Get<IStatusCodeReExecuteFeature>();
        var originalPath = reExecute?.OriginalPath;

        var model = BuildErrorViewModel(code, originalPath);
        Response.StatusCode = code;
        return View(model);
    }

    private ErrorViewModel BuildErrorViewModel(int statusCode, string? originalPath)
    {
        var model = new ErrorViewModel
        {
            StatusCode = statusCode,
            // Request id is useful for unexpected failures; skip the noisy trace on expected 404/401/403.
            RequestId = statusCode >= 500
                ? (Activity.Current?.Id ?? HttpContext.TraceIdentifier)
                : null,
            HomeController = "Home",
            HomeAction = "Index",
            HomeLabel = "Back home"
        };

        switch (statusCode)
        {
            case 401:
                model.Title = "Sign in required";
                model.Message = "You need to sign in to view that page.";
                model.HomeController = "Account";
                model.HomeAction = "Login";
                model.HomeLabel = "Sign in";
                break;
            case 403:
                model.Title = "Access denied";
                model.Message = "Your account does not have permission for that page.";
                break;
            case 404:
                model.Title = "Page not found";
                model.Message = BuildNotFoundMessage(originalPath);
                ApplyNotFoundHomeLink(model, originalPath);
                break;
            case 400:
                model.Title = "Invalid request";
                model.Message = "That request could not be understood. Please go back and try again.";
                break;
            default:
                model.Title = "Something went wrong";
                model.Message = "An unexpected error occurred while processing your request.";
                break;
        }

        return model;
    }

    private static string BuildNotFoundMessage(string? originalPath)
    {
        if (string.IsNullOrWhiteSpace(originalPath))
        {
            return "The page or record you are looking for was not found.";
        }

        var segments = originalPath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length == 0)
        {
            return "The page or record you are looking for was not found.";
        }

        var controller = segments[0];
        var action = segments.Length > 1 ? segments[1] : null;
        var id = segments.Length > 2 ? segments[2] : null;

        // Prefer a specific record message when the URL looks like Controller/Action/Id.
        if (!string.IsNullOrWhiteSpace(id) &&
            !string.IsNullOrWhiteSpace(action) &&
            IsLikelyRecordAction(action))
        {
            var resource = DescribeResource(controller, action);
            if (resource is not null)
            {
                return $"{resource} {id} was not found.";
            }
        }

        return "The page or record you are looking for was not found.";
    }

    private static void ApplyNotFoundHomeLink(ErrorViewModel model, string? originalPath)
    {
        if (string.IsNullOrWhiteSpace(originalPath))
        {
            return;
        }

        var controller = originalPath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        switch (controller?.ToLowerInvariant())
        {
            case "facilities":
                model.HomeController = "Facilities";
                model.HomeAction = "Index";
                model.HomeLabel = "Browse facilities";
                break;
            case "equipmentrentals":
                model.HomeController = "EquipmentRentals";
                model.HomeAction = "Index";
                model.HomeLabel = "Equipment rentals";
                break;
            case "payments":
                model.HomeController = "Payments";
                model.HomeAction = "History";
                model.HomeLabel = "Payment history";
                break;
            case "membership":
                model.HomeController = "Membership";
                model.HomeAction = "Plans";
                model.HomeLabel = "Membership plans";
                break;
            case "admin":
                model.HomeController = "Admin";
                model.HomeAction = "Index";
                model.HomeLabel = "Admin home";
                break;
        }
    }

    private static bool IsLikelyRecordAction(string action) =>
        action.Equals("Details", StringComparison.OrdinalIgnoreCase) ||
        action.Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
        action.Equals("Delete", StringComparison.OrdinalIgnoreCase) ||
        action.Equals("Receipt", StringComparison.OrdinalIgnoreCase) ||
        action.Equals("RefundReceipt", StringComparison.OrdinalIgnoreCase) ||
        action.Equals("Invoice", StringComparison.OrdinalIgnoreCase) ||
        action.Equals("Pay", StringComparison.OrdinalIgnoreCase) ||
        action.Equals("PayCard", StringComparison.OrdinalIgnoreCase) ||
        action.Equals("PayEWallet", StringComparison.OrdinalIgnoreCase) ||
        action.Equals("EditMember", StringComparison.OrdinalIgnoreCase) ||
        action.Equals("EditFacility", StringComparison.OrdinalIgnoreCase) ||
        action.Equals("EditEquipment", StringComparison.OrdinalIgnoreCase) ||
        action.Equals("EditPlan", StringComparison.OrdinalIgnoreCase) ||
        action.Equals("Subscribe", StringComparison.OrdinalIgnoreCase);

    private static string? DescribeResource(string controller, string action)
    {
        return (controller.ToLowerInvariant(), action.ToLowerInvariant()) switch
        {
            ("bookings", _) => "Booking",
            ("facilities", _) => "Facility",
            ("equipmentrentals", _) => "Equipment rental",
            ("payments", "receipt") => "Payment receipt",
            ("payments", "refundreceipt") => "Refund receipt",
            ("payments", _) => "Payment",
            ("membership", _) => "Membership record",
            ("admin", "editmember") => "Member",
            ("admin", "editfacility") => "Facility",
            ("admin", "editequipment") => "Equipment",
            ("admin", "editplan") => "Membership plan",
            ("admin", _) => "Record",
            ("member", _) => "Member record",
            ("staff", _) => "Staff record",
            _ => null
        };
    }
}
