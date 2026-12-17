using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Orofoods.Web.Data;
using Orofoods.Web.Models.Delivery;
using Orofoods.Web.Models.Payments;
using Orofoods.Web.Services.Payments;

namespace Orofoods.Web.Tests.Services;

public sealed class MercadoPagoPointPaymentsSearchClientTests
{
    [Fact]
    public async Task SearchPage_reports_only_status_code_for_api_failure()
    {
        var handler = new FixedResponseHandler(HttpStatusCode.ServiceUnavailable, "private response body token=do-not-log");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api.mercadopago.com/") };
        var client = new MercadoPagoPointPaymentsSearchClient(
            httpClient,
            Options.Create(new MercadoPagoPointOptions { AccessToken = "in-memory-test-token" }),
            Options.Create(new PointReceivablesOptions()));

        var exception = await Assert.ThrowsAsync<MercadoPagoPointSearchException>(() =>
            client.SearchPageAsync(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow, 0));

        Assert.Equal("HTTP_503", exception.Code);
        Assert.DoesNotContain("private response body", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("do-not-log", exception.Message, StringComparison.Ordinal);
        Assert.Equal(HttpMethod.Get, handler.Method);
    }

    [Fact]
    public async Task SearchPage_fails_closed_without_configured_access_token()
    {
        var handler = new FixedResponseHandler(HttpStatusCode.OK, "{}");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api.mercadopago.com/") };
        var client = new MercadoPagoPointPaymentsSearchClient(
            httpClient,
            Options.Create(new MercadoPagoPointOptions()),
            Options.Create(new PointReceivablesOptions()));

        var exception = await Assert.ThrowsAsync<MercadoPagoPointSearchException>(() =>
            client.SearchPageAsync(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow, 0));

        Assert.Equal("CREDENTIAL_NOT_CONFIGURED", exception.Code);
        Assert.Null(handler.Method);
    }

    [Fact]
    public async Task SearchAll_is_GET_only_paged_and_returns_only_pos_payments_without_cardholder_fields()
    {
        var handler = new RecordingHandler(
            """
            [{
              "paging": { "total": 2, "limit": 1, "offset": 0 },
              "results": [{
                "id": 123456,
                "operation_type": "pos_payment",
                "date_created": "2026-12-01T00:00:00.000-03:00",
                "date_approved": "2026-12-01T00:01:00.000-03:00",
                "date_last_updated": "2026-12-01T00:01:00.000-03:00",
                "external_reference": "oro-order-42-attempt-9",
                "order": { "id": "ORD-100" },
                "terminal_id": "DEVICE-1",
                "pos_id": 987,
                "store_id": "STORE-7",
                "payment_type_id": "credit_card",
                "status": "approved",
                "status_detail": "accredited",
                "transaction_amount": "100.00",
                "transaction_amount_refunded": "0.00",
                "fee_details": [{ "amount": 3.25 }],
                "transaction_details": { "net_received_amount": 96.75 }
              }]
            }]
            """,
            """
            [{
              "paging": { "total": 2, "limit": 1, "offset": 1 },
              "results": [{
                "id": 654321,
                "operation_type": "regular_payment",
                "date_created": "2026-12-01T00:00:00.000-03:00",
                "transaction_amount": "50.00",
                "status": "approved"
              }]
            }]
            """);
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api.mercadopago.com/") };
        var client = new MercadoPagoPointPaymentsSearchClient(
            httpClient,
            Options.Create(new MercadoPagoPointOptions { AccessToken = "in-memory-test-token" }),
            Options.Create(new PointReceivablesOptions { RequestPageSize = 1 }));

        var results = await client.SearchAllAsync(
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.FromHours(-3)),
            new DateTimeOffset(2026, 12, 15, 23, 59, 59, TimeSpan.FromHours(-3)));

        var result = Assert.Single(results);
        Assert.Equal("123456", result.Id);
        Assert.Equal("ORD-100", result.OrderId);
        Assert.Equal("DEVICE-1", result.TerminalId);
        Assert.Equal("987", result.PosId);
        Assert.Equal(100m, result.GrossAmount);
        Assert.Equal(3.25m, result.FeeAmount);
        Assert.Equal(96.75m, result.NetAmount);
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
        Assert.Contains(handler.Requests, request => request.Uri.Contains("offset=1", StringComparison.Ordinal));
        Assert.All(handler.Requests, request => Assert.Contains("operation_type=pos_payment", request.Uri, StringComparison.Ordinal));
        Assert.All(handler.Requests, request => Assert.Contains("range=date_last_updated", request.Uri, StringComparison.Ordinal));
        Assert.All(handler.Requests, request => Assert.True(request.HasBearerHeader));
        Assert.DoesNotContain("in-memory-test-token", handler.Requests[0].Uri, StringComparison.Ordinal);
        Assert.DoesNotContain(typeof(MercadoPagoPointPaymentSearchRecord).GetProperties(), property =>
            property.Name.Contains("payer", StringComparison.OrdinalIgnoreCase)
            || property.Name.Contains("card", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SearchPage_rejects_bad_json_without_exposing_response_body()
    {
        var handler = new RecordingHandler("not-json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api.mercadopago.com/") };
        var client = new MercadoPagoPointPaymentsSearchClient(
            httpClient,
            Options.Create(new MercadoPagoPointOptions { AccessToken = "in-memory-test-token" }),
            Options.Create(new PointReceivablesOptions()));

        var exception = await Assert.ThrowsAsync<MercadoPagoPointSearchException>(() =>
            client.SearchPageAsync(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow, 0));

        Assert.Equal("INVALID_JSON", exception.Code);
        Assert.DoesNotContain("not-json", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://api.mercadopago.com/")]
    [InlineData("https://api.mercadopago.com.attacker.example/")]
    [InlineData("https://user@api.mercadopago.com/")]
    public async Task SearchPage_rejects_untrusted_api_base_before_sending_authorization(string baseAddress)
    {
        var handler = new RecordingHandler("not-json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri(baseAddress) };
        var client = new MercadoPagoPointPaymentsSearchClient(
            httpClient,
            Options.Create(new MercadoPagoPointOptions { AccessToken = "in-memory-test-token" }),
            Options.Create(new PointReceivablesOptions()));

        var exception = await Assert.ThrowsAsync<MercadoPagoPointSearchException>(() =>
            client.SearchPageAsync(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow, 0));

        Assert.Equal("INVALID_API_BASE_ADDRESS", exception.Code);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task SearchAll_splits_windows_above_the_offset_cap_and_deduplicates_overlap()
    {
        var handler = new AdaptiveSplitHandler();
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api.mercadopago.com/") };
        var client = new MercadoPagoPointPaymentsSearchClient(
            httpClient,
            Options.Create(new MercadoPagoPointOptions { AccessToken = "in-memory-test-token" }),
            Options.Create(new PointReceivablesOptions { RequestPageSize = 50 }));

        var results = await client.SearchAllAsync(
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero).AddMilliseconds(2));

        Assert.Single(results);
        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
    }

    private sealed class RecordingHandler(params string[] responses) : HttpMessageHandler
    {
        private readonly Queue<string> _responses = new(responses);
        public List<RecordedRequest> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri?.ToString() ?? "",
                request.Headers.Authorization?.Scheme == "Bearer"));
            var body = _responses.Dequeue();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed record RecordedRequest(HttpMethod Method, string Uri, bool HasBearerHeader);

    private sealed class FixedResponseHandler(HttpStatusCode statusCode, string body) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            return Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class AdaptiveSplitHandler : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new RecordedRequest(request.Method, request.RequestUri?.ToString() ?? "", request.Headers.Authorization?.Scheme == "Bearer"));
            var response = Requests.Count == 1 ? Response(10051, "payment-boundary") : Response(1, "payment-boundary");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json")
            });
        }

