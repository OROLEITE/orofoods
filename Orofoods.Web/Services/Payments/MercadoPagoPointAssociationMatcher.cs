using Microsoft.Extensions.Options;
using Orofoods.Web.Models.Payments;

namespace Orofoods.Web.Services.Payments;

public sealed class MercadoPagoPointAssociationMatcher(IOptions<MercadoPagoPointReceivablesOptions> options)
{
    public MercadoPagoPointAssociationMatch Match(
        MercadoPagoPointAssociationEvidence evidence,
        IReadOnlyList<WmcPointInvoiceCandidate> candidates)
    {
        var settings = options.Value;
        if (!settings.AutoAssociationEnabled)
            return new(MercadoPagoPointAssociationResult.Disabled, null);
        if (!settings.WmcSchemaMappingValidated)
            return new(MercadoPagoPointAssociationResult.Disabled, null);
        if (!evidence.OriginSourceProven)
            return new(MercadoPagoPointAssociationResult.Disabled, null);

        if (string.IsNullOrWhiteSpace(evidence.TerminalId)
            || string.IsNullOrWhiteSpace(evidence.DriverId)
            || string.IsNullOrWhiteSpace(evidence.CustomerCode)
            || string.IsNullOrWhiteSpace(evidence.RomaneioNumber)
            || evidence.PaymentDate is null)
            return new(MercadoPagoPointAssociationResult.OriginUnidentified, null);

        var candidatesForPayment = candidates.Where(candidate =>
            candidate.IsAuthorizedNfe
            && !candidate.IsCancelled
            && candidate.TerminalId == evidence.TerminalId
            && candidate.DriverId == evidence.DriverId
            && string.Equals(candidate.CustomerCode, evidence.CustomerCode, StringComparison.OrdinalIgnoreCase)
            && string.Equals(candidate.RomaneioNumber, evidence.RomaneioNumber, StringComparison.OrdinalIgnoreCase)
            && candidate.GrossAmount == evidence.GrossAmount
            && SameSaoPauloDate(candidate.PaymentDate, evidence.PaymentDate.Value));

        var matches = candidatesForPayment.Take(2).ToArray();
        return matches.Length switch
        {
            0 => new(MercadoPagoPointAssociationResult.NoMatch, null),
            1 => new(MercadoPagoPointAssociationResult.SuggestedInvoice, matches[0].InvoiceId),
            _ => new(MercadoPagoPointAssociationResult.Ambiguous, null)
        };
    }

    private static bool SameSaoPauloDate(DateTimeOffset left, DateTimeOffset right)
    {
        var zone = PointReceivablesDateRange.SaoPauloTimeZone;
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(left, zone).DateTime)
            == DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(right, zone).DateTime);
    }
}

public sealed record MercadoPagoPointAssociationEvidence(
    string? TerminalId,
    string? DriverId,
    string? CustomerCode,
    string? RomaneioNumber,
    DateTimeOffset? PaymentDate,
    decimal GrossAmount,
    bool OriginSourceProven = false);

public sealed record WmcPointInvoiceCandidate(
    string InvoiceId,
    string RomaneioNumber,
    string CustomerCode,
    string DriverId,
    string TerminalId,
    DateTimeOffset PaymentDate,
    decimal GrossAmount,
    int? PaymentConditionCode,
    bool IsAuthorizedNfe,
    bool IsCancelled);

public sealed record MercadoPagoPointAssociationMatch(
    MercadoPagoPointAssociationResult Result,
    string? InvoiceId);
