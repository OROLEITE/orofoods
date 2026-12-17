using Azure.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Localization;
using Microsoft.IdentityModel.Tokens;
using System.Globalization;
using System.Threading.RateLimiting;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Orofoods.Web.Authorization;
using Orofoods.Web.Configuration;
using Orofoods.Web.Data;
using AppDataProtectionOptions = Orofoods.Web.Models.Configuration.DataProtectionOptions;
using Orofoods.Web.Models.Identity;
using Orofoods.Web.Models.Configuration;
using Orofoods.Web.Services.Customers;
using Orofoods.Web.Services.Catalog;
using Orofoods.Web.Services.Commercial;
using Orofoods.Web.Services.Diagnostics;
using Orofoods.Web.Services.Identity;
using Orofoods.Web.Services.Pricing;
using Orofoods.Web.Services.Orders;
using Orofoods.Web.Services.Payments;
using Orofoods.Web.Services.Reports;
using Orofoods.Web.Services.Sellers;
using Orofoods.Web.Services.Storage;
using Orofoods.Web.Models.Validation;
using Orofoods.Web.Services.Integrations;
using Orofoods.Web.Integrations.Erp;
using Orofoods.Web.Integrations.Erp.Wmc;
using Orofoods.Web.Infrastructure;
using Orofoods.Web.Infrastructure.Logging;
using Orofoods.Web.Identity;

AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 2;
    options.KnownProxies.Clear();
    options.KnownIPNetworks.Clear();
    options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse("10.0.0.0/8"));
    options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse("172.16.0.0/12"));
    options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse("192.168.0.0/16"));
});
var fileLoggingEnabled = builder.Configuration.GetValue<bool>("FileLogging:Enabled");
if (fileLoggingEnabled)
{
    var fileLogDirectory = builder.Configuration["FileLogging:Directory"] ?? "Logs";
    var resolvedFileLogDirectory = Path.IsPathFullyQualified(fileLogDirectory)
        ? fileLogDirectory
        : Path.Combine(builder.Environment.ContentRootPath, fileLogDirectory);
    var fileLogLevel = builder.Configuration.GetValue("FileLogging:MinimumLevel", LogLevel.Information);
    builder.Logging.AddDailyFile(resolvedFileLogDirectory, fileLogLevel);
}
var dataProtectionSettings = builder.Configuration.GetSection("DataProtection").Get<AppDataProtectionOptions>() ?? new AppDataProtectionOptions();
var applicationName = dataProtectionSettings.ApplicationName;
if (!builder.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(applicationName))
{
    throw new InvalidOperationException("DataProtection:ApplicationName deve estar configurado fora de Development.");
}
if (!StartupEnvironmentPolicy.IsProductionDataProtectionConfigured(
        builder.Environment,
        dataProtectionSettings,
        OperatingSystem.IsWindows()))
{
    throw new InvalidOperationException("Produção exige chaves persistentes do Data Protection em Blob protegido por Key Vault ou diretório externo protegido por DPAPI.");
}
if (!StartupEnvironmentPolicy.IsAzureDataProtectionReadyForEmbeddedSignup(
        builder.Environment,
        builder.Configuration.GetValue<bool>("WhatsAppBusiness:Enabled"),
        builder.Configuration.GetValue<bool>("WhatsAppBusiness:EmbeddedSignupEnabled"),
        dataProtectionSettings))
{
    throw new InvalidOperationException("Embedded Signup em Staging exige Data Protection persistente no Blob do Azure e protegida por chave do Key Vault.");
}

