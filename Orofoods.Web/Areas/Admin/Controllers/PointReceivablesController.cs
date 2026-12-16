using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Orofoods.Web.Data;
using Orofoods.Web.Models.Payments;
using Orofoods.Web.Services.Payments;
using Orofoods.Web.ViewModels.Finance;

namespace Orofoods.Web.Areas.Admin.Controllers;

[Area("Admin"), Authorize(Roles = "Administrador")]
public sealed class PointReceivablesController(
    ApplicationDbContext db,
    IPointReceivablesReportQuery reportQuery,
    IPointReceivablesReportExporter exporter,
    IOptions<PointReceivablesOptions> options,
    TimeProvider timeProvider) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(
        DateOnly? dateFrom,
        DateOnly? dateTo,
        int? driverId,
        string? wmcDriverCode,
        string? romaneio,
        string? status,
        MercadoPagoPointAssociationResult? associationResult,
        string? range,
        CancellationToken cancellationToken)
    {
        var filter = BuildFilter(dateFrom, dateTo, driverId, wmcDriverCode, romaneio, status, associationResult, range);
        var report = await reportQuery.BuildAsync(filter, cancellationToken);
        var drivers = await db.Drivers.AsNoTracking()
            .OrderBy(driver => driver.Name)
            .Select(driver => new SelectListItem(driver.Name, driver.Id.ToString(), driver.Id == driverId))
            .ToListAsync(cancellationToken);

        return View(new PointReceivablesReportViewModel
        {
            Filter = filter,
            Report = report,
            Drivers = drivers,
            SyncEnabled = options.Value.SyncEnabled,
            AssociationEnabled = false
        });
    }

    [HttpGet]
    public async Task<IActionResult> Excel(
        DateOnly? dateFrom, DateOnly? dateTo, int? driverId, string? wmcDriverCode, string? romaneio, string? status,
        MercadoPagoPointAssociationResult? associationResult, string? range, CancellationToken cancellationToken)
    {
        var report = await reportQuery.BuildAsync(BuildFilter(dateFrom, dateTo, driverId, wmcDriverCode, romaneio, status, associationResult, range), cancellationToken);
        return File(exporter.ToExcel(report), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "recebimentos-point.xlsx");
    }

    [HttpGet]
    public async Task<IActionResult> Pdf(
        DateOnly? dateFrom, DateOnly? dateTo, int? driverId, string? wmcDriverCode, string? romaneio, string? status,
        MercadoPagoPointAssociationResult? associationResult, string? range, CancellationToken cancellationToken)
    {
        var report = await reportQuery.BuildAsync(BuildFilter(dateFrom, dateTo, driverId, wmcDriverCode, romaneio, status, associationResult, range), cancellationToken);
        return File(exporter.ToPdf(report), "application/pdf", "recebimentos-point.pdf");
    }

    private PointReceivablesFilter BuildFilter(
        DateOnly? dateFrom, DateOnly? dateTo, int? driverId, string? wmcDriverCode, string? romaneio, string? status,
        MercadoPagoPointAssociationResult? associationResult, string? range) =>
        PointReceivablesDateRange.Normalize(new PointReceivablesFilter
        {
            DateFrom = dateFrom,
            DateTo = dateTo,
            DriverId = driverId,
            WmcDriverCode = wmcDriverCode,
            Romaneio = romaneio,
            Status = status,
            AssociationResult = associationResult,
            Range = range
        }, timeProvider.GetUtcNow());
}
