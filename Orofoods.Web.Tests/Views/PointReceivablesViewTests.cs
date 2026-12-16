using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Orofoods.Web.Integrations.Erp.Wmc;
using Moq;
using Orofoods.Web.Areas.Admin.Controllers;
using Orofoods.Web.Data;
using Orofoods.Web.Models.Payments;
using Orofoods.Web.Services.Payments;
using Orofoods.Web.ViewModels.Finance;
using Orofoods.Web.Tests.Services;

namespace Orofoods.Web.Tests.Views;

public sealed class PointReceivablesViewTests
{
    [Fact]
    public void Report_is_admin_only_and_exposes_read_only_GET_actions()
    {
        var authorization = typeof(PointReceivablesController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.Equal("Administrador", authorization?.Roles);
        Assert.All(typeof(PointReceivablesController).GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Where(method => method.Name is "Index" or "Excel" or "Pdf"),
            method => Assert.NotNull(method.GetCustomAttribute<HttpGetAttribute>()));

        var controller = ReadWebFile("Areas", "Admin", "Controllers", "PointReceivablesController.cs");
        Assert.DoesNotContain("HttpPost", controller, StringComparison.Ordinal);
        Assert.DoesNotContain("SyncNow", controller, StringComparison.Ordinal);
    }

    [Fact]
    public void View_has_all_filters_shortcuts_export_links_and_cyan_dark_theme_styles()
    {
        var view = ReadWebFile("Areas", "Admin", "Views", "PointReceivables", "Index.cshtml");
        var navigation = ReadWebFile("Views", "Shared", "_AdminNavigation.cshtml");
        var styles = ReadWebFile("wwwroot", "css", "point-receivables.css");

        Assert.Contains("Administração / Financeiro", view);
        Assert.Contains("name=\"dateFrom\"", view);
        Assert.Contains("name=\"dateTo\"", view);
        Assert.Contains("name=\"driverId\"", view);
        Assert.Contains("name=\"wmcDriverCode\"", view);
        Assert.Contains("Motorista WMC (código)", view);
        Assert.Contains("NF-e autorizadas por romaneio", view);
        Assert.Contains("name=\"romaneio\"", view);
        Assert.Contains("name=\"status\"", view);
        Assert.Contains("name=\"associationResult\"", view);
        Assert.Contains("Últimos 7 dias", view);
        Assert.Contains("asp-action=\"Excel\"", view);
        Assert.Contains("asp-action=\"Pdf\"", view);
        Assert.Contains("NF sugerida", view);
        Assert.Contains("Ambígua", view);
        Assert.Contains("Sem correspondência", view);
        Assert.Contains("Origem não identificada", view);
        Assert.Contains("asp-controller=\"PointReceivables\"", navigation);
        Assert.Contains("#0891b2", styles);
        Assert.Contains("#111827", styles);
        Assert.DoesNotContain("payer.email", view, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("last_four", view, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Excel_and_Pdf_send_the_same_filters_to_the_report_query()
    {
        var query = new Mock<IPointReceivablesReportQuery>();
        var exporter = new Mock<IPointReceivablesReportExporter>();
        var captured = new List<PointReceivablesFilter>();
        var report = new PointReceivablesReport(new(2026, 12, 1), new(2026, 12, 15), []);
        query.Setup(service => service.BuildAsync(It.IsAny<PointReceivablesFilter>(), It.IsAny<CancellationToken>()))
            .Callback<PointReceivablesFilter, CancellationToken>((filter, _) => captured.Add(filter))
            .ReturnsAsync(report);
        exporter.Setup(service => service.ToExcel(report)).Returns([1, 2, 3]);
        exporter.Setup(service => service.ToPdf(report)).Returns([4, 5, 6]);
        await using var db = await CreateDatabaseAsync();
        var controller = new PointReceivablesController(db, query.Object, exporter.Object,
            Options.Create(new PointReceivablesOptions()), new FixedTimeProvider(DateTimeOffset.UtcNow));

        var from = new DateOnly(2026, 12, 1);
        var to = new DateOnly(2026, 12, 15);
        await controller.Excel(from, to, 7, "WMC-42", "ROM-1", "approved", MercadoPagoPointAssociationResult.NoMatch, null, default);
        await controller.Pdf(from, to, 7, "WMC-42", "ROM-1", "approved", MercadoPagoPointAssociationResult.NoMatch, null, default);

        Assert.Equal(2, captured.Count);
        Assert.Equal(captured[0].DateFrom, captured[1].DateFrom);
        Assert.Equal(captured[0].DateTo, captured[1].DateTo);
        Assert.Equal(captured[0].DriverId, captured[1].DriverId);
        Assert.Equal("WMC-42", captured[0].WmcDriverCode);
        Assert.Equal(captured[0].WmcDriverCode, captured[1].WmcDriverCode);
        Assert.Equal(captured[0].Romaneio, captured[1].Romaneio);
        Assert.Equal(captured[0].Status, captured[1].Status);
        Assert.Equal(captured[0].AssociationResult, captured[1].AssociationResult);
    }

    [Fact]
    public async Task Index_keeps_historical_inactive_driver_selected_in_filter()
    {
        await using var db = await CreateDatabaseAsync();
        var driver = new Orofoods.Web.Models.Delivery.Driver { Name = "Motorista inativo", IsActive = false };
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var query = new Mock<IPointReceivablesReportQuery>();
        var report = new PointReceivablesReport(new(2026, 12, 1), new(2026, 12, 15), []);
        query.Setup(service => service.BuildAsync(It.IsAny<PointReceivablesFilter>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(report);
        var controller = new PointReceivablesController(db, query.Object, Mock.Of<IPointReceivablesReportExporter>(),
            Options.Create(new PointReceivablesOptions()), new FixedTimeProvider(DateTimeOffset.UtcNow));

        var result = Assert.IsType<ViewResult>(await controller.Index(
            new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 15), driver.Id, null, null, null, null, null, default));
        var model = Assert.IsType<PointReceivablesReportViewModel>(result.Model);

        var selected = Assert.Single(model.Drivers);
        Assert.Equal("Motorista inativo", selected.Text);
        Assert.True(selected.Selected);
    }

    [Fact]
    public void Xlsx_and_pdf_exports_contain_report_fields_without_cardholder_data()
    {
        var row = new PointReceivableRow(
            "123456", "ORD-10", 42, 7, new DateTimeOffset(2026, 12, 1, 14, 0, 0, TimeSpan.FromHours(-3)),
            "Origem não identificada", "POS-1", "STORE-1", "Point sem referência Orofoods", "Crédito",
            100m, 3m, 97m, 0m, "approved", "Associação desativada", 7, "Motorista de teste", null, null);
        var exporter = new PointReceivablesReportExporter();
        var wmcInvoice = new WmcPointInvoiceRow("ROM-1", new DateTime(2026, 12, 1, 8, 0, 0), "M-WMC-7",
            "PED-1", "VENDA-1", "NF-101", "CLI-2", new DateTime(2026, 12, 1, 9, 0, 0), 120m,
            "24", "Outra condição", "Autorizado o uso da NF-e", null);
        var report = new PointReceivablesReport(new(2026, 12, 1), new(2026, 12, 15), [row])
        {
            WmcInvoices = [wmcInvoice],
            WmcReadStatus = WmcPointReceivablesReadStatus.Available
        };

        var excel = exporter.ToExcel(report);
        using (var archive = new System.IO.Compression.ZipArchive(new MemoryStream(excel)))
        using (var reader = new StreamReader(archive.GetEntry("xl/worksheets/sheet1.xml")!.Open()))
        {
            var worksheet = reader.ReadToEnd();
            Assert.Contains("123456", worksheet);
            Assert.Contains("ID tentativa Orofoods", worksheet);
            Assert.Contains(">7<", worksheet);
            Assert.Contains("STORE-1", worksheet);
            Assert.Contains("Loja", worksheet);
            Assert.Contains("Valor bruto", worksheet);
            Assert.Contains("Origem não identificada", worksheet);
            Assert.Contains("NF-e autorizadas no WMC", worksheet);
            Assert.Contains("M-WMC-7", worksheet);
            Assert.Contains("NF-101", worksheet);
            Assert.Contains("Outra condição", worksheet);
            Assert.DoesNotContain("payer", worksheet, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("card_number", worksheet, StringComparison.OrdinalIgnoreCase);
        }

        var pdf = Encoding.Latin1.GetString(exporter.ToPdf(report));
        Assert.StartsWith("%PDF-1.4", pdf, StringComparison.Ordinal);
        Assert.Contains("123456", pdf, StringComparison.Ordinal);
        Assert.Contains("Orofoods 42/7", pdf, StringComparison.Ordinal);
        Assert.Contains("M-WMC-7", pdf, StringComparison.Ordinal);
        Assert.Contains("NF-101", pdf, StringComparison.Ordinal);
        Assert.Contains("Transacoes: 1", pdf, StringComparison.Ordinal);
        Assert.DoesNotContain("payer", pdf, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("card_number", pdf, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<ApplicationDbContext> CreateDatabaseAsync()
    {
        var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        var db = new ApplicationDbContext(options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private static string ReadWebFile(params string[] path)
    {
        var projectPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Orofoods.Web"));
        return File.ReadAllText(Path.Combine(new[] { projectPath }.Concat(path).ToArray()));
    }
}