var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName(string.IsNullOrWhiteSpace(applicationName) ? "Orofoods.Web" : applicationName);
if (builder.Environment.IsDevelopment())
{
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(builder.Environment.ContentRootPath, "DataProtectionKeys")));
}
else
{
    var azureSettings = dataProtectionSettings.Azure;
    var azureEnabled = azureSettings is not null && azureSettings.Enabled;
    var keyDirectory = builder.Configuration["DataProtection:KeyDirectory"];
    if (azureEnabled)
    {
        var blobUri = azureSettings!.BlobUri;
        var keyVaultKeyIdentifier = azureSettings.KeyVaultKeyIdentifier;
        if (string.IsNullOrWhiteSpace(blobUri) || string.IsNullOrWhiteSpace(keyVaultKeyIdentifier) || string.IsNullOrWhiteSpace(applicationName))
        {
            throw new InvalidOperationException("DataProtection:Azure habilitado exige ApplicationName, BlobUri e KeyVaultKeyIdentifier configurados para produção.");
        }

        var azureCredential = new DefaultAzureCredential();
        dataProtection
            .PersistKeysToAzureBlobStorage(new Uri(blobUri), azureCredential)
            .ProtectKeysWithAzureKeyVault(new Uri(keyVaultKeyIdentifier), azureCredential);
    }

    else if (!string.IsNullOrWhiteSpace(keyDirectory) && Path.IsPathFullyQualified(keyDirectory))
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Configure um provedor de proteção de chaves compatível com o ambiente de produção.");
        }

        dataProtection
            .PersistKeysToFileSystem(new DirectoryInfo(keyDirectory))
            .ProtectKeysWithDpapi();
    }
}

var isWmcTestHost = builder.Environment.IsEnvironment("Testing");
var connectionString = isWmcTestHost
    ? WmcTestDatabaseGuard.GetRequiredConnectionString(builder.Configuration)
    : DatabaseConfiguration.GetRequiredDefaultConnectionString(builder.Configuration);

if (isWmcTestHost)
{
    // This read-only identity check must finish before EF can run migrations or seed data.
    await WmcTestDatabaseGuard.AssertConnectedToDisposableDatabaseAsync(connectionString);
}

builder.Services.AddDbContext<PostgreSqlApplicationDbContext>(options =>
    options.UseNpgsql(connectionString));
builder.Services.AddScoped<ApplicationDbContext>(provider => provider.GetRequiredService<PostgreSqlApplicationDbContext>());
builder.Services.AddScoped<IMigrationHistoryDiagnosticsReader, EfMigrationHistoryDiagnosticsReader>();
builder.Services.AddDatabaseDeveloperPageExceptionFilter();
builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection(StorageOptions.SectionName));
builder.Services.AddSingleton<IProductImageStorage>(serviceProvider =>
{
    var options = serviceProvider.GetRequiredService<IOptions<StorageOptions>>().Value;
    return options.Provider.Equals("AzureBlob", StringComparison.OrdinalIgnoreCase)
        ? new AzureBlobProductImageStorage(options)
        : new LocalProductImageStorage(serviceProvider.GetRequiredService<IWebHostEnvironment>(), options);
});
builder.Services.AddSingleton<IWhatsAppMediaStorage>(serviceProvider =>
{
    var options = serviceProvider.GetRequiredService<IOptions<StorageOptions>>().Value;
    return options.Provider.Equals("AzureBlob", StringComparison.OrdinalIgnoreCase)
        ? new AzureBlobWhatsAppMediaStorage(options)
        : new LocalWhatsAppMediaStorage(serviceProvider.GetRequiredService<IWebHostEnvironment>(), options);
});

builder.Services.AddDefaultIdentity<ApplicationUser>(options =>
    {
        options.SignIn.RequireConfirmedAccount = false;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.User.AllowedUserNameCharacters = null!;
    })
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<PostgreSqlApplicationDbContext>()
    .AddSignInManager<ActiveUserSignInManager>();
