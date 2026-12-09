using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using MIniProject.Models;

namespace MIniProject.Services;

public class ReceiptLineItem
{
    public string Description { get; set; } = string.Empty;
    public int Quantity { get; set; } = 1;
    public decimal UnitPrice { get; set; }
    public decimal Amount { get; set; }
}

public class PaymentReceiptDocument
{
    public string ClubName { get; set; } = "Kota Permai Golf & Country Club";
    public string ReceiptNumber { get; set; } = string.Empty;
    public string PaymentReference { get; set; } = string.Empty;
    public string InvoiceNumber { get; set; } = string.Empty;
    public string InvoiceId { get; set; } = string.Empty;
    public DateTime PaidAtLocal { get; set; }
    public string MemberName { get; set; } = string.Empty;
    public string MemberId { get; set; } = string.Empty;
    public string MemberEmail { get; set; } = string.Empty;
    public List<ReceiptLineItem> Lines { get; set; } = [];
    public decimal Subtotal { get; set; }
    public decimal Discount { get; set; }
    public decimal TotalPaid { get; set; }
    public string PaymentMethod { get; set; } = string.Empty;
    public string Status { get; set; } = "Paid";
}

public class RefundReceiptDocument
{
    public string ClubName { get; set; } = "Kota Permai Golf & Country Club";
    public string RefundReference { get; set; } = string.Empty;
    public string RefundId { get; set; } = string.Empty;
    public string InvoiceNumber { get; set; } = string.Empty;
    public string InvoiceId { get; set; } = string.Empty;
    public string OriginalPaymentReference { get; set; } = string.Empty;
    public decimal OriginalInvoiceAmount { get; set; }
    public decimal RefundAmount { get; set; }
    public int RefundPercent { get; set; }
    public string Reason { get; set; } = string.Empty;
    public DateTime? ApprovedAtLocal { get; set; }
    public string ApprovedByName { get; set; } = "Administrator";
    public string MemberName { get; set; } = string.Empty;
    public string MemberId { get; set; } = string.Empty;
    public string MemberEmail { get; set; } = string.Empty;
    public string Status { get; set; } = "Completed";
}

public class ReceiptPdfService
{
    static ReceiptPdfService()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public byte[] BuildPaymentReceipt(PaymentReceiptDocument doc)
    {
        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.DefaultTextStyle(x => x.FontSize(10).FontColor(Colors.Grey.Darken3));

                page.Header().Column(col =>
                {
                    col.Item().Text(doc.ClubName).SemiBold().FontSize(16).FontColor(Colors.Green.Darken3);
                    col.Item().Text("Payment Receipt").FontSize(14).FontColor(Colors.Grey.Darken2);
                    col.Item().PaddingTop(8).LineHorizontal(1).LineColor(Colors.Green.Darken2);
                });

                page.Content().PaddingVertical(16).Column(col =>
                {
                    col.Spacing(14);

                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Column(left =>
                        {
                            left.Item().Text("Receipt number").FontSize(8).FontColor(Colors.Grey.Darken1);
                            left.Item().Text(doc.ReceiptNumber).SemiBold().FontSize(11);
                            left.Item().PaddingTop(6).Text("Payment reference").FontSize(8).FontColor(Colors.Grey.Darken1);
                            left.Item().Text(doc.PaymentReference).FontSize(10);
                            left.Item().PaddingTop(6).Text("Invoice number").FontSize(8).FontColor(Colors.Grey.Darken1);
                            left.Item().Text(doc.InvoiceNumber).FontSize(10);
                            if (!string.IsNullOrWhiteSpace(doc.InvoiceId))
                            {
                                left.Item().PaddingTop(6).Text("Invoice ID").FontSize(8).FontColor(Colors.Grey.Darken1);
                                left.Item().Text(doc.InvoiceId).FontSize(10);
                            }
                        });
                        row.RelativeItem().Column(right =>
                        {
                            right.Item().AlignRight().Text("Date / time paid").FontSize(8).FontColor(Colors.Grey.Darken1);
                            right.Item().AlignRight().Text(doc.PaidAtLocal.ToString("dd MMM yyyy HH:mm")).SemiBold().FontSize(11);
                            right.Item().PaddingTop(6).AlignRight().Text("Status").FontSize(8).FontColor(Colors.Grey.Darken1);
                            right.Item().AlignRight().Text(doc.Status).SemiBold().FontSize(11).FontColor(Colors.Green.Darken3);
                            right.Item().PaddingTop(6).AlignRight().Text("Payment method").FontSize(8).FontColor(Colors.Grey.Darken1);
                            right.Item().AlignRight().Text(doc.PaymentMethod).FontSize(10);
                        });
                    });

                    col.Item().Background(Colors.Grey.Lighten4).Padding(10).Column(member =>
                    {
                        member.Item().Text("Member").SemiBold().FontSize(9).FontColor(Colors.Green.Darken3);
                        member.Item().Text(doc.MemberName).SemiBold().FontSize(11);
                        member.Item().Text($"Member ID: {doc.MemberId}").FontSize(9).FontColor(Colors.Grey.Darken1);
                        if (!string.IsNullOrWhiteSpace(doc.MemberEmail))
                        {
                            member.Item().Text(doc.MemberEmail).FontSize(9).FontColor(Colors.Grey.Darken1);
                        }
                    });

                    col.Item().Text("Itemised charges").SemiBold().FontSize(11).FontColor(Colors.Green.Darken3);

                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cols =>
                        {
                            cols.RelativeColumn(4.5f);
                            cols.ConstantColumn(40);
                            cols.RelativeColumn(1.4f);
                            cols.RelativeColumn(1.4f);
                        });