        private static string Response(int total, string id) => $$"""
            [{
              "paging": { "total": {{total}}, "limit": 50, "offset": 0 },
              "results": [{
                "id": "{{id}}",
                "operation_type": "pos_payment",
                "date_created": "2026-12-01T00:00:00.001Z",
                "transaction_amount": "10.00",
                "status": "approved"
              }]
            }]
            """;
    }
}

public sealed class MercadoPagoPointReceivablesStartupValidationTests
{
    [Fact]
    public void Checked_in_defaults_keep_receivables_and_all_payment_and_wmc_workers_disabled()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: false)
            .Build();

        Assert.False(configuration.GetValue<bool>("PointReceivables:SyncEnabled"));
        Assert.False(configuration.GetValue<bool>("Payments:MercadoPagoPointEnabled"));
        Assert.False(configuration.GetValue<bool>("Payments:MercadoPagoPointProductionEnabled"));
        Assert.False(configuration.GetValue<bool>("Payments:CardOnDeliveryEnabled"));
        Assert.False(configuration.GetValue<bool>("WmcPointReceivables:Enabled"));
        Assert.False(configuration.GetValue<bool>("MercadoPagoPointReceivables:AutoAssociationEnabled"));
        Assert.False(configuration.GetValue<bool>("MercadoPagoPointReceivables:WmcSchemaMappingValidated"));
        Assert.False(configuration.GetValue<bool>("WmcJsonOrder:AutomaticWorkerEnabled"));
        Assert.False(configuration.GetValue<bool>("WmcFileDrop:Enabled"));
    }

    [Fact]
    public async Task Missing_token_blocks_production_startup_only_when_sync_is_explicitly_enabled()
    {
        using var disabledHost = CreateHost("Production", new Dictionary<string, string?>());
        await disabledHost.StartAsync();
        await disabledHost.StopAsync();

        using var enabledHost = CreateHost("Production", new Dictionary<string, string?>
        {
            ["PointReceivables:SyncEnabled"] = "true"
        });
        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => enabledHost.StartAsync());

        Assert.Contains("AccessToken is missing or unresolved in secure configuration", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Bearer", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Enabled_sync_starts_when_token_and_official_api_address_are_configured()
    {
        using var host = CreateHost("Production", new Dictionary<string, string?>
        {
            ["PointReceivables:SyncEnabled"] = "true",
            ["MercadoPagoPoint:AccessToken"] = "in-memory-secret-token",
            ["MercadoPagoPoint:BaseAddress"] = "https://api.mercadopago.com/"
        });

        await host.StartAsync();
        await host.StopAsync();
    }

    [Fact]
    public async Task Enabled_sync_rejects_non_official_api_address_without_echoing_credentials()
    {
        using var host = CreateHost("Production", new Dictionary<string, string?>
        {
            ["PointReceivables:SyncEnabled"] = "true",
            ["MercadoPagoPoint:AccessToken"] = "in-memory-secret-token",
            ["MercadoPagoPoint:BaseAddress"] = "https://api.mercadopago.com.attacker.example/"
        });

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains("official API base address", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("in-memory-secret-token", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("attacker.example", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Enabled_sync_rejects_unresolved_key_vault_reference_without_echoing_it()
    {
        const string unresolvedReference = "@Microsoft.KeyVault(SecretUri=https://private-vault/secrets/mp-token)";
        using var host = CreateHost("Production", new Dictionary<string, string?>
        {
            ["PointReceivables:SyncEnabled"] = "true",
            ["MercadoPagoPoint:AccessToken"] = unresolvedReference,
            ["MercadoPagoPoint:BaseAddress"] = "https://api.mercadopago.com/"
        });

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains("AccessToken is missing or unresolved", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(unresolvedReference, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("private-vault", exception.Message, StringComparison.Ordinal);
    }

    private static IHost CreateHost(string environmentName, Dictionary<string, string?> settings) =>
        new HostBuilder()
            .UseEnvironment(environmentName)
            .ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.Sources.Clear();
                configuration.AddInMemoryCollection(settings);
            })
            .ConfigureServices((context, services) =>
            {
                services.AddSingleton<IValidateOptions<MercadoPagoPointOptions>, MercadoPagoPointReceivablesStartupValidator>();
                services.AddOptions<MercadoPagoPointOptions>()
                    .Bind(context.Configuration.GetSection(MercadoPagoPointOptions.SectionName))
                    .ValidateOnStart();
            })
            .Build();
}

public sealed class PointReceivablesSyncWorkerRegistrationTests
{
    [Theory]
    [InlineData("Staging", true, true)]
    [InlineData("Staging", false, false)]
    [InlineData("Production", true, true)]
    [InlineData("Production", false, false)]
    [InlineData("Development", true, false)]
    [InlineData("Test", true, false)]
    public void Worker_registration_requires_staging_or_production_and_the_receivables_flag(
        string environmentName,
        bool syncEnabled,
        bool expected)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PointReceivables:SyncEnabled"] = syncEnabled.ToString()
            })
            .Build();
        var services = new ServiceCollection();
        services.AddIfEnabled(new TestHostEnvironment(environmentName), configuration);
        var registered = services.Any(descriptor =>
            descriptor.ServiceType == typeof(IHostedService)
            && descriptor.ImplementationType == typeof(MercadoPagoPointReceivablesSyncWorker));

        Assert.Equal(expected, registered);
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    public void Receivables_sync_flag_alone_registers_only_read_only_worker(string environmentName)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PointReceivables:SyncEnabled"] = "true",
                ["Payments:MercadoPagoPointEnabled"] = "false",
                ["Payments:MercadoPagoPointStagingRealEnabled"] = "false",
                ["Payments:MercadoPagoPointProductionEnabled"] = "false",
                ["Payments:CardOnDeliveryEnabled"] = "false"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddIfEnabled(new TestHostEnvironment(environmentName), configuration);

        var hostedService = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IHostedService));
        Assert.Equal(typeof(MercadoPagoPointReceivablesSyncWorker), hostedService.ImplementationType);
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(IPointPaymentProvider));
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    public void Receivables_worker_is_not_registered_when_flag_is_missing(string environmentName)
    {
        var services = new ServiceCollection();
        services.AddIfEnabled(new TestHostEnvironment(environmentName), new ConfigurationBuilder().Build());

        Assert.DoesNotContain(services, descriptor =>
            descriptor.ServiceType == typeof(IHostedService)
            && descriptor.ImplementationType == typeof(MercadoPagoPointReceivablesSyncWorker));
    }
}

