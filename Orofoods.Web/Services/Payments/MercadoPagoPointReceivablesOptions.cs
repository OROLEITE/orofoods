namespace Orofoods.Web.Services.Payments;

public sealed class MercadoPagoPointReceivablesOptions
{
    public const string SectionName = "MercadoPagoPointReceivables";

    public bool AutoAssociationEnabled { get; set; }
    public bool WmcSchemaMappingValidated { get; set; }
}
