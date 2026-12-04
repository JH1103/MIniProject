using QuestPDF.Fluent;
using MIniProject.ViewModels;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace MIniProject.Services;

public class ReportPdfService
{
    static ReportPdfService()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    /// <summary>
    /// Builds the PDF for the Reports page filter: one section per selected module with its summary figures
    /// (unless View = Charts only) and its chart (unless View = Summary only). <paramref name="chartImages"/>
    /// holds PNG captures of the page's Chart.js canvases keyed by module number; the chart data table is always
    /// included so the chart is still readable when no image was supplied.
    /// </summary>
    public byte[] BuildFilteredReport(ReportsIndexViewModel report, string clubName, IReadOnlyDictionary<int, byte[]>? chartImages = null)
    {
        var filter = report.Filter;
        var generatedAt = report.GeneratedAtUtc.ToString("dd MMM yyyy HH:mm") + " UTC";
        var cards = report.Summaries.ToDictionary(c => c.ModuleNumber);

        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(36);
                page.DefaultTextStyle(x => x.FontSize(10).FontColor(Colors.Grey.Darken3));

                page.Header().Column(col =>
                {
                    col.Item().Text(clubName).SemiBold().FontSize(16).FontColor(Colors.Green.Darken3);
                    col.Item().Text("Module reports").FontSize(12).FontColor(Colors.Grey.Darken2);
                    col.Item().Text($"Date range: {ReportExportLabels.DateRange(report)}").FontSize(9).FontColor(Colors.Grey.Darken1);
                    col.Item().Text($"Modules: {ReportExportLabels.Modules(filter)}").FontSize(9).FontColor(Colors.Grey.Darken1);
                    col.Item().Text($"View: {ReportExportLabels.View(filter)} · Generated {generatedAt}").FontSize(9).FontColor(Colors.Grey.Medium);
                    col.Item().PaddingTop(8).LineHorizontal(1).LineColor(Colors.Green.Darken2);
                });

                page.Content().PaddingVertical(16).Column(col =>
                {
                    col.Spacing(18);

                    foreach (var moduleNumber in filter.SelectedModules)
                    {
                        var moduleName = ReportFilterViewModel.ModuleOptions.First(m => m.Number == moduleNumber).Name;
                        col.Item().Column(section =>
                        {
                            section.Spacing(8);
                            section.Item().Text($"Module {moduleNumber} · {moduleName}")
                                .SemiBold().FontSize(13).FontColor(Colors.Green.Darken3);

                            if (filter.ShowSummaries && cards.TryGetValue(moduleNumber, out var card))
                                SummarySection(section, card);

                            if (filter.ShowCharts)
                            {
                                var chart = ModuleChartInfo.For(moduleNumber, report.Dashboard);
                                byte[]? image = null;
                                chartImages?.TryGetValue(moduleNumber, out image);
                                ChartSection(section, chart, image);
                            }
                        });
                    }
                });

                page.Footer().AlignCenter().Text(text =>
                {
                    text.Span($"{clubName} · confidential management report · page ");
                    text.CurrentPageNumber();
                    text.Span(" / ");
                    text.TotalPages();
                });
            });
        }).GeneratePdf();
    }

    /// <summary>
    /// Builds the Staff / admin activity audit PDF for the filter the page applied: one row per audited action
    /// (landscape, repeating table header across pages). Times are shown in UTC.
    /// </summary>
    public byte[] BuildStaffActivityReport(StaffActivityReportViewModel report, string clubName, DateTime generatedAtUtc)
    {
        var filter = report.Filter;
        var generatedAt = generatedAtUtc.ToString("dd MMM yyyy HH:mm") + " UTC";

        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4.Landscape());
                page.Margin(36);
                page.DefaultTextStyle(x => x.FontSize(11).FontColor(Colors.Grey.Darken3));

                page.Header().Column(col =>
                {
                    col.Item().Text(clubName).SemiBold().FontSize(18).FontColor(Colors.Green.Darken3);
                    col.Item().Text("Staff / admin activity audit").FontSize(14).FontColor(Colors.Grey.Darken2);
                    col.Item().Text($"Date range: {ReportExportLabels.StaffActivityDateRange(filter)}").FontSize(10).FontColor(Colors.Grey.Darken1);
                    col.Item().Text($"Staff / admin: {ReportExportLabels.StaffActivityStaff(filter)} · Member: {ReportExportLabels.StaffActivityMember(filter)} · Action type: {ReportExportLabels.StaffActivityAction(filter)}")
                        .FontSize(10).FontColor(Colors.Grey.Darken1);
                    col.Item().Text($"Generated {generatedAt}").FontSize(10).FontColor(Colors.Grey.Medium);
                    col.Item().PaddingTop(8).LineHorizontal(1).LineColor(Colors.Green.Darken2);
                });

                page.Content().PaddingVertical(14).Column(col =>
                {
                    col.Spacing(10);
                    col.Item().Text($"Total actions: {report.TotalCount:N0} · Member check-ins: {report.MemberCheckInCount:N0} · Equipment taken: {report.EquipmentPickupCount:N0}")
                        .SemiBold().FontSize(12).FontColor(Colors.Green.Darken3);

                    if (report.Rows.Count == 0)
                    {
                        col.Item().PaddingTop(8).Text("No staff/admin activity for the selected filters and date range.")
                            .FontSize(13).FontColor(Colors.Grey.Darken2);
                        return;
                    }

                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cols =>
                        {
                            cols.RelativeColumn(2.2f);
                            cols.RelativeColumn(2.4f);
                            cols.RelativeColumn(2.4f);
                            cols.RelativeColumn(2.6f);
                            cols.RelativeColumn(2f);
                            cols.RelativeColumn(2.6f);
                        });
                        table.Header(h =>
                        {
                            h.Cell().Element(HeaderCell).Text("Date (UTC)");
                            h.Cell().Element(HeaderCell).Text("Staff / admin");
                            h.Cell().Element(HeaderCell).Text("Member / guest");
                            h.Cell().Element(HeaderCell).Text("Booking / rental");
                            h.Cell().Element(HeaderCell).Text("Action");
                            h.Cell().Element(HeaderCell).Text("Detail");
                        });

                        foreach (var row in report.Rows)
                        {
                            table.Cell().Element(StaffBodyCell).Text(row.OccurredAtUtc.ToString("dd MMM yyyy HH:mm"));
                            table.Cell().Element(StaffBodyCell).Text(row.StaffName);
                            table.Cell().Element(StaffBodyCell).Text(row.MemberName);
                            table.Cell().Element(StaffBodyCell).Text(row.Reference);
                            table.Cell().Element(StaffBodyCell).Text(row.ActionType);
                            table.Cell().Element(StaffBodyCell).Text(row.Detail);
                        }
                    });
                });

                page.Footer().AlignCenter().Text(text =>
                {
                    text.Span($"{clubName} · confidential staff activity audit · page ");
                    text.CurrentPageNumber();
                    text.Span(" / ");
                    text.TotalPages();
                });
            });
        }).GeneratePdf();
    }

    private static void SummarySection(ColumnDescriptor section, ModuleSummaryCard card)
    {
        section.Item().ShowEntire().Column(c =>
        {
            c.Spacing(4);
            c.Item().Text(card.Title).SemiBold().FontSize(11);
            if (!string.IsNullOrWhiteSpace(card.Narrative))
                c.Item().Text(card.Narrative).FontSize(8).FontColor(Colors.Grey.Darken1);
            if (!string.IsNullOrWhiteSpace(card.ScopeNote))
                c.Item().Text(card.ScopeNote).FontSize(8).Italic().FontColor(Colors.Grey.Darken1);
            if (!string.IsNullOrWhiteSpace(card.EmptyInRangeMessage))
                c.Item().Text(card.EmptyInRangeMessage).FontSize(9).FontColor(Colors.Orange.Darken3);

            c.Item().Table(table =>
            {
                table.ColumnsDefinition(cols =>
                {
                    cols.RelativeColumn(3);
                    cols.RelativeColumn(2);
                });
                table.Header(h =>
                {
                    h.Cell().Element(HeaderCell).Text("Metric");
                    h.Cell().Element(HeaderCell).AlignRight().Text("Value");
                });
                foreach (var m in card.Metrics)
                {
                    table.Cell().Element(BodyCell).Column(lc =>
                    {
                        lc.Item().Text(m.IsSnapshot ? m.Label + " (as of now)" : m.Label);
                        if (!string.IsNullOrWhiteSpace(m.Hint))
                            lc.Item().Text(m.Hint).FontSize(7).FontColor(Colors.Grey.Medium);
                    });
                    table.Cell().Element(BodyCell).AlignRight().Text(m.Value).SemiBold().FontColor(Colors.Green.Darken3);
                }
            });

            if (card.Breakdown.Count > 0)
            {
                c.Item().PaddingTop(4).Text(card.BreakdownTitle).SemiBold().FontSize(9).FontColor(Colors.Green.Darken3);
                c.Item().Table(table =>
                {
                    table.ColumnsDefinition(cols =>
                    {
                        cols.RelativeColumn(3);
                        cols.RelativeColumn(2);
                    });
                    foreach (var row in card.Breakdown)
                    {
                        table.Cell().Element(BodyCell).Text(row.Label);
                        table.Cell().Element(BodyCell).AlignRight().Text(row.Count.ToString("N0"));
                    }
                });
            }
        });
    }

    private static void ChartSection(ColumnDescriptor section, ModuleChartInfo chart, byte[]? image)
    {
        section.Item().Column(c =>
        {
            c.Spacing(4);
            c.Item().ShowEntire().Column(head =>
            {
                head.Item().Text(chart.Title).SemiBold().FontSize(11);
                head.Item().Text(chart.Description).FontSize(8).FontColor(Colors.Grey.Darken1);
            });

            if (image is { Length: > 0 })
            {
                c.Item().ShowEntire().AlignCenter().MaxHeight(260).Image(image).FitArea();
            }

            if (chart.Points.Count == 0)
            {
                c.Item().Text("No data for this chart.").FontSize(9).FontColor(Colors.Grey.Medium);
                return;
            }

            c.Item().Table(table =>
            {
                table.ColumnsDefinition(cols =>
                {
                    cols.RelativeColumn(3);
                    cols.RelativeColumn(2);
                });
                table.Header(h =>
                {
                    h.Cell().Element(HeaderCell).Text(chart.LabelHeader);
                    h.Cell().Element(HeaderCell).AlignRight().Text(chart.ValueHeader);
                });
                foreach (var p in chart.Points)
                {
                    table.Cell().Element(BodyCell).Text(p.Label);
                    table.Cell().Element(BodyCell).AlignRight().Text(p.ValueText);
                }
            });
        });
    }

    private static IContainer HeaderCell(IContainer container) =>
        container.DefaultTextStyle(x => x.SemiBold().FontSize(9).FontColor(Colors.Green.Darken3))
            .PaddingVertical(4)
            .BorderBottom(1)
            .BorderColor(Colors.Grey.Lighten1);

    private static IContainer BodyCell(IContainer container) =>
        container.PaddingVertical(3).BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten3);

    private static IContainer StaffBodyCell(IContainer container) =>
        container.PaddingVertical(5).PaddingRight(6).BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten3);
}