public sealed class MercadoPagoPointReceivablesSyncTests
{
    [Fact]
    public async Task Duplicate_payment_ids_in_api_result_persist_once_and_last_status_wins()
    {
        await using var database = await TestDatabase.CreateAsync();
        var client = new FakeSearchClient
        {
            Results =
            [
                Payment("duplicate-id", "pos_payment", null, "approved", 0m, null),
                Payment("duplicate-id", "pos_payment", null, "refunded", 25m, null)
            ]
        };
        var service = CreateService(database.Context, client, new FixedTimeProvider(DateTimeOffset.UtcNow));

        await service.SynchronizeAsync();

        var saved = Assert.Single(await database.Context.MercadoPagoPointReceivables.ToListAsync());
        Assert.Equal("duplicate-id", saved.PaymentId);
        Assert.Equal("refunded", saved.Status);
        Assert.Equal(25m, saved.RefundedAmount);
    }

    [Fact]
    public async Task Api_failure_does_not_advance_sync_checkpoint_or_write_partial_records()
    {
        await using var database = await TestDatabase.CreateAsync();
        var client = new FakeSearchClient { Failure = new MercadoPagoPointSearchException("HTTP_503") };
        var service = CreateService(database.Context, client, new FixedTimeProvider(DateTimeOffset.UtcNow));

        var exception = await Assert.ThrowsAsync<MercadoPagoPointSearchException>(() => service.SynchronizeAsync());

        Assert.Equal("HTTP_503", exception.Code);
        Assert.Empty(await database.Context.MercadoPagoPointReceivables.ToListAsync());
        Assert.Empty(await database.Context.MercadoPagoPointReceivablesSyncStates.ToListAsync());
    }

