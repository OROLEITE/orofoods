using System.Data.Common;
using System.Globalization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Orofoods.Web.ViewModels.Finance;

namespace Orofoods.Web.Integrations.Erp.Wmc;

public enum WmcPointReceivablesReadStatus
{
    Disabled,
    Available,
    Unavailable
}

public sealed record WmcPointReceivablesReadResult(
    WmcPointReceivablesReadStatus Status,
    IReadOnlyList<WmcPointInvoiceRow> Invoices);

public interface IWmcPointReceivablesReader
{
    Task<WmcPointReceivablesReadResult> ReadAsync(
        PointReceivablesFilter filter,
        CancellationToken cancellationToken = default);
}

/// <summary>Reads authorized, non-cancelled WMC invoices through the existing SELECT-only Firebird reader.</summary>
public sealed class WmcPointReceivablesReader(
    IWmcFirebirdReader reader,
    IOptions<WmcFirebirdOptions> firebirdOptions,
    IOptions<WmcPointReceivablesOptions> reportOptions,
    IHostEnvironment environment,
    ILogger<WmcPointReceivablesReader> logger) : IWmcPointReceivablesReader
{
    public const string AuthorizedNfeStatus = "Autorizado o uso da NF-e";

    public async Task<WmcPointReceivablesReadResult> ReadAsync(
        PointReceivablesFilter filter,
        CancellationToken cancellationToken = default)
    {
        if ((!environment.IsStaging() && !environment.IsProduction())
            || !reportOptions.Value.Enabled
            || !firebirdOptions.Value.Enabled)
            return new(WmcPointReceivablesReadStatus.Disabled, []);

        if (filter.DateFrom is not { } dateFrom || filter.DateTo is not { } dateTo || dateFrom > dateTo)
            return new(WmcPointReceivablesReadStatus.Available, []);

        var predicates = new List<string>();
        var parameters = new Dictionary<string, object?>
        {
            ["DATA_INICIAL"] = dateFrom.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
            ["DATA_FINAL_EXCLUSIVA"] = dateTo.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
            ["STATUS_NFE_AUTORIZADO"] = AuthorizedNfeStatus
        };

        if (!string.IsNullOrWhiteSpace(filter.Romaneio))
        {
            predicates.Add("AND TRIM(CAST(R.NROROMANEIO AS VARCHAR(80))) CONTAINING @NROROMANEIO");
            parameters["NROROMANEIO"] = filter.Romaneio.Trim();
        }
        if (!string.IsNullOrWhiteSpace(filter.WmcDriverCode))
        {
            predicates.Add("AND TRIM(CAST(R.NROMOTORISTA AS VARCHAR(80))) = @NROMOTORISTA");
            parameters["NROMOTORISTA"] = filter.WmcDriverCode.Trim();
        }

        var sql = $"""
            SELECT DISTINCT
                R.NROROMANEIO,
                R.DATA AS DATA_ROMANEIO,
                R.NROMOTORISTA,
                RP.NROPEDIDO,
                P.NROVENDA,
                F.NRODOCUMENTO,
                F.CODCLIENTE,
                F.DATA AS DATA_FATURAMENTO,
                F.VALTOTAL,
                F.CODCPAGTO,
                C.DESCRICAO AS CONDICAO_PAGAMENTO,
                F.STATUS_NFE,
                F.DATACANCELAMENTO
            FROM ROMANEIO_DST R
            JOIN ROMANEIO_PED_DST RP
                ON RP.NROROMANEIO = R.NROROMANEIO
            JOIN PEDIDOS P
                ON P.NROPEDIDO = RP.NROPEDIDO
            JOIN FATURAMENTOS F
                ON F.NROVENDA = P.NROVENDA
            LEFT JOIN CPAGTO C
                ON C.CODCPAGTO = F.CODCPAGTO
            WHERE R.DATA >= @DATA_INICIAL
                AND R.DATA < @DATA_FINAL_EXCLUSIVA
                AND F.STATUS_NFE = @STATUS_NFE_AUTORIZADO
                AND F.DATACANCELAMENTO IS NULL
                {string.Join(Environment.NewLine + "    ", predicates)}
            ORDER BY R.DATA DESC, R.NROROMANEIO DESC
            """;

        try
        {
            var rows = await reader.QueryAsync(sql, Map, parameters, cancellationToken);
            // Mirror the SQL guard in memory so a malformed provider/test result cannot expose non-authorized rows.
            var invoices = rows
                .Where(invoice => string.Equals(invoice.NfeStatus, AuthorizedNfeStatus, StringComparison.OrdinalIgnoreCase)
                    && invoice.CancellationDate is null)
                .Distinct()
                .ToArray();
            return new(WmcPointReceivablesReadStatus.Available, invoices);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning("WMC Point receivables read failed. FailureType={FailureType}", exception.GetType().Name);
            return new(WmcPointReceivablesReadStatus.Unavailable, []);
        }
    }

    private static WmcPointInvoiceRow Map(DbDataReader row) => new(
        Text(row, "NROROMANEIO") ?? "",
        DateTimeValue(row, "DATA_ROMANEIO") ?? DateTime.MinValue,
        Text(row, "NROMOTORISTA"),
        Text(row, "NROPEDIDO"),
        Text(row, "NROVENDA"),
        Text(row, "NRODOCUMENTO"),
        Text(row, "CODCLIENTE"),
        DateTimeValue(row, "DATA_FATURAMENTO"),
        DecimalValue(row, "VALTOTAL"),
        Text(row, "CODCPAGTO"),
        Text(row, "CONDICAO_PAGAMENTO"),
        Text(row, "STATUS_NFE") ?? "",
        DateTimeValue(row, "DATACANCELAMENTO"));

    private static string? Text(DbDataReader row, string name)
    {
        var ordinal = row.GetOrdinal(name);
        return row.IsDBNull(ordinal)
            ? null
            : Convert.ToString(row.GetValue(ordinal), CultureInfo.InvariantCulture)?.Trim();
    }

    private static decimal? DecimalValue(DbDataReader row, string name)
    {
        var ordinal = row.GetOrdinal(name);
        return row.IsDBNull(ordinal)
            ? null
            : Convert.ToDecimal(row.GetValue(ordinal), CultureInfo.InvariantCulture);
    }

    private static DateTime? DateTimeValue(DbDataReader row, string name)
    {
        var ordinal = row.GetOrdinal(name);
        if (row.IsDBNull(ordinal))
            return null;

        var value = row.GetValue(ordinal);
        var date = value switch
        {
            DateTime dateTime => dateTime,
            DateTimeOffset dateTimeOffset => dateTimeOffset.DateTime,
            _ => Convert.ToDateTime(value, CultureInfo.InvariantCulture)
        };
        return DateTime.SpecifyKind(date, DateTimeKind.Unspecified);
    }
}