                        table.Header(h =>
                        {
                            h.Cell().Element(HeaderCell).Text("Description");
                            h.Cell().Element(HeaderCell).AlignRight().Text("Qty");
                            h.Cell().Element(HeaderCell).AlignRight().Text("Unit (MYR)");
                            h.Cell().Element(HeaderCell).AlignRight().Text("Amount (MYR)");
                        });

                        foreach (var line in doc.Lines)
                        {
                            table.Cell().Element(BodyCell).Text(line.Description);
                            table.Cell().Element(BodyCell).AlignRight().Text(line.Quantity.ToString());
                            table.Cell().Element(BodyCell).AlignRight().Text(line.UnitPrice.ToString("N2"));
                            table.Cell().Element(BodyCell).AlignRight().Text(line.Amount.ToString("N2"));
                        }
                    });

                    col.Item().AlignRight().Width(220).Column(totals =>
                    {
                        totals.Item().Row(r =>
                        {
                            r.RelativeItem().Text("Subtotal");
                            r.ConstantItem(90).AlignRight().Text($"MYR {doc.Subtotal:N2}");
                        });
                        if (doc.Discount > 0)
                        {
                            totals.Item().PaddingTop(2).Row(r =>
                            {
                                r.RelativeItem().Text("Discount");
                                r.ConstantItem(90).AlignRight().Text($"− MYR {doc.Discount:N2}").FontColor(Colors.Green.Darken2);
                            });
                        }

                        totals.Item().PaddingTop(6).BorderTop(1).BorderColor(Colors.Grey.Lighten1).PaddingTop(6)
                            .Row(r =>
                            {
                                r.RelativeItem().Text("Total paid").SemiBold().FontSize(12);
                                r.ConstantItem(90).AlignRight().Text($"MYR {doc.TotalPaid:N2}").SemiBold().FontSize(12)
                                    .FontColor(Colors.Green.Darken3);
                            });
                    });
                });

                page.Footer().Column(footer =>
                {
                    footer.Item().LineHorizontal(0.5f).LineColor(Colors.Grey.Lighten1);
                    footer.Item().PaddingTop(8).AlignCenter().Text(
                            "Thank you for your payment. This is a computer-generated receipt; no signature is required.")
                        .FontSize(8).FontColor(Colors.Grey.Darken1);
                    footer.Item().AlignCenter().DefaultTextStyle(x => x.FontSize(8).FontColor(Colors.Grey.Medium)).Text(text =>
                    {
                        text.Span($"{doc.ClubName} · page ");
                        text.CurrentPageNumber();
                        text.Span(" / ");
                        text.TotalPages();
                    });
                });
            });
        }).GeneratePdf();
    }

    public byte[] BuildRefundReceipt(RefundReceiptDocument doc)
    {
        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.DefaultTextStyle(x => x.FontSize(10).FontColor(Colors.Grey.Darken3));

                page.Header().Column(col =>
                {
                    col.Item().Text(doc.ClubName).SemiBold().FontSize(16).FontColor(Colors.Green.Darken3);
                    col.Item().Text("Refund Receipt").FontSize(14).FontColor(Colors.Grey.Darken2);
                    col.Item().PaddingTop(8).LineHorizontal(1).LineColor(Colors.Green.Darken2);
                });

                page.Content().PaddingVertical(16).Column(col =>
                {
                    col.Spacing(14);

                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Column(left =>
                        {
                            left.Item().Text("Refund reference").FontSize(8).FontColor(Colors.Grey.Darken1);
                            left.Item().Text(doc.RefundReference).SemiBold().FontSize(11);
                            if (!string.IsNullOrWhiteSpace(doc.RefundId))
                            {
                                left.Item().PaddingTop(6).Text("Refund ID").FontSize(8).FontColor(Colors.Grey.Darken1);
                                left.Item().Text(doc.RefundId).FontSize(10);
                            }
                            left.Item().PaddingTop(6).Text("Original invoice").FontSize(8).FontColor(Colors.Grey.Darken1);
                            left.Item().Text(doc.InvoiceNumber).FontSize(10);
                            if (!string.IsNullOrWhiteSpace(doc.InvoiceId))
                            {
                                left.Item().PaddingTop(6).Text("Invoice ID").FontSize(8).FontColor(Colors.Grey.Darken1);
                                left.Item().Text(doc.InvoiceId).FontSize(10);
                            }
                            left.Item().PaddingTop(6).Text("Original payment reference").FontSize(8).FontColor(Colors.Grey.Darken1);
                            left.Item().Text(string.IsNullOrWhiteSpace(doc.OriginalPaymentReference) ? "—" : doc.OriginalPaymentReference)
                                .FontSize(10);
                        });
                        row.RelativeItem().Column(right =>
                        {
                            right.Item().AlignRight().Text("Approved / processed").FontSize(8).FontColor(Colors.Grey.Darken1);
                            right.Item().AlignRight().Text(doc.ApprovedAtLocal?.ToString("dd MMM yyyy HH:mm") ?? "—")
                                .SemiBold().FontSize(11);
                            right.Item().PaddingTop(6).AlignRight().Text("Status").FontSize(8).FontColor(Colors.Grey.Darken1);
                            right.Item().AlignRight().Text(doc.Status).SemiBold().FontSize(11).FontColor(Colors.Green.Darken3);
                            right.Item().PaddingTop(6).AlignRight().Text("Approved by").FontSize(8).FontColor(Colors.Grey.Darken1);
                            right.Item().AlignRight().Text(doc.ApprovedByName).FontSize(10);
                        });
                    });

                    col.Item().Background(Colors.Grey.Lighten4).Padding(10).Column(member =>
                    {
                        member.Item().Text("Member").SemiBold().FontSize(9).FontColor(Colors.Green.Darken3);
                        member.Item().Text(doc.MemberName).SemiBold().FontSize(11);
                        member.Item().Text($"Member ID: {doc.MemberId}").FontSize(9).FontColor(Colors.Grey.Darken1);
                        if (!string.IsNullOrWhiteSpace(doc.MemberEmail))
                        {
                            member.Item().Text(doc.MemberEmail).FontSize(9).FontColor(Colors.Grey.Darken1);
                        }
                    });

                    col.Item().Border(1).BorderColor(Colors.Grey.Lighten2).Padding(12).Column(box =>
                    {
                        box.Item().Text("Refund amount").FontSize(8).FontColor(Colors.Grey.Darken1);
                        box.Item().Text($"MYR {doc.RefundAmount:N2}").SemiBold().FontSize(18).FontColor(Colors.Green.Darken3);
                        box.Item().PaddingTop(8).Row(r =>
                        {
                            r.RelativeItem().Column(c =>
                            {
                                c.Item().Text("Original invoice amount").FontSize(8).FontColor(Colors.Grey.Darken1);
                                c.Item().Text($"MYR {doc.OriginalInvoiceAmount:N2}").FontSize(11);
                            });
                            r.RelativeItem().Column(c =>
                            {
                                c.Item().Text("Cancellation policy").FontSize(8).FontColor(Colors.Grey.Darken1);
                                c.Item().Text($"{doc.RefundPercent}% of invoice").FontSize(11);
                            });
                        });
                        if (!string.IsNullOrWhiteSpace(doc.Reason))
                        {
                            box.Item().PaddingTop(8).Text("Reason").FontSize(8).FontColor(Colors.Grey.Darken1);
                            box.Item().Text(doc.Reason).FontSize(10);
                        }
                    });
                });

                page.Footer().Column(footer =>
                {
                    footer.Item().LineHorizontal(0.5f).LineColor(Colors.Grey.Lighten1);
                    footer.Item().PaddingTop(8).AlignCenter().Text(
                            "Thank you. This is a computer-generated refund receipt; no signature is required.")
                        .FontSize(8).FontColor(Colors.Grey.Darken1);
                    footer.Item().AlignCenter().DefaultTextStyle(x => x.FontSize(8).FontColor(Colors.Grey.Medium)).Text(text =>
                    {
                        text.Span($"{doc.ClubName} · page ");
                        text.CurrentPageNumber();
                        text.Span(" / ");
                        text.TotalPages();
                    });
                });
            });
        }).GeneratePdf();
    }

    /// <summary>
    /// Builds itemised lines for a paid invoice from booking / membership / equipment context.
    /// </summary>
    public static PaymentReceiptDocument BuildDocumentFromInvoice(
        Invoice invoice,
        ApplicationUser member,
        string clubName,
        PaymentTransaction? payment,
        IReadOnlyList<EquipmentRental>? rentals,
        MembershipPlan? planAtBooking)
    {
        var totalPaid = payment?.Amount ?? invoice.Amount;
        var activeRentals = (rentals ?? [])
            .Where(r => r.Status is not (EquipmentRentalStatus.Cancelled or EquipmentRentalStatus.Inactive or EquipmentRentalStatus.Invalid))
            .ToList();
        var isEquipmentOnly = invoice.InvoiceNumber.StartsWith("EQ-", StringComparison.OrdinalIgnoreCase);

        var lines = new List<ReceiptLineItem>();
        decimal subtotal = 0m;
        decimal discount = 0m;

        if (isEquipmentOnly)
        {
            foreach (var rental in activeRentals)
            {
                AddEquipmentLine(lines, rental, ref subtotal);
            }

            if (lines.Count == 0 || Math.Abs(subtotal - totalPaid) > 0.05m)
            {
                lines =
                [
                    new ReceiptLineItem
                    {
                        Description = string.IsNullOrWhiteSpace(invoice.Description)
                            ? "Equipment rental"
                            : invoice.Description,
                        Quantity = 1,
                        UnitPrice = totalPaid,
                        Amount = totalPaid
                    }
                ];
                subtotal = totalPaid;
            }
        }
        else if (invoice.Booking?.Facility is not null)
        {
            var booking = invoice.Booking;
            var facility = booking.Facility!;
            var hours = Math.Max(0.25m, (decimal)(booking.EndUtc - booking.StartUtc).TotalHours);
            var baseFacility = Math.Round(facility.HourlyRate * hours, 2);
            var discountPercent = planAtBooking?.DiscountPercent ?? 0m;
            discount = Math.Round(baseFacility * (discountPercent / 100m), 2);

            var whenLocal = booking.StartUtc.ToLocalTime();
            var endLocal = booking.EndUtc.ToLocalTime();
            var unitPart = BookingUnitDisplay.Format(booking);
            var facilityPart = unitPart is null ? facility.Name : $"{facility.Name} · {unitPart}";
            lines.Add(new ReceiptLineItem
            {
                Description =
                    $"Facility booking · {facilityPart} · {whenLocal:dd MMM yyyy HH:mm} – {endLocal:HH:mm}",
                Quantity = 1,
                UnitPrice = baseFacility,
                Amount = baseFacility
            });
            subtotal += baseFacility;

            foreach (var rental in activeRentals)
            {
                AddEquipmentLine(lines, rental, ref subtotal);
            }
        }
        else if (invoice.Subscription?.MembershipPlan is not null)
        {
            var plan = invoice.Subscription.MembershipPlan;
            lines.Add(new ReceiptLineItem
            {
                Description = string.IsNullOrWhiteSpace(invoice.Description)
                    ? $"{plan.Name} membership"
                    : invoice.Description,
                Quantity = 1,
                UnitPrice = invoice.Amount,
                Amount = invoice.Amount
            });
            subtotal = invoice.Amount;
        }

        if (lines.Count == 0)
        {
            lines.Add(new ReceiptLineItem
            {
                Description = string.IsNullOrWhiteSpace(invoice.Description) ? "Clubhouse charge" : invoice.Description,
                Quantity = 1,
                UnitPrice = totalPaid,
                Amount = totalPaid
            });
            subtotal = totalPaid;
            discount = 0;
        }

        // Prefer paid amount as source of truth when reconstruction drifts.
        if (Math.Abs((subtotal - discount) - totalPaid) > 0.05m)
        {
            if (discount > 0 && subtotal >= totalPaid)
            {
                discount = Math.Round(subtotal - totalPaid, 2);
            }
            else
            {
                discount = 0;
                subtotal = totalPaid;
            }
        }

        var method = SanitizePaymentMethod(payment?.Method ?? "—");
        var reference = payment?.Reference ?? invoice.InvoiceNumber;
        var paidAt = (payment?.CompletedAt ?? invoice.PaidAt ?? invoice.IssuedAt).ToLocalTime();

        return new PaymentReceiptDocument
        {
            ClubName = clubName,
            ReceiptNumber = reference,
            PaymentReference = reference,
            InvoiceNumber = invoice.InvoiceNumber,
            InvoiceId = invoice.Id,
            PaidAtLocal = paidAt,
            MemberName = string.IsNullOrWhiteSpace(member.FullName) ? "Member" : member.FullName,
            MemberId = member.Id,
            MemberEmail = member.Email ?? string.Empty,
            Lines = lines,
            Subtotal = subtotal,
            Discount = discount,
            TotalPaid = totalPaid,
            PaymentMethod = method,
            Status = "Paid"
        };
    }

    private static void AddEquipmentLine(List<ReceiptLineItem> lines, EquipmentRental rental, ref decimal subtotal)
    {
        var name = rental.InventoryItem?.Name ?? "Equipment";
        var qty = Math.Max(1, rental.Quantity);
        var fee = rental.Fee;
        lines.Add(new ReceiptLineItem
        {
            Description = $"Equipment rental · {name}",
            Quantity = qty,
            UnitPrice = Math.Round(fee / qty, 2),
            Amount = fee
        });
        subtotal += fee;
    }

    public static string SanitizePaymentMethod(string method)
    {
        if (string.IsNullOrWhiteSpace(method))
        {
            return "—";
        }

        // Never expose full card numbers if somehow present.
        var digits = new string(method.Where(char.IsDigit).ToArray());
        if (digits.Length >= 13)
        {
            var last4 = digits[^4..];
            return $"Card ending {last4}";
        }

        return method.Trim();
    }

    public static string SafeFileToken(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "receipt";
        }

        var cleaned = new string(value.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '-').ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "receipt" : cleaned;
    }

    private static IContainer HeaderCell(IContainer container) =>
        container.DefaultTextStyle(x => x.SemiBold().FontSize(9).FontColor(Colors.Green.Darken3))
            .PaddingVertical(4)
            .BorderBottom(1)
            .BorderColor(Colors.Grey.Lighten1);

    private static IContainer BodyCell(IContainer container) =>
        container.PaddingVertical(4).BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten3);
}