    [Fact]
    public async Task Sync_runs_in_staging_with_only_the_receivables_sync_flag_enabled()
    {
        await using var database = await TestDatabase.CreateAsync();
        var client = new FakeSearchClient
        {
            Results = [Payment("manual-1", "pos_payment", null, "approved", 0m, "DEVICE-1")]
        };
        var service = CreateService(
            database.Context,
            client,
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero)),
            syncEnabled: true,
            environment: "Staging");

        await service.SynchronizeAsync();

        Assert.Equal(1, client.SearchCalls);
        Assert.Equal("manual-1", Assert.Single(await database.Context.MercadoPagoPointReceivables.Select(x => x.PaymentId).ToListAsync()));
    }

    [Fact]
    public async Task Sync_runs_in_production_with_only_the_receivables_flag_and_keeps_association_disabled()
    {
        await using var database = await TestDatabase.CreateAsync();
        var client = new FakeSearchClient
        {
            Results = [Payment("manual-production", "pos_payment", null, "approved", 0m, "DEVICE-1")]
        };
        var service = CreateService(
            database.Context,
            client,
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero)),
            syncEnabled: true,
            environment: "Production");

        await service.SynchronizeAsync();

        var saved = Assert.Single(await database.Context.MercadoPagoPointReceivables.ToListAsync());
        Assert.Equal("manual-production", saved.PaymentId);
        Assert.Equal(MercadoPagoPointAssociationResult.Disabled, saved.AssociationResult);
        Assert.Null(saved.SuggestedInvoiceId);
        Assert.Null(saved.RomaneioNumber);
        Assert.Equal(0, await database.Context.Payments.CountAsync());
        Assert.Equal(1, client.SearchCalls);
    }

    [Fact]
    public async Task Production_sync_requires_its_explicit_receivables_flag()
    {
        await using var database = await TestDatabase.CreateAsync();
        var client = new FakeSearchClient();
        var service = CreateService(
            database.Context,
            client,
            new FixedTimeProvider(DateTimeOffset.UtcNow),
            syncEnabled: false,
            environment: "Production");

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SynchronizeAsync());

        Assert.Equal(0, client.SearchCalls);
        Assert.Empty(await database.Context.MercadoPagoPointReceivables.ToListAsync());
    }

    [Fact]
    public async Task Sync_upserts_by_payment_id_and_updates_status_refund_and_origin_without_persisting_card_data()
    {
        await using var database = await TestDatabase.CreateAsync();
        var timeProvider = new FixedTimeProvider(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));
        var client = new FakeSearchClient();
        client.Results =
        [
            Payment("321", "pos_payment", "oro-order-42-attempt-8", "approved", 0m, "DEVICE-2")
        ];
        var service = CreateService(database.Context, client, timeProvider);

        await service.SynchronizeAsync();

        timeProvider.Advance(TimeSpan.FromMinutes(5));
        client.Results =
        [
            Payment("321", "pos_payment", "oro-order-42-attempt-8", "refunded", 120m, "DEVICE-2")
        ];
        await service.SynchronizeAsync();

        var saved = await database.Context.MercadoPagoPointReceivables.ToListAsync();
        var payment = Assert.Single(saved);
        Assert.Equal("refunded", payment.Status);
        Assert.Equal(120m, payment.RefundedAmount);
        Assert.Equal(MercadoPagoPointOrigin.OrofoodsInitiated, payment.Origin);
        Assert.Equal(42, payment.OrofoodsOrderId);
        Assert.Equal(MercadoPagoPointAssociationResult.Disabled, payment.AssociationResult);
        Assert.Equal("DEVICE-2", payment.TerminalId);
        Assert.Equal(1, await database.Context.MercadoPagoPointReceivablesSyncStates.CountAsync());
        Assert.Equal(0, await database.Context.Payments.CountAsync());
    }

    [Fact]
    public async Task Sync_ignores_non_point_records_and_stops_when_sync_is_disabled()
    {
        await using var database = await TestDatabase.CreateAsync();
        var client = new FakeSearchClient
        {
            Results =
            [
                Payment("online-1", "regular_payment", "ref-1", "approved", 0m, null),
                Payment("point-1", "pos_payment", null, "approved", 0m, null)
            ]
        };
        var disabled = CreateService(database.Context, client, new FixedTimeProvider(DateTimeOffset.UtcNow), syncEnabled: false);

        await Assert.ThrowsAsync<InvalidOperationException>(() => disabled.SynchronizeAsync());
        Assert.Equal(0, client.SearchCalls);
        Assert.Empty(await database.Context.MercadoPagoPointReceivables.ToListAsync());

        var enabled = CreateService(database.Context, client, new FixedTimeProvider(DateTimeOffset.UtcNow));
        await enabled.SynchronizeAsync();
        var stored = Assert.Single(await database.Context.MercadoPagoPointReceivables.ToListAsync());
        Assert.Equal("point-1", stored.PaymentId);
        Assert.Equal(MercadoPagoPointOrigin.PointWithoutOrofoodsReference, stored.Origin);
        Assert.Null(stored.TerminalId);
    }

    [Theory]
    [InlineData("oro-order-42-attempt-9", true, 42L)]
    [InlineData("Oro-Order-42-Attempt-9", true, 42L)]
    [InlineData("manual-payment-42", false, null)]
    [InlineData(null, false, null)]
    public void Orofoods_origin_requires_the_exact_expected_reference(string? reference, bool expected, long? expectedOrderId)
    {
        var result = MercadoPagoPointReceivablesSyncService.TryGetOrofoodsOrderId(reference, out var orderId);

        Assert.Equal(expected, result);
        Assert.Equal(expectedOrderId, orderId);
    }

    private static MercadoPagoPointReceivablesSyncService CreateService(
        ApplicationDbContext db,
        FakeSearchClient client,
        FixedTimeProvider timeProvider,
        bool syncEnabled = true,
        string environment = "Test") =>
        new(db, client,
            Options.Create(new PointReceivablesOptions { SyncEnabled = syncEnabled, InitialLookbackDays = 365 }),
            new TestHostEnvironment(environment),
            timeProvider);

    private static MercadoPagoPointPaymentSearchRecord Payment(
        string id, string operationType, string? externalReference, string status, decimal refunded, string? terminal) =>
        new(id, "ORD-1", externalReference, operationType, status, "detail", "credit_card", terminal, "POS-1", "STORE-1",
            new DateTimeOffset(2026, 12, 1, 14, 0, 0, TimeSpan.FromHours(-3)),
            new DateTimeOffset(2026, 12, 1, 14, 1, 0, TimeSpan.FromHours(-3)),
            new DateTimeOffset(2026, 12, 1, 14, 1, 0, TimeSpan.FromHours(-3)),
            500m, 15m, 485m, refunded);

    private sealed class FakeSearchClient : IMercadoPagoPointPaymentsSearchClient
    {
        public IReadOnlyList<MercadoPagoPointPaymentSearchRecord> Results { get; set; } = [];
        public Exception? Failure { get; init; }
        public int SearchCalls { get; private set; }
        public Task<MercadoPagoPointPaymentsPage> SearchPageAsync(DateTimeOffset beginDate, DateTimeOffset endDate, int offset, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<MercadoPagoPointPaymentSearchRecord>> SearchAllAsync(DateTimeOffset beginDate, DateTimeOffset endDate, CancellationToken cancellationToken = default)
        {
            SearchCalls++;
            if (Failure is not null)
                return Task.FromException<IReadOnlyList<MercadoPagoPointPaymentSearchRecord>>(Failure);
            return Task.FromResult(Results);
        }
    }
}

