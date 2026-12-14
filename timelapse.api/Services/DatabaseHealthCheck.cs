using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using timelapse.infrastructure;

namespace timelapse.api.Services
{
    // Backs GET /healthz: healthy only once the app can actually reach its database, since that's
    // what failed for a couple of minutes after deploys while the static pages still loaded. The
    // deploy workflow waits on this, and App Service's health check can use it too.
    public class DatabaseHealthCheck : IHealthCheck
    {
        private readonly AppDbContext _db;

        public DatabaseHealthCheck(AppDbContext db)
        {
            _db = db;
        }

        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                await _db.Database.ExecuteSqlRawAsync("SELECT 1", timeout.Token);
                return HealthCheckResult.Healthy();
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // The reason goes to the log, not the anonymous response.
                return HealthCheckResult.Unhealthy("Database unreachable", ex);
            }
        }
    }
}
