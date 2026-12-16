using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Orofoods.Web.Data;
using Orofoods.Web.Models.Payments;

namespace Orofoods.Web.Services.Payments;

public interface IMercadoPagoPointReceivablesSyncService
{
    Task<int> SynchronizeAsync(CancellationToken cancellationToken = default);
}

public sealed class MercadoPagoPointReceivablesSyncService(
    ApplicationDbContext db,
    IMercadoPagoPointPaymentsSearchClient searchClient,
    IOptions<PointReceivablesOptions> reportOptions,
    IHostEnvironment environment,
    TimeProvider timeProvider) : IMercadoPagoPointReceivablesSyncService
{
    private static readonly Regex OrofoodsReferencePattern = new(
        "^oro-order-(?<orderId>[0-9]+)-attempt-(?<paymentId>[0-9]+)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public async Task<int> SynchronizeAsync(CancellationToken cancellationToken = default)
    {
        EnsureReadOnlySyncIsExplicitlyEnabled();

        var now = timeProvider.GetUtcNow();
        var state = await db.MercadoPagoPointReceivablesSyncStates
            .SingleOrDefaultAsync(item => item.Id == 1, cancellationToken);
        var overlap = TimeSpan.FromMinutes(Math.Clamp(reportOptions.Value.OverlapMinutes, 0, 60));
        var initialDays = Math.Clamp(reportOptions.Value.InitialLookbackDays, 1, 364);
        var beginDate = state?.LastSuccessfulSyncAtUtc is { } checkpoint
            ? checkpoint.Subtract(overlap)
            : now.AddDays(-initialDays);

        var payments = await searchClient.SearchAllAsync(beginDate, now, cancellationToken);
        var paymentIds = payments.Select(payment => payment.Id).Distinct(StringComparer.Ordinal).ToArray();
        var existing = paymentIds.Length == 0
            ? new Dictionary<string, MercadoPagoPointReceivable>(StringComparer.Ordinal)
            : await db.MercadoPagoPointReceivables
                .Where(item => paymentIds.Contains(item.PaymentId))
                .ToDictionaryAsync(item => item.PaymentId, StringComparer.Ordinal, cancellationToken);

        foreach (var source in payments)
        {
            if (!string.Equals(source.OperationType, "pos_payment", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!existing.TryGetValue(source.Id, out var target))
            {
                target = new MercadoPagoPointReceivable { PaymentId = source.Id };
                existing[source.Id] = target;
                db.MercadoPagoPointReceivables.Add(target);
            }

            var isOrofoods = TryGetOrofoodsOriginIds(source.ExternalReference, out var orderId, out var paymentAttemptId);
            target.MercadoPagoOrderId = Truncate(source.OrderId, 100);
            target.OrofoodsOrderId = orderId is >= 1 and <= int.MaxValue ? (int)orderId.Value : null;
            target.OrofoodsPaymentAttemptId = paymentAttemptId is >= 1 and <= int.MaxValue ? (int)paymentAttemptId.Value : null;
            target.ExternalReference = isOrofoods ? Truncate(source.ExternalReference, 120) : null;
            target.OperationType = "pos_payment";
            target.Status = Truncate(source.Status, 40) ?? "unknown";
            target.StatusDetail = Truncate(source.StatusDetail, 80);
            target.PaymentType = Truncate(source.PaymentType, 40);
            target.TerminalId = Truncate(source.TerminalId, 120);
            target.PosId = Truncate(source.PosId, 80);
            target.StoreId = Truncate(source.StoreId, 80);
            target.DateCreated = source.DateCreated.ToUniversalTime();
            target.DateApproved = source.DateApproved?.ToUniversalTime();
            target.DateLastUpdated = source.DateLastUpdated?.ToUniversalTime();
            target.PaymentDateUtcTicks = (source.DateApproved ?? source.DateCreated).UtcTicks;
            target.GrossAmount = source.GrossAmount;
            target.FeeAmount = source.FeeAmount;
            target.NetAmount = source.NetAmount;
            target.RefundedAmount = source.RefundedAmount;
            target.Origin = isOrofoods
                ? MercadoPagoPointOrigin.OrofoodsInitiated
                : MercadoPagoPointOrigin.PointWithoutOrofoodsReference;
            // WMC candidate reading is intentionally fail-closed until the join keys are validated.
            target.AssociationResult = MercadoPagoPointAssociationResult.Disabled;
            target.SuggestedInvoiceId = null;
            target.RomaneioNumber = null;
            target.LastSynchronizedAtUtc = now;
        }

        state ??= new MercadoPagoPointReceivablesSyncState { Id = 1 };
        if (db.Entry(state).State == EntityState.Detached)
            db.MercadoPagoPointReceivablesSyncStates.Add(state);
        state.LastSuccessfulSyncAtUtc = now;
        state.LastUpdatedAtUtc = now;
        await db.SaveChangesAsync(cancellationToken);
        return payments.Count;
    }

    public static bool TryGetOrofoodsOrderId(string? externalReference, out long? orderId)
    {
        var matched = TryGetOrofoodsOriginIds(externalReference, out orderId, out _);
        return matched;
    }

    public static bool TryGetOrofoodsOriginIds(string? externalReference, out long? orderId, out long? paymentAttemptId)
    {
        orderId = null;
        paymentAttemptId = null;
        if (string.IsNullOrWhiteSpace(externalReference))
            return false;

        var match = OrofoodsReferencePattern.Match(externalReference);
        if (!match.Success
            || !long.TryParse(match.Groups["orderId"].Value, out var parsedOrderId)
            || !long.TryParse(match.Groups["paymentId"].Value, out var parsedAttemptId))
            return false;

        orderId = parsedOrderId;
        paymentAttemptId = parsedAttemptId;
        return true;
    }

    private void EnsureReadOnlySyncIsExplicitlyEnabled()
    {
        if (!reportOptions.Value.SyncEnabled)
            throw new InvalidOperationException("A sincronização do relatório Point está desabilitada.");

        var testAllowed = environment.IsEnvironment("Test");
        var stagingAllowed = environment.IsStaging();
        var productionAllowed = environment.IsProduction();
        if (!testAllowed && !stagingAllowed && !productionAllowed)
            throw new InvalidOperationException("A sincronização somente leitura do relatório Point é permitida somente em Test, Staging ou Production.");
    }

    private static string? Truncate(string? value, int maxLength) =>
        string.IsNullOrEmpty(value) ? null : value.Length <= maxLength ? value : value[..maxLength];
}

public sealed class MercadoPagoPointReceivablesSyncWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<PointReceivablesOptions> options,
    ILogger<MercadoPagoPointReceivablesSyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(options.Value.SyncIntervalSeconds, 60, 3600));
        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var service = scope.ServiceProvider.GetRequiredService<IMercadoPagoPointReceivablesSyncService>();
                var count = await service.SynchronizeAsync(stoppingToken);
                logger.LogInformation("Mercado Pago Point read-only sync completed. Records={RecordCount}", count);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (MercadoPagoPointSearchException exception)
            {
                logger.LogWarning("Mercado Pago Point read-only sync failed. FailureCode={FailureCode}", exception.Code);
            }
            catch (Exception exception)
            {
                // Log the type only. HTTP bodies, authorization headers, and payment data stay out of logs.
                logger.LogError("Mercado Pago Point read-only sync failed. FailureType={FailureType}", exception.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

public static class PointReceivablesSyncWorkerRegistration
{
    public static bool ShouldRegister(IHostEnvironment environment, bool syncEnabled) =>
        syncEnabled && (environment.IsStaging() || environment.IsProduction());

    public static IServiceCollection AddIfEnabled(
        this IServiceCollection services,
        IHostEnvironment environment,
        IConfiguration configuration)
    {
        var syncEnabled = configuration.GetValue<bool>($"{PointReceivablesOptions.SectionName}:SyncEnabled");
        if (ShouldRegister(environment, syncEnabled))
            services.AddHostedService<MercadoPagoPointReceivablesSyncWorker>();

        return services;
    }
}