public sealed class MercadoPagoPointAssociationMatcherTests
{
    [Fact]
    public void Matcher_requires_proven_origin_terminal_driver_customer_romaneio_exact_amount_and_same_local_date()
    {
        var matcher = CreateMatcher(enabled: true);
        var evidence = new MercadoPagoPointAssociationEvidence(
            "DEVICE-1", "7", "CUSTOMER-9", "ROM-12",
            new DateTimeOffset(2026, 12, 1, 23, 50, 0, TimeSpan.FromHours(-3)), 500m,
            OriginSourceProven: true);
        var invoice = Candidate("NF-100", "ROM-12", "CUSTOMER-9", "7", "DEVICE-1",
            new DateTimeOffset(2026, 12, 1, 23, 55, 0, TimeSpan.FromHours(-3)), 500m);

        Assert.Equal(MercadoPagoPointAssociationResult.SuggestedInvoice, matcher.Match(evidence, [invoice]).Result);
        Assert.Equal(MercadoPagoPointAssociationResult.SuggestedInvoice,
            matcher.Match(evidence, [invoice with { PaymentConditionCode = 99 }]).Result);
        Assert.Equal(MercadoPagoPointAssociationResult.Ambiguous, matcher.Match(evidence, [invoice, invoice with { InvoiceId = "NF-101" }]).Result);
        Assert.Equal(MercadoPagoPointAssociationResult.NoMatch, matcher.Match(evidence, [invoice with { GrossAmount = 499m }]).Result);
        Assert.Equal(MercadoPagoPointAssociationResult.NoMatch, matcher.Match(evidence, [invoice with { IsAuthorizedNfe = false }]).Result);
        Assert.Equal(MercadoPagoPointAssociationResult.NoMatch, matcher.Match(evidence, [invoice with { IsCancelled = true }]).Result);
    }

