using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Orofoods.Web.Configuration;

namespace Orofoods.Web.Services.Payments;

/// <summary>
/// Validates the credentials and destination only when the explicitly enabled
/// receivables worker can run in Staging or Production.
/// </summary>
public sealed class MercadoPagoPointReceivablesStartupValidator(
    IConfiguration configuration,
    IHostEnvironment environment) : IValidateOptions<MercadoPagoPointOptions>
{
    public ValidateOptionsResult Validate(string? name, MercadoPagoPointOptions options)
    {
        var syncEnabled = configuration.GetValue<bool>($"{PointReceivablesOptions.SectionName}:SyncEnabled");
        if (!syncEnabled || (!environment.IsStaging() && !environment.IsProduction()))
            return ValidateOptionsResult.Success;

        var failures = new List<string>();
        try
        {
            _ = KeyVaultReferenceGuard.EnsureResolved("MercadoPagoPoint:AccessToken", options.AccessToken);
        }
        catch (InvalidOperationException)
        {
            failures.Add("Point receivables sync is enabled, but MercadoPagoPoint:AccessToken is missing or unresolved in secure configuration.");
        }

        if (!MercadoPagoPointPaymentsSearchClient.IsOfficialApiBaseAddress(options.BaseAddress))
        {
            failures.Add("Point receivables sync requires the HTTPS Mercado Pago official API base address.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }
}
