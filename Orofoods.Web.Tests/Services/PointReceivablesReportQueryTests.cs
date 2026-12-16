using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Moq;
using Orofoods.Web.Integrations.Erp.Wmc;
using Orofoods.Web.Models.Delivery;
using Orofoods.Web.Models.Payments;
using Orofoods.Web.Services.Payments;
using Orofoods.Web.ViewModels.Finance;

namespace Orofoods.Web.Tests.Services;

public sealed class PointReceivablesDateRangeTests
{
    [Fact]
    public void Shortcuts_use_America_Sao_Paulo_calendar_dates_and_inclusive_end_day()
    {
        var now = new DateTimeOffset(2026, 12, 16, 2, 0, 0, TimeSpan.Zero);

        Assert.Equal(new DateOnly(2026, 12, 15), PointReceivablesDateRange.Normalize(new() { Range = "today" }, now).DateFrom);
        Assert.Equal(new DateOnly(2026, 12, 14), PointReceivablesDateRange.Normalize(new() { Range = "yesterday" }, now).DateFrom);
        var last7 = PointReceivablesDateRange.Normalize(new() { Range = "last7days" }, now);
        Assert.Equal(new DateOnly(2026, 12, 9), last7.DateFrom);
        Assert.Equal(new DateOnly(2026, 12, 15), last7.DateTo);
        var month = PointReceivablesDateRange.Normalize(new() { Range = "month" }, now);
        Assert.Equal(new DateOnly(2026, 12, 1), month.DateFrom);
        Assert.Equal(new DateOnly(2026, 12, 15), month.DateTo);

        var (start, endExclusive) = PointReceivablesDateRange.ToUtcBounds(new(2026, 12, 1), new(2026, 12, 15));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.Zero), start);
        Assert.Equal(new DateTimeOffset(2026, 12, 16, 3, 0, 0, TimeSpan.Zero), endExclusive);
    }
}

public sealed class PointReceivablesReportQueryTests
{
    [Fact]
    public async Task Report_includes_WMC_invoices_without_mapping_WMC_driver_code_to_local_driver_id()
    {
        await using var database = await TestDatabase.CreateAsync();
        var invoice = new WmcPointInvoiceRow("ROM-9", new DateTime(2026, 12, 1, 8, 0, 0), "0042",
            "PED-7", "VENDA-2", "NF-8", "CLIENTE-3", new DateTime(2026, 12, 1, 9, 0, 0), 250m,
            "24", "Condição diversa", WmcPointReceivablesReader.AuthorizedNfeStatus, null);
        var wmcReader = new Mock<IWmcPointReceivablesReader>();
        PointReceivablesFilter? observedFilter = null;
        wmcReader.Setup(reader => reader.ReadAsync(It.IsAny<PointReceivablesFilter>(), It.IsAny<CancellationToken>()))
            .Callback<PointReceivablesFilter, CancellationToken>((filter, _) => observedFilter = filter)
            .ReturnsAsync(new WmcPointReceivablesReadResult(WmcPointReceivablesReadStatus.Available, [invoice]));
        var query = new PointReceivablesReportQuery(database.Context,
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero)), wmcReader.Object);

        var report = await query.BuildAsync(new PointReceivablesFilter
        {
            DateFrom = new DateOnly(2026, 12, 1),
            DateTo = new DateOnly(2026, 12, 15),
            WmcDriverCode = "0042",
            Romaneio = "ROM-9"
        });

        var wmcRow = Assert.Single(report.WmcInvoices);
        Assert.Empty(report.Rows);
        Assert.Equal(WmcPointReceivablesReadStatus.Available, report.WmcReadStatus);
        Assert.Equal("0042", wmcRow.WmcDriverCode);
        Assert.Equal("0042", observedFilter?.WmcDriverCode);
    }

    [Fact]
    public async Task Query_applies_date_status_romaneio_association_and_historical_driver_filters()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var driver = new Driver { Name = "Motorista teste", IsActive = true };
        var terminal = new PaymentTerminal { Provider = PaymentTerminalProvider.MercadoPago, DeviceId = "DEVICE-1", IsActive = true };
        db.AddRange(driver, terminal);
        await db.SaveChangesAsync();
        db.DriverPaymentTerminalAssignments.Add(new DriverPaymentTerminalAssignment
        {
            DriverId = driver.Id,
            PaymentTerminalId = terminal.Id,
            StartedAt = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc)
        });
        db.MercadoPagoPointReceivables.AddRange(
            Record("approved-1", new DateTimeOffset(2026, 12, 2, 2, 59, 59, TimeSpan.Zero), "approved", "ROM-ABC", MercadoPagoPointAssociationResult.Disabled),
            Record("rejected-1", new DateTimeOffset(2026, 12, 2, 3, 0, 0, TimeSpan.Zero), "rejected", "ROM-ABC", MercadoPagoPointAssociationResult.Disabled),
            Record("outside-1", new DateTimeOffset(2026, 12, 3, 3, 0, 0, TimeSpan.Zero), "approved", "ROM-ABC", MercadoPagoPointAssociationResult.Disabled),
            Record("different-romaneio", new DateTimeOffset(2026, 12, 2, 2, 30, 0, TimeSpan.Zero), "approved", "ROM-OTHER", MercadoPagoPointAssociationResult.Ambiguous));
        await db.SaveChangesAsync();

        var query = new PointReceivablesReportQuery(db,
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero)));
        var report = await query.BuildAsync(new PointReceivablesFilter
        {
            DateFrom = new DateOnly(2026, 12, 1),
            DateTo = new DateOnly(2026, 12, 1),
            DriverId = driver.Id,
            Romaneio = "ABC",
            Status = "approved",
            AssociationResult = MercadoPagoPointAssociationResult.Disabled
        });

        var row = Assert.Single(report.Rows);
        Assert.Equal("approved-1", row.PaymentId);
        Assert.Equal(driver.Id, row.DriverId);
        Assert.Equal("Motorista teste", row.DriverName);
        Assert.Equal("ROM-ABC", row.RomaneioNumber);
    }

    private static MercadoPagoPointReceivable Record(
        string paymentId, DateTimeOffset date, string status, string romaneio, MercadoPagoPointAssociationResult association) =>
        new()
        {
            PaymentId = paymentId,
            DateCreated = date,
            DateApproved = date,
            DateLastUpdated = date,
            PaymentDateUtcTicks = date.UtcTicks,
            Status = status,
            OperationType = "pos_payment",
            TerminalId = "DEVICE-1",
            PosId = "POS-1",
            RomaneioNumber = romaneio,
            GrossAmount = 100m,
            FeeAmount = 3m,
            NetAmount = 97m,
            Origin = MercadoPagoPointOrigin.PointWithoutOrofoodsReference,
            AssociationResult = association
        };
}
