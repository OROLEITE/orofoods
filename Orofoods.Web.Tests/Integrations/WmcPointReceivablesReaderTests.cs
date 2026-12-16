using System.Data;
using System.Data.Common;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Orofoods.Web.Integrations.Erp.Wmc;
using Orofoods.Web.Services.Payments;
using Orofoods.Web.Tests.Services;
using Orofoods.Web.ViewModels.Finance;

namespace Orofoods.Web.Tests.Integrations;

public sealed class WmcPointReceivablesReaderTests
{
    [Fact]
    public async Task Reads_only_authorized_uncancelled_invoices_with_parameterized_dates_and_filters()
    {
        var firebird = new CapturingFirebirdReader(CreateRows());
        var reader = CreateReader(firebird);

        var result = await reader.ReadAsync(new PointReceivablesFilter
        {
            DateFrom = new DateOnly(2026, 12, 1),
            DateTo = new DateOnly(2026, 12, 15),
            WmcDriverCode = " M-9 ",
            Romaneio = " R-1 "
        });

        Assert.Equal(WmcPointReceivablesReadStatus.Available, result.Status);
        Assert.Equal(2, result.Invoices.Count);
        Assert.Equal(new[] { "NF-101", "NF-102" }, result.Invoices.Select(invoice => invoice.InvoiceNumber));
        Assert.All(result.Invoices, invoice => Assert.Equal("M-9", invoice.WmcDriverCode));
        Assert.All(result.Invoices, invoice => Assert.Equal("Autorizado o uso da NF-e", invoice.NfeStatus));
        Assert.All(result.Invoices, invoice => Assert.Null(invoice.CancellationDate));

        Assert.StartsWith("SELECT DISTINCT", firebird.Sql.TrimStart(), StringComparison.OrdinalIgnoreCase);
        var sql = string.Join(' ', firebird.Sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("JOIN ROMANEIO_PED_DST RP ON RP.NROROMANEIO = R.NROROMANEIO", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("JOIN PEDIDOS P ON P.NROPEDIDO = RP.NROPEDIDO", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("JOIN FATURAMENTOS F ON F.NROVENDA = P.NROVENDA", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LEFT JOIN CPAGTO C ON C.CODCPAGTO = F.CODCPAGTO", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("R.DATA >= @DATA_INICIAL", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("R.DATA < @DATA_FINAL_EXCLUSIVA", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("F.STATUS_NFE = @STATUS_NFE_AUTORIZADO", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("F.DATACANCELAMENTO IS NULL", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("@NROMOTORISTA", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("@NROROMANEIO", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CODCPAGTO = 61", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("UPDATE ", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("INSERT ", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DELETE ", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Unspecified), firebird.Parameters!["DATA_INICIAL"]);
        Assert.Equal(new DateTime(2026, 12, 16, 0, 0, 0, DateTimeKind.Unspecified), firebird.Parameters["DATA_FINAL_EXCLUSIVA"]);
        Assert.Equal("M-9", firebird.Parameters["NROMOTORISTA"]);
        Assert.Equal("R-1", firebird.Parameters["NROROMANEIO"]);
        Assert.Equal(WmcPointReceivablesReader.AuthorizedNfeStatus, firebird.Parameters["STATUS_NFE_AUTORIZADO"]);
    }

    [Fact]
    public async Task Production_read_stays_disabled_until_both_explicit_flags_are_enabled()
    {
        var firebird = new CapturingFirebirdReader(CreateRows());
        var disabledByReportFlag = CreateReader(firebird, wmcReadEnabled: false, environmentName: "Production");
        var reportFlagResult = await disabledByReportFlag.ReadAsync(new PointReceivablesFilter
        {
            DateFrom = new DateOnly(2026, 12, 1),
            DateTo = new DateOnly(2026, 12, 15)
        });

        Assert.Equal(WmcPointReceivablesReadStatus.Disabled, reportFlagResult.Status);
        Assert.Equal(0, firebird.Calls);

        var disabledByFirebirdFlag = CreateReader(
            firebird,
            firebirdEnabled: false,
            environmentName: "Production");
        var firebirdFlagResult = await disabledByFirebirdFlag.ReadAsync(new PointReceivablesFilter
        {
            DateFrom = new DateOnly(2026, 12, 1),
            DateTo = new DateOnly(2026, 12, 15)
        });

        Assert.Equal(WmcPointReceivablesReadStatus.Disabled, firebirdFlagResult.Status);
        Assert.Equal(0, firebird.Calls);
    }

    [Fact]
    public async Task Production_reads_WMC_invoices_when_both_explicit_flags_are_enabled()
    {
        var firebird = new CapturingFirebirdReader(CreateRows());
        var reader = CreateReader(firebird, environmentName: "Production");

        var result = await reader.ReadAsync(new PointReceivablesFilter
        {
            DateFrom = new DateOnly(2026, 12, 1),
            DateTo = new DateOnly(2026, 12, 15)
        });

        Assert.Equal(WmcPointReceivablesReadStatus.Available, result.Status);
        Assert.Equal(new[] { "NF-101", "NF-102" }, result.Invoices.Select(invoice => invoice.InvoiceNumber));
        Assert.Equal(1, firebird.Calls);
    }

    [Fact]
    public void WMC_report_read_is_disabled_by_default()
    {
        Assert.False(new WmcPointReceivablesOptions().Enabled);
        Assert.False(new WmcFirebirdOptions().Enabled);
    }

    private static WmcPointReceivablesReader CreateReader(
        CapturingFirebirdReader reader,
        bool wmcReadEnabled = true,
        bool firebirdEnabled = true,
        string environmentName = "Staging") =>
        new(
            reader,
            Options.Create(new WmcFirebirdOptions { Enabled = firebirdEnabled }),
            Options.Create(new WmcPointReceivablesOptions { Enabled = wmcReadEnabled }),
            new TestHostEnvironment(environmentName),
            NullLogger<WmcPointReceivablesReader>.Instance);

    private static DataTable CreateRows()
    {
        var table = new DataTable();
        table.Columns.Add("NROROMANEIO", typeof(string));
        table.Columns.Add("DATA_ROMANEIO", typeof(DateTime));
        table.Columns.Add("NROMOTORISTA", typeof(string));
        table.Columns.Add("NROPEDIDO", typeof(string));
        table.Columns.Add("NROVENDA", typeof(string));
        table.Columns.Add("NRODOCUMENTO", typeof(string));
        table.Columns.Add("CODCLIENTE", typeof(string));
        table.Columns.Add("DATA_FATURAMENTO", typeof(DateTime));
        table.Columns.Add("VALTOTAL", typeof(decimal));
        table.Columns.Add("CODCPAGTO", typeof(string));
        table.Columns.Add("CONDICAO_PAGAMENTO", typeof(string));
        table.Columns.Add("STATUS_NFE", typeof(string));
        table.Columns.Add("DATACANCELAMENTO", typeof(DateTime));
        var invoiceDate = new DateTime(2026, 12, 1, 9, 0, 0);
        object[] authorized = ["R-1", invoiceDate, "M-9", "P-1", "V-1", "NF-101", "C-1", invoiceDate, 100m, "2", "30 dias", WmcPointReceivablesReader.AuthorizedNfeStatus, DBNull.Value];
        table.Rows.Add(authorized);
        table.Rows.Add(authorized.ToArray()); // duplicated join result
        table.Rows.Add("R-1", invoiceDate, "M-9", "P-2", "V-2", "NF-102", "C-1", invoiceDate, 120m, "24", "Outra condição", WmcPointReceivablesReader.AuthorizedNfeStatus, DBNull.Value);
        table.Rows.Add("R-1", invoiceDate, "M-9", "P-3", "V-3", "NF-CANCELADA", "C-1", invoiceDate, 80m, "5", "Condição", WmcPointReceivablesReader.AuthorizedNfeStatus, invoiceDate);
        table.Rows.Add("R-1", invoiceDate, "M-9", "P-4", "V-4", "NF-OUTRO-STATUS", "C-1", invoiceDate, 90m, "5", "Condição", "Cancelado o uso da NF-e", DBNull.Value);
        return table;
    }

    private sealed class CapturingFirebirdReader(DataTable table) : IWmcFirebirdReader
    {
        public string Sql { get; private set; } = "";
        public IReadOnlyDictionary<string, object?>? Parameters { get; private set; }
        public int Calls { get; private set; }

        public Task<IReadOnlyList<T>> QueryAsync<T>(string sql, Func<DbDataReader, T> map,
            IReadOnlyDictionary<string, object?>? parameters = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            Sql = sql;
            Parameters = parameters;
            using var rows = table.CreateDataReader();
            var result = new List<T>();
            while (rows.Read()) result.Add(map(rows));
            return Task.FromResult<IReadOnlyList<T>>(result);
        }

        public Task<bool> CanConnectAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    }
}
