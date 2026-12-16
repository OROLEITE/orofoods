using Microsoft.AspNetCore.Mvc.Rendering;
using Orofoods.Web.Integrations.Erp.Wmc;
using Orofoods.Web.Models.Payments;

namespace Orofoods.Web.ViewModels.Finance;

public sealed class PointReceivablesFilter
{
    public DateOnly? DateFrom { get; set; }
    public DateOnly? DateTo { get; set; }
    public int? DriverId { get; set; }
    public string? WmcDriverCode { get; set; }
    public string? Romaneio { get; set; }
    public string? Status { get; set; }
    public MercadoPagoPointAssociationResult? AssociationResult { get; set; }
    public string? Range { get; set; }
}

public sealed class PointReceivablesReportViewModel
{
    public required PointReceivablesFilter Filter { get; init; }
    public required PointReceivablesReport Report { get; init; }
    public required IReadOnlyList<SelectListItem> Drivers { get; init; }
    public bool SyncEnabled { get; init; }
    public bool AssociationEnabled { get; init; }
}

public sealed record PointReceivablesReport(
    DateOnly DateFrom,
    DateOnly DateTo,
    IReadOnlyList<PointReceivableRow> Rows)
{
    public IReadOnlyList<WmcPointInvoiceRow> WmcInvoices { get; init; } = [];
    public WmcPointReceivablesReadStatus WmcReadStatus { get; init; } = WmcPointReceivablesReadStatus.Disabled;
    public decimal GrossTotal => Rows.Sum(row => row.GrossAmount);
    public decimal FeeTotal => Rows.Where(row => row.FeeAmount.HasValue).Sum(row => row.FeeAmount!.Value);
    public decimal NetTotal => Rows.Where(row => row.NetAmount.HasValue).Sum(row => row.NetAmount!.Value);
}

/// <summary>WMC invoice view; WMC driver code is intentionally separate from the Orofoods Driver ID.</summary>
public sealed record WmcPointInvoiceRow(
    string RomaneioNumber,
    DateTime RomaneioDate,
    string? WmcDriverCode,
    string? OrderNumber,
    string? SaleNumber,
    string? InvoiceNumber,
    string? CustomerCode,
    DateTime? InvoiceDate,
    decimal? GrossAmount,
    string? PaymentConditionCode,
    string? PaymentConditionDescription,
    string NfeStatus,
    DateTime? CancellationDate);

public sealed record PointReceivableRow(
    string PaymentId,
    string? MercadoPagoOrderId,
    int? OrofoodsOrderId,
    int? OrofoodsPaymentAttemptId,
    DateTimeOffset PaymentDate,
    string TerminalLabel,
    string? PosId,
    string? StoreId,
    string OriginLabel,
    string ModalityLabel,
    decimal GrossAmount,
    decimal? FeeAmount,
    decimal? NetAmount,
    decimal RefundedAmount,
    string Status,
    string AssociationLabel,
    int? DriverId,
    string? DriverName,
    string? RomaneioNumber,
    string? SuggestedInvoiceId);
