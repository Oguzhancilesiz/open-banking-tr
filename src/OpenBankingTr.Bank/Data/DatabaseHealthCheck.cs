using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace OpenBankingTr.Bank.Data;

public sealed class DatabaseHealthCheck(BankDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default) =>
        await db.Database.CanConnectAsync(cancellationToken) ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
}
