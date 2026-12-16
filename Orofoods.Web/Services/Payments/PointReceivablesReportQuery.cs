using Microsoft.EntityFrameworkCore;
using Orofoods.Web.Data;
using Orofoods.Web.Integrations.Erp.Wmc;
using Orofoods.Web.Models.Payments;
using Orofoods.Web.ViewModels.Finance;

namespace Orofoods.Web.Services.Payments;

public interface IPointReceivablesReportQuery
{
    Task<PointReceivablesReport> BuildAsync(PointReceivablesFilter filter, CancellationToken cancellationToken = default);
}

public sealed class PointReceivablesReportQuery(
    ApplicationDbContext db,
    TimeProvider timeProvider,
    IWmcPointReceivablesReader? wmcReader = null) : IPointReceivablesReportQuery
{
    public async Task<PointReceivablesReport> BuildAsync(PointReceivablesFilter filter, CancellationToken cancellationToken = default)
    {
        filter = PointReceivablesDateRange.Normalize(filter, timeProvider.GetUtcNow());
        var from = filter.DateFrom!.Value;
        var to = filter.DateTo!.Value;
        if (from > to)
            return new(from, to, []);

        var (startUtc, endExclusiveUtc) = PointReceivablesDateRange.ToUtcBounds(from, to);
        var startUtcTicks = startUtc.UtcTicks;
        var endExclusiveUtcTicks = endExclusiveUtc.UtcTicks;
        var paymentsQuery = db.MercadoPagoPointReceivables.AsNoTracking()
            .Where(payment => payment.OperationType == "pos_payment")
            .Where(payment => payment.PaymentDateUtcTicks >= startUtcTicks
                && payment.PaymentDateUtcTicks < endExclusiveUtcTicks);

        if (!string.IsNullOrWhiteSpace(filter.Status))
            paymentsQuery = paymentsQuery.Where(payment => payment.Status == filter.Status);
        if (filter.AssociationResult is { } associationResult)
            paymentsQuery = paymentsQuery.Where(payment => payment.AssociationResult == associationResult);
        if (!string.IsNullOrWhiteSpace(filter.Romaneio))
            paymentsQuery = paymentsQuery.Where(payment => payment.RomaneioNumber != null
                && payment.RomaneioNumber.Contains(filter.Romaneio));

        var payments = await paymentsQuery
            .OrderByDescending(payment => payment.PaymentDateUtcTicks)
            .ThenByDescending(payment => payment.PaymentId)
            .ToListAsync(cancellationToken);

        var assignments = await db.DriverPaymentTerminalAssignments.AsNoTracking()
            .Where(assignment => assignment.PaymentTerminal != null
                && assignment.PaymentTerminal.Provider == PaymentTerminalProvider.MercadoPago)
            .Include(assignment => assignment.Driver)
            .Include(assignment => assignment.PaymentTerminal)
            .ToListAsync(cancellationToken);

        var rows = payments.Select(payment => ToRow(payment, assignments))
            .Where(row => filter.DriverId is null || row.DriverId == filter.DriverId)
            .ToArray();

        var wmcResult = wmcReader is null
            ? new WmcPointReceivablesReadResult(WmcPointReceivablesReadStatus.Disabled, [])
            : await wmcReader.ReadAsync(filter, cancellationToken);

        return new PointReceivablesReport(from, to, rows)
        {
            WmcInvoices = wmcResult.Invoices,
            WmcReadStatus = wmcResult.Status
        };
    }

    private PointReceivableRow ToRow(MercadoPagoPointReceivable payment, IReadOnlyList<DriverPaymentTerminalAssignment> assignments)
    {
        var paymentDate = payment.DateApproved ?? payment.DateCreated;
        var assignmentMatches = string.IsNullOrWhiteSpace(payment.TerminalId)
            ? []
            : assignments.Where(assignment =>
                    string.Equals(assignment.PaymentTerminal?.DeviceId, payment.TerminalId, StringComparison.Ordinal)
                    && assignment.StartedAt <= paymentDate.UtcDateTime
                    && (assignment.EndedAt is null || assignment.EndedAt > paymentDate.UtcDateTime))
                .Take(2)
                .ToArray();
        var driver = assignmentMatches.Length == 1 ? assignmentMatches[0].Driver : null;
        var associationResult = string.IsNullOrWhiteSpace(payment.TerminalId)
            ? MercadoPagoPointAssociationResult.OriginUnidentified
            : payment.AssociationResult;

        return new PointReceivableRow(
            payment.PaymentId,
            payment.MercadoPagoOrderId,
            payment.OrofoodsOrderId,
            payment.OrofoodsPaymentAttemptId,
            PointReceivablesDateRange.ToSaoPaulo(paymentDate),
            string.IsNullOrWhiteSpace(payment.TerminalId) ? "Origem não identificada" : payment.TerminalId,
            payment.PosId,
            payment.StoreId,
            payment.Origin == MercadoPagoPointOrigin.OrofoodsInitiated
                ? "Iniciado pelo Orofoods"
                : "Point sem referência Orofoods",
            payment.PaymentType switch
            {
                "credit_card" => "Crédito",
                "debit_card" => "Débito",
                "prepaid_card" => "Pré-pago",
                "voucher_card" => "Benefício",
                "bank_transfer" => "Transferência",
                "pix" => "Pix",
                null or "" => "Não informado",
                _ => "Outro"
            },
            payment.GrossAmount,
            payment.FeeAmount,
            payment.NetAmount,
            payment.RefundedAmount,
            payment.Status,
            associationResult switch
            {
                MercadoPagoPointAssociationResult.SuggestedInvoice => "NF sugerida",
                MercadoPagoPointAssociationResult.Ambiguous => "Ambígua",
                MercadoPagoPointAssociationResult.NoMatch => "Sem correspondência",
                MercadoPagoPointAssociationResult.OriginUnidentified => "Origem não identificada",
                _ => "Associação desativada"
            },
            driver?.Id,
            driver?.Name,
            payment.RomaneioNumber,
            payment.SuggestedInvoiceId);
    }
}
