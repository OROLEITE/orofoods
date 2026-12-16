using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Orofoods.Web.Models.Identity;
using Orofoods.Web.Services.Diagnostics;

namespace Orofoods.Web.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = ApplicationRoles.Administrator)]
[Route("Admin/Diagnostics/MigrationHistory")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class MigrationHistoryDiagnosticsController(
    IMigrationHistoryDiagnosticsReader reader,
    IHostEnvironment hostEnvironment,
    IConfiguration configuration,
    ILogger<MigrationHistoryDiagnosticsController> logger) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        if (!hostEnvironment.IsProduction()
            || !configuration.GetValue<bool>("Diagnostics:EfMigrationsHistoryEnabled"))
        {
            return NotFound();
        }

        try
        {
            var migrationIds = await reader.ReadAppliedMigrationIdsAsync(cancellationToken);
            return Ok(migrationIds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                "EF migration history diagnostic failed. FailureType={FailureType}",
                exception.GetType().Name);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                message = "Não foi possível consultar o histórico de migrations."
            });
        }
    }
}
