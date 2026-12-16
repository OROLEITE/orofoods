using Orofoods.Web.Services.Payments;
using Microsoft.Extensions.Configuration;
using System.Reflection;
using System.Text.Json;

namespace Orofoods.Web.Tests.Services;

public sealed class DisabledPointPaymentProviderTests
{
    [Fact]
    public async Task CreateTerminalPaymentAsync_ReturnsDisabledWithoutExternalCall()
    {
        var sut = new DisabledPointPaymentProvider();

        var result = await sut.CreateTerminalPaymentAsync(new PointPaymentRequest(
            OrderId: 10,
            PaymentId: 20,
            AssignmentId: 30,
            Amount: 125.50m,
            DeviceId: "device-test",
            StoreId: null,
            PosId: null,
            IdempotencyKey: "test-idempotency-key"));

        Assert.Equal(PointPaymentState.Disabled, result.State);
        Assert.Equal("POINT_INTEGRATION_DISABLED", result.ErrorCode);
        var constructorParameters = typeof(DisabledPointPaymentProvider).GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .SelectMany(x => x.GetParameters())
            .ToArray();
        Assert.DoesNotContain(constructorParameters, x => x.ParameterType == typeof(HttpClient) || x.ParameterType == typeof(IHttpClientFactory));
    }

    [Fact]
    public async Task GetPaymentStatusAsync_ReturnsDisabledWithoutExternalCall()
    {
        var sut = new DisabledPointPaymentProvider();

        var result = await sut.GetPaymentStatusAsync("point-payment-test");

        Assert.Equal(PointPaymentState.Disabled, result.State);
        Assert.Null(result.PaymentStatus);
    }

    [Fact]
    public async Task CancelPendingPaymentAsync_ReturnsDisabledWithoutExternalCall()
    {
        var sut = new DisabledPointPaymentProvider();

        var result = await sut.CancelPendingPaymentAsync("point-payment-test");

        Assert.Equal(PointPaymentState.Disabled, result.State);
    }

    [Fact]
    public void DefaultConfiguration_DisablesCardOnDeliveryAndPoint()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "Orofoods.Web", "appsettings.json")));
        var payments = document.RootElement.GetProperty("Payments");
        var options = new MercadoPagoPointOptions();

        Assert.False(payments.GetProperty("CardOnDeliveryEnabled").GetBoolean());
        Assert.False(payments.GetProperty("MercadoPagoPointEnabled").GetBoolean());
        Assert.False(payments.GetProperty("MercadoPagoPointStagingRealEnabled").GetBoolean());
        Assert.False(options.Enabled);
    }

    [Fact]
    public void DefaultConfiguration_DisablesPointReceivablesSynchronization()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "Orofoods.Web", "appsettings.json")));

        Assert.True(document.RootElement.TryGetProperty("PointReceivables", out var pointReceivables));
        Assert.False(pointReceivables.GetProperty("SyncEnabled").GetBoolean());
    }

    [Fact]
    public async Task Enabling_only_receivables_sync_keeps_charge_and_cancel_provider_disabled_when_payment_flags_are_false()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PointReceivables:SyncEnabled"] = "true",
                ["Payments:MercadoPagoPointEnabled"] = "false",
                ["Payments:MercadoPagoPointStagingRealEnabled"] = "false",
                ["Payments:CardOnDeliveryEnabled"] = "false"
            })
            .Build();

        Assert.True(configuration.GetValue<bool>("PointReceivables:SyncEnabled"));
        Assert.False(configuration.GetValue<bool>(MercadoPagoPointOptions.ConfigurationKey));
        Assert.False(configuration.GetValue<bool>("Payments:MercadoPagoPointStagingRealEnabled"));
        Assert.False(configuration.GetValue<bool>("Payments:CardOnDeliveryEnabled"));

        var provider = new DisabledPointPaymentProvider();
        var charge = await provider.CreateTerminalPaymentAsync(new PointPaymentRequest(
            10, 20, 30, 125.50m, "device-test", null, null, "test-idempotency-key"));
        var cancellation = await provider.CancelPendingPaymentAsync("point-payment-test");

        Assert.Equal(PointPaymentState.Disabled, charge.State);
        Assert.Equal(PointPaymentState.Disabled, cancellation.State);
    }
}