var jwtKey = builder.Configuration["Jwt:Key"] ?? throw new InvalidOperationException("Defina Jwt:Key por variável de ambiente ou User Secrets.");
jwtKey = KeyVaultReferenceGuard.EnsureResolved("Jwt:Key", jwtKey);
builder.Services.AddAuthentication().AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
{
    options.TokenValidationParameters = new TokenValidationParameters { ValidateIssuer = true, ValidIssuer = builder.Configuration["Jwt:Issuer"], ValidateAudience = true, ValidAudience = builder.Configuration["Jwt:Audience"], ValidateIssuerSigningKey = true, IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)), ValidateLifetime = true };
    options.Events.OnTokenValidated = context => context.HttpContext.RequestServices
        .GetRequiredService<ApiTokenSecurityStampValidator>().ValidateAsync(context);
});
builder.Services.AddScoped<ApiTokenSecurityStampValidator>();
builder.Services.AddRateLimiter(options =>
{
    options.AddFixedWindowLimiter("api", limiter =>
    {
        limiter.PermitLimit = 60;
        limiter.Window = TimeSpan.FromMinutes(1);
    });
    options.AddPolicy("auth", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

builder.Services.Configure<SecurityStampValidatorOptions>(options =>
{
    options.ValidationInterval = TimeSpan.Zero;
});

builder.Services.ConfigureApplicationCookie(options =>
{
    options.AccessDeniedPath = "/CustomerRegistration/Pending";
});

builder.Services.AddScoped<CustomerAccessService>();
builder.Services.AddScoped<SalesRepresentativeAccessService>();
builder.Services.AddScoped<WmcOrderImportAccessService>();
builder.Services.AddScoped<SellerWorkspaceService>();
builder.Services.AddScoped<SellerCatalogService>();
builder.Services.AddScoped<SellerOrderDraftService>();
builder.Services.AddScoped<SellerOrderDraftSubmissionService>();
builder.Services.AddSingleton<SellerOrderDraftQuoteProtector>();
builder.Services.AddScoped<SellerCheckoutService>();
builder.Services.AddScoped<SellerOrderHistoryService>();
builder.Services.AddScoped<AdminCustomerContextService>();
builder.Services.AddScoped<AdminSellerContextService>();
builder.Services.AddScoped<AdminPortalAccessAuditService>();
builder.Services.AddScoped<CustomerApprovalService>();
builder.Services.AddScoped<CustomerCnpjSnapshotCorrectionService>();
builder.Services.AddScoped<CustomerRegistrationService>();
builder.Services.Configure<PaymentEligibilityOptions>(builder.Configuration.GetSection(PaymentEligibilityOptions.SectionName));
var mercadoPagoPointEnabled = builder.Configuration.GetValue<bool>(MercadoPagoPointOptions.ConfigurationKey);
var pointStagingRealEnabled = builder.Configuration.GetValue<bool>("Payments:MercadoPagoPointStagingRealEnabled");
var pointProductionEnabled = builder.Configuration.GetValue<bool>("Payments:MercadoPagoPointProductionEnabled");
var isStagingEnvironment = builder.Environment.IsEnvironment("Staging");
var isProductionEnvironment = builder.Environment.IsProduction();
if (pointStagingRealEnabled && !isStagingEnvironment)
{
    throw new InvalidOperationException("A flag de Point real de Staging só pode ser habilitada no ambiente Staging.");
}
if (pointProductionEnabled && !isProductionEnvironment)
{
    throw new InvalidOperationException("A flag de Point de Produção só pode ser habilitada no ambiente Production.");
}
var pointEnvironmentAllowed = builder.Environment.IsEnvironment("Test")
    || (isStagingEnvironment && pointStagingRealEnabled)
    || (isProductionEnvironment && pointProductionEnabled);
if (mercadoPagoPointEnabled && !pointEnvironmentAllowed)
{
    throw new InvalidOperationException("Mercado Pago Point está habilitado fora de um ambiente autorizado.");
}
var cardOnDeliveryEnabled = builder.Configuration.GetValue<bool>("Payments:CardOnDeliveryEnabled")
    && (builder.Environment.IsEnvironment("Test")
        || (isStagingEnvironment && pointStagingRealEnabled && mercadoPagoPointEnabled)
        || (isProductionEnvironment && pointProductionEnabled && mercadoPagoPointEnabled));
builder.Services.PostConfigure<PaymentEligibilityOptions>(options =>
    options.CardOnDeliveryEnabled = cardOnDeliveryEnabled);
builder.Services.AddScoped<IPaymentEligibilityService, PaymentEligibilityService>();
builder.Services.AddScoped<PriceService>();
builder.Services.AddScoped<CartService>();
builder.Services.AddScoped<FrequentProductService>();
builder.Services.AddScoped<CustomerDashboardService>();
builder.Services.AddScoped<SavedOrderService>();
builder.Services.AddScoped<OrderPlacementService>();
builder.Services.AddScoped<AssistedOrderService>();
builder.Services.AddScoped<AdminCatalogService>();
builder.Services.AddScoped<AdminOrderService>();
builder.Services.AddScoped<AdminCommercialService>();
builder.Services.AddScoped<AdminUserService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ReportService>();
builder.Services.AddScoped<ApiTokenService>();
builder.Services.AddScoped<OrderIntegrationService>();
builder.Services.AddScoped<OrderReservationService>();
builder.Services.Configure<CrmOptions>(builder.Configuration.GetSection(CrmOptions.SectionName));
builder.Services.AddScoped<CommercialAttentionService>();
builder.Services.AddScoped<CrmOpportunityService>();
builder.Services.AddScoped<UserNotificationService>();
builder.Services.AddScoped<WhatsAppConversationService>();
builder.Services.Configure<WhatsAppBusinessOptions>(builder.Configuration.GetSection(WhatsAppBusinessOptions.SectionName));
builder.Services.AddSingleton<WhatsAppAccessTokenProtector>();
builder.Services.AddScoped<IWhatsAppAccessTokenProvider, WhatsAppAccessTokenProvider>();
builder.Services.AddScoped<IWhatsAppPhoneNumberIdProvider, WhatsAppPhoneNumberIdProvider>();
builder.Services.AddScoped<IWhatsAppBusinessAccountIdProvider, WhatsAppBusinessAccountIdProvider>();
builder.Services.AddScoped<WhatsAppBusinessConnectionService>();
builder.Services.AddScoped<IWhatsAppWebhookDeliveryQueue, WhatsAppWebhookDeliveryQueue>();
builder.Services.AddScoped<WhatsAppWebhookDeliveryProcessor>();
builder.Services.AddHostedService<WhatsAppHistoryImportWorker>();
builder.Services.AddHttpClient<IMetaWhatsAppEmbeddedSignupClient, MetaWhatsAppEmbeddedSignupClient>((sp, client) =>
{
    client.BaseAddress = new Uri("https://graph.facebook.com/");
    client.Timeout = TimeSpan.FromSeconds(sp.GetRequiredService<IOptions<WhatsAppBusinessOptions>>().Value.RequestTimeoutSeconds);
}).RemoveAllLoggers(); // The authorization code and App Secret are sent in the Graph API request URI.
builder.Services.AddHttpClient<IWhatsAppBusinessGateway, MetaWhatsAppBusinessGateway>((sp, client) =>
{
    client.BaseAddress = new Uri("https://graph.facebook.com/");
    client.Timeout = TimeSpan.FromSeconds(sp.GetRequiredService<IOptions<WhatsAppBusinessOptions>>().Value.RequestTimeoutSeconds);
}).RemoveAllLoggers(); // The request URL contains the unmasked PhoneNumberId; the gateway logs only sanitized rejection details.
builder.Services.AddHttpClient<IWhatsAppMediaClient, MetaWhatsAppMediaClient>((sp, client) =>
{
    client.BaseAddress = new Uri("https://graph.facebook.com/");
    client.Timeout = TimeSpan.FromSeconds(sp.GetRequiredService<IOptions<WhatsAppBusinessOptions>>().Value.RequestTimeoutSeconds);
});
builder.Services.AddScoped<WmcExportAuditService>();
builder.Services.AddScoped<WmcManualExportService>();
builder.Services.AddScoped<WmcActivationDiagnosticsQuery>();
builder.Services.AddScoped<PaymentService>();
builder.Services.AddSingleton<IBoletoProvider, PendingBoletoProvider>();
builder.Services.Configure<MercadoPagoOptions>(builder.Configuration.GetSection(MercadoPagoOptions.SectionName));
builder.Services.AddHttpClient<IPaymentGateway, MercadoPagoPaymentGateway>((sp, client) =>
{
    client.BaseAddress = sp.GetRequiredService<IOptions<MercadoPagoOptions>>().Value.BaseAddress;
});
builder.Services.AddScoped<IMercadoPagoWebhookSignatureValidator, MercadoPagoWebhookSignatureValidator>();
builder.Services.AddScoped<IPaymentApprovalHandler, NoOpPaymentApprovalHandler>();
builder.Services.AddScoped<PaymentOrchestrationService>();
builder.Services.AddScoped<IDriverPaymentTerminalService, DriverPaymentTerminalService>();
builder.Services.AddScoped<IPaymentTerminalEligibilityService, PaymentTerminalEligibilityService>();
builder.Services.AddHttpClient<IMercadoPagoPointTerminalDiscovery, MercadoPagoPointTerminalDiscovery>((sp, client) =>
{
    var options = sp.GetRequiredService<IOptions<MercadoPagoPointOptions>>().Value;
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(options.RequestTimeoutSeconds, 1, 60));
});
var pointStagingOneRealTestEnabled = builder.Configuration.GetValue<bool>(PointStagingOneRealTestOptions.ConfigurationKey);
builder.Services.Configure<PointStagingOneRealTestOptions>(options => options.Enabled = pointStagingOneRealTestEnabled);
builder.Services.AddSingleton<PointStagingOneRealTestAttemptGate>();
builder.Services.AddHttpClient<IPointStagingOneRealTestClient, MercadoPagoPointStagingOneRealTestClient>((sp, client) =>
{
    var options = sp.GetRequiredService<IOptions<MercadoPagoPointOptions>>().Value;
    client.BaseAddress = options.BaseAddress;
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(options.RequestTimeoutSeconds, 1, 60));
});
builder.Services.AddOptions<MercadoPagoPointOptions>()
    .Bind(builder.Configuration.GetSection(MercadoPagoPointOptions.SectionName))
    .Configure(options =>
    {
        options.Enabled = mercadoPagoPointEnabled;
        options.StagingRealEnabled = pointStagingRealEnabled;
        options.ProductionEnabled = pointProductionEnabled;
        if (string.IsNullOrWhiteSpace(options.Environment))
        {
            options.Environment = builder.Environment.EnvironmentName;
        }
    })
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<MercadoPagoPointOptions>, MercadoPagoPointReceivablesStartupValidator>();
builder.Services.Configure<MercadoPagoPointReceivablesOptions>(builder.Configuration.GetSection(MercadoPagoPointReceivablesOptions.SectionName));
builder.Services.Configure<PointReceivablesOptions>(builder.Configuration.GetSection(PointReceivablesOptions.SectionName));
builder.Services.Configure<WmcPointReceivablesOptions>(builder.Configuration.GetSection(WmcPointReceivablesOptions.SectionName));
builder.Services.AddScoped<IWmcPointReceivablesReader, WmcPointReceivablesReader>();
builder.Services.AddHttpClient<IMercadoPagoPointPaymentsSearchClient, MercadoPagoPointPaymentsSearchClient>((sp, client) =>
{
    var pointOptions = sp.GetRequiredService<IOptions<MercadoPagoPointOptions>>().Value;
    client.BaseAddress = pointOptions.BaseAddress;
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(pointOptions.RequestTimeoutSeconds, 1, 60));
})
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RemoveAllLoggers();
builder.Services.AddScoped<IMercadoPagoPointReceivablesSyncService, MercadoPagoPointReceivablesSyncService>();
builder.Services.AddScoped<IPointReceivablesReportQuery, PointReceivablesReportQuery>();
builder.Services.AddSingleton<IPointReceivablesReportExporter, PointReceivablesReportExporter>();
builder.Services.AddSingleton<MercadoPagoPointAssociationMatcher>();
builder.Services.AddIfEnabled(builder.Environment, builder.Configuration);
if (mercadoPagoPointEnabled)
{
    builder.Services.AddHttpClient<IPointPaymentProvider, MercadoPagoPointPaymentProvider>((sp, client) =>
    {
        var options = sp.GetRequiredService<IOptions<MercadoPagoPointOptions>>().Value;
        client.BaseAddress = options.BaseAddress;
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(options.RequestTimeoutSeconds, 1, 60));
    });
}
else
{
    builder.Services.AddScoped<IPointPaymentProvider, DisabledPointPaymentProvider>();
}
builder.Services.AddSingleton<PointPaymentAttemptGate>();
builder.Services.AddScoped<IPointPaymentOrderConcurrencyLock, PointPaymentOrderConcurrencyLock>();
builder.Services.AddScoped<IPointPaymentOrchestrationService, PointPaymentOrchestrationService>();
builder.Services.AddOptions<WmcOrderFileOptions>()
    .Bind(builder.Configuration.GetSection(WmcOrderFileOptions.SectionName))
    .Validate(WmcOrderFileOptions.HasValidSupplierCnpj,
        "WmcOrderFile:SupplierCnpj deve conter exatamente 14 digitos.")
    .ValidateOnStart();
