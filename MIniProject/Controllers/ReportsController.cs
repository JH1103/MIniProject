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

    public async Task<IActionResult> Index(ReportFilterViewModel filter)
    {
        ResolveRange(filter);
        var range = filter.Range.IsActive ? filter.Range : null;

        var model = new ReportsIndexViewModel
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
        return View(model);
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

    public async Task<IActionResult> ExportBookings(ReportFilterViewModel filter)
    {
        ResolveRange(filter);

        var query = _db.Bookings.AsQueryable();
        if (filter.Range.IsActive)
        {
            var from = filter.Range.FromUtc;
            var to = filter.Range.ToExclusiveUtc;
            query = query.Where(b => b.CreatedAt >= from && b.CreatedAt < to);
        }

        var rows = await query
            .Include(b => b.Facility)
            .Include(b => b.Member)
            .OrderByDescending(b => b.StartUtc)
            .Take(500)
            .ToListAsync();

        var sb = new StringBuilder();
        sb.AppendLine("Id,Facility,Member,StartUtc,EndUtc,Status,Amount,CreatedUtc");
        foreach (var b in rows)
        {
            sb.AppendLine($"{b.Id},\"{b.Facility?.Name}\",\"{b.Member?.FullName}\",{b.StartUtc:u},{b.EndUtc:u},{b.Status},{b.Amount},{b.CreatedAt:u}");
        }

        return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"bookings-{DateTime.UtcNow:yyyyMMdd}.csv");
    }

    public async Task<IActionResult> ExportPdf(ReportFilterViewModel filter)
    {
        ResolveRange(filter);
        var stats = await _reportService.GetDashboardStatsAsync(filter.Range.IsActive ? filter.Range : null);
        var clubName = await _db.SystemSettings
            .Where(s => s.Key == "ClubhouseName")
            .Select(s => s.Value)
            .FirstOrDefaultAsync() ?? "Kota Permai Golf & Country Club";

        var pdf = _pdfService.BuildMonthlyReport(stats, clubName);
        var fileName = $"kota-permai-report-{DateTime.UtcNow:yyyyMM}.pdf";
        return File(pdf, "application/pdf", fileName);
    }
}
