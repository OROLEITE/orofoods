using System.Data.Common;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Orofoods.Web.Areas.Admin.Controllers;
using Orofoods.Web.Data;
using Orofoods.Web.Models.Identity;
using Orofoods.Web.Services.Diagnostics;

namespace Orofoods.Web.Tests.Controllers;

public sealed class MigrationHistoryDiagnosticsControllerTests
{
    [Fact]
    public void Endpoint_is_an_administrator_only_get()
    {
        var controllerType = typeof(MigrationHistoryDiagnosticsController);
        var authorize = controllerType.GetCustomAttribute<AuthorizeAttribute>();
        var action = controllerType.GetMethod(nameof(MigrationHistoryDiagnosticsController.Index));

        Assert.Equal(ApplicationRoles.Administrator, authorize?.Roles);
        Assert.NotNull(action?.GetCustomAttribute<HttpGetAttribute>());
    }

    [Theory]
    [InlineData("Staging", true)]
    [InlineData("Development", true)]
    [InlineData("Production", false)]
    public async Task Disabled_flag_or_nonproduction_environment_returns_404_without_reading(
        string environment,
        bool enabled)
    {
        var reader = new FakeReader(["20261216123342_AddMercadoPagoPointReceivables"]);
        var controller = CreateController(reader, environment, enabled);

        var result = await controller.Index(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        Assert.Equal(0, reader.Calls);
    }

    [Fact]
    public async Task Missing_flag_defaults_to_disabled()
    {
        var reader = new FakeReader(["20261216123342_AddMercadoPagoPointReceivables"]);
        var controller = CreateController(reader, "Production", enabled: null);

        var result = await controller.Index(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        Assert.Equal(0, reader.Calls);
    }

    [Fact]
    public async Task Production_with_flag_enabled_returns_only_applied_migration_ids()
    {
        var expected = new[]
        {
            "20261114120956_AddWhatsAppContactProfileName",
            "20261216123342_AddMercadoPagoPointReceivables"
        };
        var reader = new FakeReader(expected);
        var controller = CreateController(reader, "Production", enabled: true);

        var result = Assert.IsType<OkObjectResult>(await controller.Index(CancellationToken.None));

        Assert.Equal(expected, Assert.IsAssignableFrom<IReadOnlyList<string>>(result.Value));
        Assert.Equal(1, reader.Calls);
    }

    [Fact]
    public async Task Read_failure_returns_generic_response_without_exception_details()
    {
        var reader = new FakeReader { Failure = new InvalidOperationException("Host=secret; customer=private") };
        var controller = CreateController(reader, "Production", enabled: true);

        var result = Assert.IsType<ObjectResult>(await controller.Index(CancellationToken.None));
        var responseBody = JsonSerializer.Serialize(result.Value);
        using var responseJson = JsonDocument.Parse(responseBody);

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, result.StatusCode);
        Assert.Equal(
            "Não foi possível consultar o histórico de migrations.",
            responseJson.RootElement.GetProperty("message").GetString());
        Assert.DoesNotContain("secret", responseBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private", responseBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Reader_selects_only_migration_ids_in_read_only_transaction_and_rolls_back()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using (var setup = connection.CreateCommand())
        {
            setup.CommandText = """
                ATTACH DATABASE ':memory:' AS public;
                CREATE TABLE public."__EFMigrationsHistory" (
                    "MigrationId" TEXT NOT NULL PRIMARY KEY,
                    "ProductVersion" TEXT NOT NULL
                );
                INSERT INTO public."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
                VALUES ('20261216123342_AddMercadoPagoPointReceivables', '10.0.16');
                """;
            await setup.ExecuteNonQueryAsync();
        }

        var commandObserver = new ReadOnlyCommandObserver();
        var transactionObserver = new RollbackObserver();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(commandObserver, transactionObserver)
            .Options;
        await using var db = new ApplicationDbContext(options);
        var reader = new EfMigrationHistoryDiagnosticsReader(db);

        var migrations = await reader.ReadAppliedMigrationIdsAsync(CancellationToken.None);

        Assert.Equal(["20261216123342_AddMercadoPagoPointReceivables"], migrations);
        Assert.True(commandObserver.ReadOnlyCommandSeen);
        Assert.Contains("public.\"__EFMigrationsHistory\"", commandObserver.HistoryQuery, StringComparison.Ordinal);
        Assert.Contains("\"MigrationId\"", commandObserver.HistoryQuery, StringComparison.Ordinal);
        Assert.DoesNotContain("ProductVersion", commandObserver.HistoryQuery, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, transactionObserver.RollbackCount);
    }

    private static MigrationHistoryDiagnosticsController CreateController(
        FakeReader reader,
        string environment,
        bool? enabled)
    {
        var values = new Dictionary<string, string?>();
        if (enabled is { } enabledValue)
            values["Diagnostics:EfMigrationsHistoryEnabled"] = enabledValue ? "true" : "false";

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

        return new MigrationHistoryDiagnosticsController(
            reader,
            new TestHostEnvironment(environment),
            configuration,
            NullLogger<MigrationHistoryDiagnosticsController>.Instance);
    }

    private sealed class FakeReader(IReadOnlyList<string>? result = null) : IMigrationHistoryDiagnosticsReader
    {
        public int Calls { get; private set; }
        public Exception? Failure { get; init; }

        public Task<IReadOnlyList<string>> ReadAppliedMigrationIdsAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Failure is not null) throw Failure;
            return Task.FromResult(result ?? (IReadOnlyList<string>)[]);
        }
    }

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Orofoods.Tests";
        public string ContentRootPath { get; set; } = Directory.GetCurrentDirectory();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class ReadOnlyCommandObserver : DbCommandInterceptor
    {
        public bool ReadOnlyCommandSeen { get; private set; }
        public string HistoryQuery { get; private set; } = "";

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("SET TRANSACTION READ ONLY", StringComparison.OrdinalIgnoreCase))
            {
                ReadOnlyCommandSeen = true;
                command.CommandText = "SELECT 1;";
            }

            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<System.Data.Common.DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("__EFMigrationsHistory", StringComparison.Ordinal))
                HistoryQuery = command.CommandText;

            return ValueTask.FromResult(result);
        }
    }

    private sealed class RollbackObserver : DbTransactionInterceptor
    {
        public int RollbackCount { get; private set; }

        public override Task TransactionRolledBackAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            RollbackCount++;
            return Task.CompletedTask;
        }
    }
}