builder.Services.AddSingleton<WmcOrderFileGenerator>();
builder.Services.Configure<WmcFileDropOptions>(builder.Configuration.GetSection(WmcFileDropOptions.SectionName));
builder.Services.AddScoped<WmcFileDropErpOrderIntegration>();
builder.Services.Configure<WmcJsonOrderOptions>(builder.Configuration.GetSection(WmcJsonOrderOptions.SectionName));
builder.Services.AddSingleton<WmcMobileOrderPayloadBuilder>();
builder.Services.AddScoped<IWmcTransmissionIdAllocator, WmcTransmissionIdAllocator>();
builder.Services.AddHttpClient<WmcJsonOrderErpIntegration>();
builder.Services.AddScoped<WmcAutomaticOrderIntegration>();
builder.Services.AddScoped<IErpOrderIntegration>(services => services.GetRequiredService<WmcAutomaticOrderIntegration>());
builder.Services.AddSingleton<WmcJsonOrderWorkerRuntime>();
// WMC FileDrop remains available through the explicit manual TXT export action.
// Automatic WMC workers are hosted only outside Production.
if (!builder.Environment.IsProduction())
{
    builder.Services.AddHostedService<WmcJsonOrderHomologationBackgroundService>();
    builder.Services.AddHostedService<WmcJsonOrderAutomaticBackgroundService>();
}
builder.Services.Configure<WmcFirebirdOptions>(builder.Configuration.GetSection(WmcFirebirdOptions.SectionName));
builder.Services.Configure<WmcCustomerImportOptions>(builder.Configuration.GetSection(WmcCustomerImportOptions.SectionName));
builder.Services.Configure<WmcSyncOptions>(builder.Configuration.GetSection(WmcSyncOptions.SectionName));
builder.Services.Configure<WmcPriceImportOptions>(builder.Configuration.GetSection(WmcPriceImportOptions.SectionName));
builder.Services.Configure<WmcInitialLoadReleaseOptions>(builder.Configuration.GetSection(WmcInitialLoadReleaseOptions.SectionName));
builder.Services.AddScoped<WmcInitialLoadReadinessReleaseService>();
builder.Services.AddScoped<IWmcConnectionFactory, WmcFirebirdConnectionFactory>();
builder.Services.AddScoped<IWmcFirebirdReader, WmcFirebirdReader>();
builder.Services.AddScoped<IWmcSchemaInspector, WmcSchemaInspector>();
builder.Services.AddScoped<IWmcCustomerReader, WmcCustomerReader>();
builder.Services.AddScoped<IWmcCustomerPaymentConditionReader, WmcCustomerPaymentConditionReader>();
builder.Services.AddScoped<WmcCustomerImportService>();
builder.Services.AddScoped<IWmcProductReader, WmcProductReader>();
builder.Services.AddScoped<IWmcBrandReader, WmcBrandReader>();
builder.Services.AddScoped<IWmcSellerReader, UndiscoveredWmcSellerReader>();
builder.Services.AddScoped<WmcSyncService>();
builder.Services.AddScoped<WmcProductPreviewService>();
builder.Services.AddScoped<WmcProductImportService>();
builder.Services.AddScoped<WmcProductConfirmationPresentationService>();
builder.Services.AddScoped<WmcBimboStagingImportService>();
builder.Services.AddSingleton<WmcSyncCoordinator>();
if (!builder.Environment.IsProduction())
{
    builder.Services.AddHostedService<WmcSyncWorker>();
}
builder.Services.AddHealthChecks().AddCheck<WmcFirebirdHealthCheck>("wmc-firebird");
builder.Services.AddScoped<IAuthorizationHandler, ApprovedCustomerHandler>();
builder.Services.AddScoped<IAuthorizationHandler, LinkedSalesRepresentativeHandler>();
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(
        OrofoodsPolicies.ApprovedCustomer,
        policy => policy.RequireAuthenticatedUser().AddRequirements(new ApprovedCustomerRequirement()));
    options.AddPolicy(
        OrofoodsPolicies.LinkedSalesRepresentative,
        policy => policy.RequireAuthenticatedUser().AddRequirements(new LinkedSalesRepresentativeRequirement()));
});
builder.Services.AddControllersWithViews(options => AdminModelBindingMessages.Configure(options));
builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    var brazilianPortuguese = new CultureInfo("pt-BR");
    options.DefaultRequestCulture = new RequestCulture(brazilianPortuguese);
    options.SupportedCultures = [brazilianPortuguese];
    options.SupportedUICultures = [brazilianPortuguese];
});
builder.Services.AddOpenApi();
builder.Services.AddSession();
builder.Services.AddSingleton(TimeProvider.System);

