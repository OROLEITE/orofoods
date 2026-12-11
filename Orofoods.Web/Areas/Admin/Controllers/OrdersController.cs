using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using System.Security.Claims;
using Orofoods.Web.Api;
using Orofoods.Web.Data;
using Orofoods.Web.Services.Orders;
using Orofoods.Web.Services.Customers;
using Orofoods.Web.Services.Integrations;
using Orofoods.Web.Services.Payments;

namespace Orofoods.Web.Areas.Admin.Controllers;

[Area("Admin"), Authorize(Roles = "Administrador")]
public class OrdersController(
    ApplicationDbContext db,
    AdminOrderService service,
    WmcManualExportService wmcManualExportService,
    IPointPaymentOrchestrationService pointPaymentService,
    IOptions<MercadoPagoPointOptions> pointOptions,
    IOptions<PaymentEligibilityOptions> paymentOptions,
    IHostEnvironment hostEnvironment,
    CustomerCnpjSnapshotCorrectionService? customerCnpjSnapshotCorrectionService = null,
    TimeProvider? timeProvider = null) : Controller
{
    private static readonly TimeZoneInfo SaoPauloTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    public async Task<IActionResult> Index(
        string? q = null,
        string? status = null,
        string sort = "date",
        string direction = "desc",
        int page = 1,
        DateOnly? fromDate = null,
        DateOnly? toDate = null,
        string? wmcStatus = null,
        string? scope = null)
    {
        var awaitingActionScope = string.Equals(scope, "awaiting-action", StringComparison.OrdinalIgnoreCase);
        if (!fromDate.HasValue && !toDate.HasValue && !awaitingActionScope)
        {
            var nowUtc = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
            var localToday = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, SaoPauloTimeZone).Date;
            fromDate = new DateOnly(localToday.Year, localToday.Month, 1);
            toDate = fromDate.Value.AddMonths(1).AddDays(-1);
        }

        IQueryable<Order> query = db.Orders.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.Number.Contains(q) || x.Customer!.TradeName.Contains(q));
        if (Enum.TryParse<OrderStatus>(status, true, out var parsed)) query = query.Where(x => x.Status == parsed);
        if (awaitingActionScope) query = query.Where(AdminOrderMonitorQueries.AwaitingAction);

        var invalidDateRange = fromDate.HasValue && toDate.HasValue && fromDate.Value > toDate.Value;
        if (invalidDateRange)
        {
            ModelState.AddModelError(nameof(toDate), "A data final deve ser igual ou posterior à data inicial.");
            query = query.Where(_ => false);
        }
        else
        {
            if (fromDate.HasValue) query = query.Where(order => order.CreatedAt >= SaoPauloDateStartUtc(fromDate.Value));
            if (toDate.HasValue && toDate.Value < DateOnly.MaxValue)
                query = query.Where(order => order.CreatedAt < SaoPauloDateStartUtc(toDate.Value.AddDays(1)));
        }

        query = AdminOrderMonitorQueries.ApplyWmcStatus(query, wmcStatus);

        var totalItems = await query.CountAsync();
        var awaitingActionCount = await query.CountAsync(AdminOrderMonitorQueries.AwaitingAction);
        var wmcAwaitingConfirmationCount = await query.CountAsync(AdminOrderMonitorQueries.WmcAwaitingConfirmation);
        var wmcAttentionCount = await query.CountAsync(AdminOrderMonitorQueries.WmcNeedsAttention);

        var descending = !string.Equals(direction, "asc", StringComparison.OrdinalIgnoreCase);
        query = (sort.ToLowerInvariant(), descending) switch
        {
            ("number", false) => query.OrderBy(x => x.Number),
            ("number", true) => query.OrderByDescending(x => x.Number),
            ("customer", false) => query.OrderBy(x => x.Customer!.TradeName),
            ("customer", true) => query.OrderByDescending(x => x.Customer!.TradeName),
            ("status", false) => query.OrderBy(x => x.Status),
            ("status", true) => query.OrderByDescending(x => x.Status),
            ("total", false) => query.OrderBy(x => x.Total),
            ("total", true) => query.OrderByDescending(x => x.Total),
            ("date", false) => query.OrderBy(x => x.CreatedAt),
            _ => query.OrderByDescending(x => x.CreatedAt)
        };

        var request = new PageRequest(page, 25);
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalItems / (double)request.PageSize));
        if (request.Page > totalPages) request = new PageRequest(totalPages, request.PageSize);
        var orders = await query
            .AsSplitQuery()
            .Include(x => x.Customer)
            .Include(x => x.PaymentTerm)
            .Include(x => x.Items).ThenInclude(x => x.Product)
            .Include(x => x.WmcOrderExportState).ThenInclude(x => x!.CurrentArtifact)
            .Include(x => x.WmcExportAudits)
            .Skip(request.Skip).Take(request.PageSize).ToListAsync();

        ViewData["WmcManualExportEligibleOrderIds"] = orders
            .Where(wmcManualExportService.CanManuallyExport)
            .Select(order => order.Id)
            .ToHashSet();
        ViewData["DeliveredWmcPendingOrderIds"] = orders
            .Where(order => order.Status == OrderStatus.Delivered && AdminOrderMonitorQueries.HasUnresolvedWmcExport(order))
            .Select(order => order.Id)
            .ToHashSet();

        ViewBag.Query = q;
        ViewBag.Status = status;
        ViewBag.Sort = sort;
        ViewBag.Direction = descending ? "desc" : "asc";
        ViewBag.FromDate = fromDate;
        ViewBag.ToDate = toDate;
        ViewBag.WmcStatus = wmcStatus;
        ViewBag.Scope = awaitingActionScope ? "awaiting-action" : null;
        ViewBag.DateRangeError = invalidDateRange ? ModelState[nameof(toDate)]?.Errors.FirstOrDefault()?.ErrorMessage : null;
        ViewBag.TotalOrders = totalItems;
        ViewBag.AwaitingActionCount = awaitingActionCount;
        ViewBag.WmcAwaitingConfirmationCount = wmcAwaitingConfirmationCount;
        ViewBag.WmcAttentionCount = wmcAttentionCount;
        ViewBag.PagedResult = new PagedResult<Order>(orders, request.Page, request.PageSize, totalItems);
        return View(orders);
    }

    private static DateTime SaoPauloDateStartUtc(DateOnly localDate)
    {
        var localMidnight = localDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(localMidnight, SaoPauloTimeZone);
    }

    public async Task<IActionResult> Details(int id)
    {
        var order = await db.Orders.AsNoTracking().Include(x => x.Customer).Include(x => x.Items).ThenInclude(x => x.Product).ThenInclude(x => x!.WmcUnits)
            .Include(x => x.DeliveryAddress).Include(x => x.PaymentTerm).Include(x => x.WmcOrderExportState)
            .Include(x => x.Payments).ThenInclude(x => x!.DriverPaymentTerminalAssignment).ThenInclude(x => x!.Driver)
            .Include(x => x.Payments).ThenInclude(x => x!.DriverPaymentTerminalAssignment).ThenInclude(x => x!.PaymentTerminal)
            .Include(x => x.StatusHistory).ThenInclude(x => x.ChangedByUser).Include(x => x.WmcExportAudits).AsSplitQuery().SingleOrDefaultAsync(x => x.Id == id);
        if (order is null) return NotFound();
        ViewBag.WmcManualExportDiagnostic = wmcManualExportService.DiagnoseManualExport(order);
        ViewBag.CanCorrectCustomerCnpjSnapshot = CustomerCnpjSnapshotCorrectionService.CanCorrectSnapshot(
            order.CustomerCnpjSnapshot,
            order.WmcOrderExportState,
            order.WmcExportAudits);
        var pointOperationsEnabled = IsPointOperationallyEnabled() && order.PaymentTerm?.Code == "CARD_ON_DELIVERY";
        ViewBag.PointPaymentEnabled = pointOperationsEnabled;
        ViewBag.PointNewChargesEnabled = pointOperationsEnabled && paymentOptions.Value.CardOnDeliveryEnabled;
        ViewBag.PointEligibleAssignments = pointOperationsEnabled
            ? await pointPaymentService.GetEligibleAssignmentsAsync()
            : [];
        var activeCardPayment = order.Payments.Where(payment => payment.Method == Orofoods.Web.Models.Payments.PaymentMethodType.CardOnDelivery
                && payment.Status is Orofoods.Web.Models.Payments.PaymentStatus.Pending or Orofoods.Web.Models.Payments.PaymentStatus.Processing or Orofoods.Web.Models.Payments.PaymentStatus.ActionRequired)
            .OrderByDescending(payment => payment.CreatedAt).ThenByDescending(payment => payment.Id).FirstOrDefault();
        var pointAssignments = ViewBag.PointEligibleAssignments as IReadOnlyList<Orofoods.Web.Models.Payments.DriverPaymentTerminalAssignment> ?? [];
        ViewBag.PointChargeBlockReason = order.Status is OrderStatus.Delivered or OrderStatus.Cancelled
            ? "Este pedido não aceita uma nova cobrança."
            : order.Total <= 0m
                ? "O valor do pedido não permite cobrança."
                : order.Payments.Any(payment => payment.Method == Orofoods.Web.Models.Payments.PaymentMethodType.CardOnDelivery
                    && payment.Status is Orofoods.Web.Models.Payments.PaymentStatus.Approved or Orofoods.Web.Models.Payments.PaymentStatus.Paid)
                    ? "O pagamento deste pedido já foi aprovado."
                    : activeCardPayment?.Gateway is not null and not "MercadoPagoPoint"
                        ? "Há uma tentativa ativa vinculada a outro meio de pagamento."
                        : activeCardPayment?.Gateway == "MercadoPagoPoint"
                            ? null
                            : pointAssignments.Count == 0
                                ? "Nenhum motorista ativo com um terminal Point autorizado neste ambiente associado. Cadastre ou reative o vínculo antes de cobrar."
                                : !paymentOptions.Value.CardOnDeliveryEnabled
                                    ? "Novas cobranças Cartão na Entrega estão suspensas. Tentativas existentes continuam disponíveis para consulta, cancelamento e conciliação."
                                    : null;
        ViewBag.PointAuditEvents = cardOnDeliveryPayments(order).Count == 0
            ? []
            : await db.PointPaymentAuditEvents.AsNoTracking().Where(x => x.OrderId == order.Id)
                .Include(x => x.AdminUser).OrderByDescending(x => x.OccurredAt).Take(20).ToListAsync();
        ViewBag.PointRequestKey = Guid.NewGuid().ToString("N");
        return View(order);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = "Administrador")]
    public async Task<IActionResult> CorrectCustomerCnpjSnapshot(int id, string? cnpj, string? reason, CancellationToken cancellationToken = default)
    {
        var correctionService = customerCnpjSnapshotCorrectionService ?? new CustomerCnpjSnapshotCorrectionService(db);
        var result = await correctionService.CorrectAsync(
            id,
            cnpj,
            reason,
            User.FindFirstValue(ClaimTypes.NameIdentifier),
            User.FindFirstValue(ClaimTypes.Email) ?? User.Identity?.Name,
            cancellationToken);
        if (result.Succeeded)
        {
            TempData["CustomerCnpjSnapshotMessage"] = "Snapshot fiscal do pedido atualizado com justificativa e auditoria.";
        }
        else
        {
            TempData["CustomerCnpjSnapshotError"] = result.ErrorMessage ?? "Não foi possível corrigir o snapshot fiscal do pedido.";
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> StartPointCharge(int id, int assignmentId, string requestKey, CancellationToken cancellationToken = default)
    {
        if (!IsPointOperationallyEnabled())
        {
            TempData["PointPaymentError"] = "As operações Mercado Pago Point estão desabilitadas neste ambiente.";
            return RedirectToAction(nameof(Details), new { id });
        }
        var result = await pointPaymentService.StartChargeAsync(id, assignmentId, requestKey, cancellationToken, User.FindFirstValue(ClaimTypes.NameIdentifier));
        if (result.Succeeded) TempData["PointPaymentMessage"] = "Cobrança enviada ao terminal Point autorizado. O status será atualizado automaticamente.";
        else TempData["PointPaymentError"] = result.ErrorMessage ?? "Não foi possível iniciar a cobrança.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> RefreshPointCharge(int id, int paymentId, CancellationToken cancellationToken = default) =>
        ReconcilePointCharge(id, paymentId, cancel: false, cancellationToken);

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> CancelPointCharge(int id, int paymentId, CancellationToken cancellationToken = default) =>
        ReconcilePointCharge(id, paymentId, cancel: true, cancellationToken);

    private async Task<IActionResult> ReconcilePointCharge(int orderId, int paymentId, bool cancel, CancellationToken cancellationToken)
    {
        if (!IsPointOperationallyEnabled())
        {
            TempData["PointPaymentError"] = "As operações Mercado Pago Point estão desabilitadas neste ambiente.";
            return RedirectToAction(nameof(Details), new { id = orderId });
        }
        var belongsToOrder = await db.Payments.AsNoTracking().AnyAsync(payment => payment.Id == paymentId
            && payment.OrderId == orderId && payment.Method == Orofoods.Web.Models.Payments.PaymentMethodType.CardOnDelivery
                    && payment.Gateway == "MercadoPagoPoint", cancellationToken);
        if (!belongsToOrder)
        {
            TempData["PointPaymentError"] = "A cobrança não pertence a este pedido.";
            return RedirectToAction(nameof(Details), new { id = orderId });
        }
        var result = cancel
            ? await pointPaymentService.CancelAsync(paymentId, cancellationToken, User.FindFirstValue(ClaimTypes.NameIdentifier))
            : await pointPaymentService.RefreshAsync(paymentId, cancellationToken, User.FindFirstValue(ClaimTypes.NameIdentifier));
        if (result.Succeeded) TempData["PointPaymentMessage"] = cancel ? "Solicitação de cancelamento enviada; status atualizado." : "Status da cobrança atualizado.";
        else TempData["PointPaymentError"] = result.ErrorMessage ?? "Não foi possível atualizar a cobrança.";
        return RedirectToAction(nameof(Details), new { id = orderId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> PollPointCharge(int id, int paymentId, CancellationToken cancellationToken = default)
    {
        if (!IsPointOperationallyEnabled()) return StatusCode(StatusCodes.Status409Conflict, new { message = "A atualização automática está indisponível neste ambiente." });
        var payment = await db.Payments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == paymentId && x.OrderId == id
            && x.Method == Orofoods.Web.Models.Payments.PaymentMethodType.CardOnDelivery && x.Gateway == "MercadoPagoPoint", cancellationToken);
        if (payment is null) return NotFound(new { message = "Tentativa de cobrança não encontrada." });

        var result = await pointPaymentService.RefreshAsync(paymentId, cancellationToken, User.FindFirstValue(ClaimTypes.NameIdentifier));
        var current = result.Payment ?? payment;
        var terminal = current.Status is Orofoods.Web.Models.Payments.PaymentStatus.Approved
            or Orofoods.Web.Models.Payments.PaymentStatus.Paid
            or Orofoods.Web.Models.Payments.PaymentStatus.Rejected
            or Orofoods.Web.Models.Payments.PaymentStatus.Cancelled
            or Orofoods.Web.Models.Payments.PaymentStatus.Expired
            or Orofoods.Web.Models.Payments.PaymentStatus.Refunded
            or Orofoods.Web.Models.Payments.PaymentStatus.Failed;
        return Json(new
        {
            succeeded = result.Succeeded,
            status = current.Status.ToString(),
            label = PointStatusLabel(current.Status),
            terminal,
            message = result.Succeeded ? null : result.ErrorMessage
        });
    }

    private static string PointStatusLabel(Orofoods.Web.Models.Payments.PaymentStatus status) => status switch
    {
        Orofoods.Web.Models.Payments.PaymentStatus.Pending => "Aguardando pagamento",
        Orofoods.Web.Models.Payments.PaymentStatus.Processing => "Aguardando terminal",
        Orofoods.Web.Models.Payments.PaymentStatus.ActionRequired => "Ação necessária no terminal",
        Orofoods.Web.Models.Payments.PaymentStatus.Approved or Orofoods.Web.Models.Payments.PaymentStatus.Paid => "Pagamento aprovado",
        Orofoods.Web.Models.Payments.PaymentStatus.Rejected => "Pagamento recusado",
        Orofoods.Web.Models.Payments.PaymentStatus.Cancelled => "Pagamento cancelado",
        Orofoods.Web.Models.Payments.PaymentStatus.Refunded => "Pagamento estornado",
        Orofoods.Web.Models.Payments.PaymentStatus.Expired => "Cobrança expirada",
        Orofoods.Web.Models.Payments.PaymentStatus.Failed => "Erro de comunicação",
        _ => "Status de pagamento indisponível"
    };

    private static IReadOnlyList<Orofoods.Web.Models.Payments.Payment> cardOnDeliveryPayments(Order order) => order.Payments
        .Where(payment => payment.Method == Orofoods.Web.Models.Payments.PaymentMethodType.CardOnDelivery).ToList();

    private bool IsPointOperationallyEnabled()
    {
        var testEnvironmentAllowed = hostEnvironment.IsEnvironment("Test")
            && string.Equals(pointOptions.Value.Environment, "Test", StringComparison.OrdinalIgnoreCase);
        var stagingEnvironmentAllowed = hostEnvironment.IsEnvironment("Staging")
            && pointOptions.Value.StagingRealEnabled;
        var productionEnvironmentAllowed = hostEnvironment.IsProduction()
            && string.Equals(pointOptions.Value.Environment, "Production", StringComparison.OrdinalIgnoreCase)
            && pointOptions.Value.ProductionEnabled;

        return pointOptions.Value.Enabled
            && (testEnvironmentAllowed || stagingEnvironmentAllowed || productionEnvironmentAllowed);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateStatus(int id, OrderStatus status)
    {
        var result = await service.UpdateStatusAsync(id, status, User.FindFirstValue(ClaimTypes.NameIdentifier));
        if (!result.Succeeded) TempData["OrderStatusError"] = result.ErrorMessage;
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SendToWmc(int id, CancellationToken cancellationToken)
    {
        var result = await wmcManualExportService.ExportAsync(id, User.FindFirstValue(ClaimTypes.NameIdentifier), User.Identity?.Name, cancellationToken);
        if (result.Disposition == WmcManualExportDisposition.Exported)
        {
            TempData["WmcManualExportMessage"] = "TXT WMC gerado e armazenado. Baixe o arquivo na seção de integração ERP.";
            return RedirectToAction(nameof(Details), new { id });
        }

        if (result.Disposition == WmcManualExportDisposition.NotFound)
        {
            return NotFound();
        }

        TempData["WmcManualExportError"] = result.Error ?? "Não foi possível exportar o pedido para o WMC.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpGet]
    public async Task<IActionResult> DownloadWmcTxt(int id, CancellationToken cancellationToken)
    {
        var result = await wmcManualExportService.DownloadAsync(id, cancellationToken);
        if (result.Disposition == WmcManualExportDisposition.Downloaded)
        {
            return WmcFile(result);
        }
        if (result.Disposition == WmcManualExportDisposition.NotFound) return NotFound();
        TempData["WmcManualExportError"] = result.Error;
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RejectWmcTxt(int id, string? reason, CancellationToken cancellationToken)
    {
        var result = await wmcManualExportService.RejectAsync(id, reason,
            User.FindFirstValue(ClaimTypes.NameIdentifier), User.Identity?.Name, cancellationToken);
        if (result.Disposition == WmcManualExportDisposition.Rejected && result.Error is null)
            TempData["WmcManualExportMessage"] = "Rejeição registrada. O TXT anterior e as auditorias foram preservados.";
        else
            TempData["WmcManualExportError"] = result.Error;
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RegenerateWmcTxt(int id, string? reason, CancellationToken cancellationToken)
    {
        var result = await wmcManualExportService.RegenerateRejectedAsync(id, reason,
            User.FindFirstValue(ClaimTypes.NameIdentifier), User.Identity?.Name, cancellationToken);
        if (result.Disposition == WmcManualExportDisposition.Exported)
        {
            TempData["WmcManualExportMessage"] = "TXT WMC regenerado e armazenado. Baixe o arquivo na seção de integração ERP.";
            return RedirectToAction(nameof(Details), new { id });
        }
        if (result.Disposition == WmcManualExportDisposition.NotFound) return NotFound();
        TempData["WmcManualExportError"] = result.Error;
        return RedirectToAction(nameof(Details), new { id });
    }

    private static FileContentResult WmcFile(WmcManualExportResult result) =>
        new(System.Text.Encoding.UTF8.GetBytes(result.Content!), "text/plain; charset=utf-8")
        {
            FileDownloadName = result.FileName!
        };

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmWmcImported(int id, CancellationToken cancellationToken)
    {
        var result = await wmcManualExportService.ConfirmImportedAsync(id, User.FindFirstValue(ClaimTypes.NameIdentifier), User.Identity?.Name, cancellationToken);
        if (result.Disposition == WmcManualExportDisposition.Imported)
        {
            TempData["WmcManualExportMessage"] = "Importação no WMC confirmada manualmente.";
        }
        else
        {
            TempData["WmcManualExportError"] = result.Error ?? "Não foi possível confirmar a importação.";
        }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmPriorWmcExport(int id, bool exported, CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var email = User.Identity?.Name;
        var result = exported
            ? await wmcManualExportService.ConfirmPriorExportAsync(id, userId, email, cancellationToken)
            : await wmcManualExportService.ConfirmPriorExportDidNotReachWmcAsync(id, userId, email, cancellationToken);
        if (result.Disposition == WmcManualExportDisposition.Exported)
        {
            TempData["WmcManualExportMessage"] = "Histórico confirmado como exportado; a importação continua pendente de confirmação separada.";
        }
        else if (result.Error is not null)
        {
            TempData["WmcManualExportError"] = result.Error;
        }
        else
        {
            TempData["WmcManualExportMessage"] = "Histórico conferido. O pedido está pendente de envio manual.";
        }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult ReprocessIntegration(int id, CancellationToken cancellationToken = default) =>
        RedirectToAction("Index", "WmcOrderImports");
}
