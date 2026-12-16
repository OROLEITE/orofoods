using System.Data;
using Microsoft.EntityFrameworkCore;
using Orofoods.Web.Data;

namespace Orofoods.Web.Services.Diagnostics;

public interface IMigrationHistoryDiagnosticsReader
{
    Task<IReadOnlyList<string>> ReadAppliedMigrationIdsAsync(CancellationToken cancellationToken = default);
}

public sealed class EfMigrationHistoryDiagnosticsReader(ApplicationDbContext db) : IMigrationHistoryDiagnosticsReader
{
    private const string ReadOnlyTransactionCommand = "SET TRANSACTION READ ONLY;";
    private const string AppliedMigrationIdsQuery = """
        SELECT "MigrationId" AS "Value"
        FROM public."__EFMigrationsHistory"
        ORDER BY "MigrationId";
        """;

    public async Task<IReadOnlyList<string>> ReadAppliedMigrationIdsAsync(CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead,
            cancellationToken);

        try
        {
            await db.Database.ExecuteSqlRawAsync(ReadOnlyTransactionCommand, cancellationToken);
            var migrationIds = await db.Database.SqlQueryRaw<string>(AppliedMigrationIdsQuery)
                .ToListAsync(cancellationToken);

            await transaction.RollbackAsync(CancellationToken.None);
            return migrationIds;
        }
        catch
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
            catch
            {
                // Disposing the transaction/connection also abandons a failed read-only transaction.
            }

            throw;
        }
    }
}