    [Fact]
    public void Matcher_never_associates_by_amount_alone_and_fails_closed_without_source_proof_or_configuration()
    {
        var enabled = CreateMatcher(enabled: true);
        var amountOnly = new MercadoPagoPointAssociationEvidence(null, null, null, null, null, 500m);
        Assert.Equal(MercadoPagoPointAssociationResult.Disabled, enabled.Match(amountOnly, [Candidate("NF-1", "R", "C", "D", "T", DateTimeOffset.UtcNow, 500m)]).Result);

        var noOriginProof = amountOnly with
        {
            TerminalId = "DEVICE-1", DriverId = "7", CustomerCode = "CUSTOMER-9", RomaneioNumber = "ROM-12",
            PaymentDate = DateTimeOffset.UtcNow
        };
        Assert.Equal(MercadoPagoPointAssociationResult.Disabled, enabled.Match(noOriginProof, [Candidate("NF-1", "ROM-12", "CUSTOMER-9", "7", "DEVICE-1", DateTimeOffset.UtcNow, 500m)]).Result);
        Assert.Equal(MercadoPagoPointAssociationResult.Disabled, CreateMatcher(enabled: false).Match(noOriginProof with { OriginSourceProven = true }, []).Result);
    }

    private static MercadoPagoPointAssociationMatcher CreateMatcher(bool enabled) => new(
        Options.Create(new MercadoPagoPointReceivablesOptions
        {
            AutoAssociationEnabled = enabled,
            WmcSchemaMappingValidated = true
        }));

    private static WmcPointInvoiceCandidate Candidate(
        string invoiceId, string romaneio, string customer, string driver, string terminal, DateTimeOffset date, decimal amount) =>
        new(invoiceId, romaneio, customer, driver, terminal, date, amount, 24, true, false);
}

internal sealed class TestDatabase : IAsyncDisposable
{
    private readonly SqliteConnection _connection;

    private TestDatabase(SqliteConnection connection, ApplicationDbContext context)
    {
        _connection = connection;
        Context = context;
    }

    public ApplicationDbContext Context { get; }

    public static async Task<TestDatabase> CreateAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        var context = new ApplicationDbContext(options);
        await context.Database.EnsureCreatedAsync();
        return new TestDatabase(connection, context);
    }

    public async ValueTask DisposeAsync()
    {
        await Context.DisposeAsync();
        await _connection.DisposeAsync();
    }
}

internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan value) => _now = _now.Add(value);
}

internal sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
{
    public string EnvironmentName { get; set; } = environmentName;
    public string ApplicationName { get; set; } = "Orofoods.Web.Tests";
    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}
