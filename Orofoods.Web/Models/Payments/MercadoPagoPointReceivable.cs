using System.ComponentModel.DataAnnotations;

namespace Orofoods.Web.Models.Payments;

public enum MercadoPagoPointOrigin
{
    OrofoodsInitiated,
    PointWithoutOrofoodsReference
}

public enum MercadoPagoPointAssociationResult
{
    Disabled,
    SuggestedInvoice,
    Ambiguous,
    NoMatch,
    OriginUnidentified
}

/// <summary>Minimal, non-cardholder cache of a Mercado Pago Point payment for read-only reporting.</summary>
public sealed class MercadoPagoPointReceivable
{
    public int Id { get; set; }

    [MaxLength(100)]
    public string PaymentId { get; set; } = "";

    [MaxLength(100)]
    public string? MercadoPagoOrderId { get; set; }

    public int? OrofoodsOrderId { get; set; }

    public int? OrofoodsPaymentAttemptId { get; set; }

    [MaxLength(120)]
    public string? ExternalReference { get; set; }

    [MaxLength(30)]
    public string OperationType { get; set; } = "pos_payment";

    [MaxLength(40)]
    public string Status { get; set; } = "unknown";

    [MaxLength(80)]
    public string? StatusDetail { get; set; }

    [MaxLength(40)]
    public string? PaymentType { get; set; }

    [MaxLength(120)]
    public string? TerminalId { get; set; }

    [MaxLength(80)]
    public string? PosId { get; set; }

    [MaxLength(80)]
    public string? StoreId { get; set; }

    public DateTimeOffset DateCreated { get; set; }
    public DateTimeOffset? DateApproved { get; set; }
    public DateTimeOffset? DateLastUpdated { get; set; }
    public long PaymentDateUtcTicks { get; set; }
    public decimal GrossAmount { get; set; }
    public decimal? FeeAmount { get; set; }
    public decimal? NetAmount { get; set; }
    public decimal RefundedAmount { get; set; }

    public MercadoPagoPointOrigin Origin { get; set; }
    public MercadoPagoPointAssociationResult AssociationResult { get; set; }

    [MaxLength(120)]
    public string? SuggestedInvoiceId { get; set; }

    [MaxLength(80)]
    public string? RomaneioNumber { get; set; }

    public DateTimeOffset LastSynchronizedAtUtc { get; set; }
}

public sealed class MercadoPagoPointReceivablesSyncState
{
    public int Id { get; set; }
    public DateTimeOffset? LastSuccessfulSyncAtUtc { get; set; }
    public DateTimeOffset? LastUpdatedAtUtc { get; set; }
}
