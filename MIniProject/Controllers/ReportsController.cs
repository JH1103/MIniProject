using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MIniProject.Data;
using MIniProject.Models;
using MIniProject.Services;
using MIniProject.ViewModels;

namespace MIniProject.Controllers;

[Authorize(Roles = AppRoles.Administrator)]
public class ReportsController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly ReportService _reportService;
    private readonly ReportPdfService _pdfService;

    public ReportsController(ApplicationDbContext db, ReportService reportService, ReportPdfService pdfService)
    {
        _db = db;
        _reportService = reportService;
        _pdfService = pdfService;
    }

    public async Task<IActionResult> Index(ReportFilterViewModel filter) =>
        View(await BuildReportAsync(filter));

    /// <summary>
    /// Builds the report for a filter. The Reports page and both exports call this, so exports
    /// always contain exactly the figures and chart data the page shows for the same filter.
    /// </summary>
    private async Task<ReportsIndexViewModel> BuildReportAsync(ReportFilterViewModel filter)
    {
        ResolveRange(filter);
        var range = filter.Range.IsActive ? filter.Range : null;

        return new ReportsIndexViewModel
        {
            Filter = filter,
            Dashboard = filter.ShowCharts
                ? await _reportService.GetAdminHomeDashboardAsync(range)
                : new AdminHomeDashboardViewModel(),
            Summaries = filter.ShowSummaries
                ? await _reportService.GetModuleSummariesAsync(range, filter.SelectedModules)
                : [],
            GeneratedAtUtc = DateTime.UtcNow
        };
    }

    private void ResolveRange(ReportFilterViewModel filter)
    {
        bool HasBindingError(string key) =>
            ModelState.TryGetValue(key, out var entry) && entry.Errors.Count > 0;

        if (HasBindingError(nameof(ReportFilterViewModel.From)) || HasBindingError(nameof(ReportFilterViewModel.To)))
        {
            filter.From = null;
            filter.To = null;
            filter.Range = new ReportRange { Label = ReportRange.None.Label, Error = "Enter valid From and To dates." };
            return;
        }

        filter.Range = ReportRange.Resolve(filter.Preset, filter.From, filter.To, DateTime.UtcNow);
        if (filter.Range.IsActive)
        {
            filter.From = filter.Range.FromUtc;
            filter.To = filter.Range.ToInclusiveDate;
        }
    }

    /// <summary>
    /// Module 4 (Visitor Access &amp; Check-in) detailed audit: which staff/admin helped members check in
    /// and which staff/admin marked equipment taken / picked up.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> StaffActivity(StaffActivityFilterViewModel filter)
    {
        var report = await _reportService.GetStaffActivityReportAsync(filter);
        return View(report);
    }

    [HttpGet]
    public async Task<IActionResult> ExportStaffActivity(StaffActivityFilterViewModel filter)
    {
        var report = await _reportService.GetStaffActivityReportAsync(filter);
        var sb = new StringBuilder();
        sb.AppendLine("DateUtc,ActionType,StaffUserId,StaffName,Member,Reference,Detail");
        foreach (var row in report.Rows)
        {
            sb.AppendLine(
                $"{row.OccurredAtUtc:u}," +
                $"\"{EscapeCsv(row.ActionType)}\"," +
                $"\"{EscapeCsv(row.StaffUserId)}\"," +
                $"\"{EscapeCsv(row.StaffName)}\"," +
                $"\"{EscapeCsv(row.MemberName)}\"," +
                $"\"{EscapeCsv(row.Reference)}\"," +
                $"\"{EscapeCsv(row.Detail)}\"");
        }

        return File(
            Encoding.UTF8.GetBytes(sb.ToString()),
            "text/csv",
            $"staff-activity-{DateTime.UtcNow:yyyyMMdd}.csv");
    }

    private static string EscapeCsv(string? value) =>
        (value ?? string.Empty).Replace("\"", "\"\"");

    /// <summary>Filtered CSV: per-module summary and chart data, plus booking rows when Module 1 is selected.</summary>
    [HttpGet]
    public async Task<IActionResult> ExportBookings(ReportFilterViewModel filter)
    {
        var report = await BuildReportAsync(filter);

        var bookings = new List<Booking>();
        var truncated = false;
        if (filter.ShowsModule(1))
        {
            var query = _db.Bookings.AsNoTracking().AsQueryable();
            if (filter.Range.IsActive)
            {
                var from = filter.Range.FromUtc;
                var to = filter.Range.ToExclusiveUtc;
                query = query.Where(b => b.CreatedAt >= from && b.CreatedAt < to);
            }

            bookings = await query
                .Include(b => b.Facility)
                .Include(b => b.Member)
                .OrderByDescending(b => b.StartUtc)
                .Take(ReportCsvBuilder.MaxBookingRows + 1)
                .ToListAsync();
            truncated = bookings.Count > ReportCsvBuilder.MaxBookingRows;
            if (truncated) bookings.RemoveAt(bookings.Count - 1);
        }

        var csv = ReportCsvBuilder.Build(report, bookings, truncated, await GetClubNameAsync());
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray();
        return File(bytes, "text/csv", $"kota-permai-report-{DateTime.UtcNow:yyyyMMdd}.csv");
    }

    /// <summary>PDF without chart images (plain link / no-script fallback); chart data tables are still included.</summary>
    [HttpGet]
    public Task<IActionResult> ExportPdf(ReportFilterViewModel filter) => BuildPdfAsync(filter, null);

    /// <summary>PDF including PNG captures of the page's charts, posted by the Reports page.</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> ExportPdf(ReportFilterViewModel filter, Dictionary<int, string>? chartImages) =>
        BuildPdfAsync(filter, chartImages);

    private async Task<IActionResult> BuildPdfAsync(ReportFilterViewModel filter, Dictionary<int, string>? chartImages)
    {
        var report = await BuildReportAsync(filter);
        var images = filter.ShowCharts ? DecodeChartImages(chartImages, filter.SelectedModules) : [];

        var pdf = _pdfService.BuildFilteredReport(report, await GetClubNameAsync(), images);
        return File(pdf, "application/pdf", $"kota-permai-report-{DateTime.UtcNow:yyyyMMdd}.pdf");
    }

    private const int MaxChartImageBytes = 3 * 1024 * 1024;
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static Dictionary<int, byte[]> DecodeChartImages(Dictionary<int, string>? posted, IReadOnlyList<int> modules)
    {
        var result = new Dictionary<int, byte[]>();
        if (posted is null) return result;

        const string prefix = "data:image/png;base64,";
        foreach (var (module, dataUrl) in posted)
        {
            if (!modules.Contains(module) || dataUrl is null || !dataUrl.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            var base64 = dataUrl.AsSpan(prefix.Length);
            if (base64.Length > MaxChartImageBytes * 4 / 3 + 4) continue;

            var buffer = new byte[MaxChartImageBytes];
            if (!Convert.TryFromBase64Chars(base64, buffer, out var written) ||
                written < PngSignature.Length ||
                !buffer.AsSpan(0, PngSignature.Length).SequenceEqual(PngSignature))
                continue;

            result[module] = buffer.AsSpan(0, written).ToArray();
        }

        return result;
    }

    private async Task<string> GetClubNameAsync() =>
        await _db.SystemSettings
            .Where(s => s.Key == "ClubhouseName")
            .Select(s => s.Value)
            .FirstOrDefaultAsync() ?? "Kota Permai Golf & Country Club";
}