var app = builder.Build();

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseRequestLocalization();

if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseMiddleware<BadImageRequestDiagnosticsMiddleware>();

if (!app.Environment.IsDevelopment())
{
    app.UseForwardedHeaders();
    app.UseHttpsRedirection();
}
app.UseRouting();
app.UseRateLimiter();
app.UseSession();
app.UseAuthentication();
app.UseMiddleware<MustChangePasswordMiddleware>();
app.UseMiddleware<AdminSellerContextMiddleware>();
app.UseMiddleware<AuthenticatedResponseCacheMiddleware>();
app.UseAuthorization();

app.MapStaticAssets();

app.MapControllerRoute(
    name: "areas",
    pattern: "{area:exists}/{controller=Dashboard}/{action=Index}/{id?}");

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

app.MapControllers();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapRazorPages()
    .WithStaticAssets();

app.MapGet("/health", async (
    HttpResponse response,
    ApplicationDbContext db,
    CancellationToken cancellationToken) =>
{
    response.Headers.CacheControl = "no-store";

    try
    {
        var databaseOnline = await db.Database.CanConnectAsync(cancellationToken);
        return databaseOnline
            ? Results.Ok(new { status = "healthy" })
            : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
    catch
    {
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
});

app.MapHealthChecks("/health/wmc").RequireAuthorization(policy => policy.RequireRole("Administrador"));

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

    if (app.Environment.IsDevelopment())
    {
        db.Database.EnsureCreated();
        await SeedData.InitializeAsync(scope.ServiceProvider);
    }
    else if (!app.Environment.IsProduction())
    {
        if (StartupEnvironmentPolicy.ShouldApplyMigrations(app.Environment))
            await db.Database.MigrateAsync();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        await SeedData.EnsureSellerRoleAsync(roleManager);
    }
}

app.Run();
