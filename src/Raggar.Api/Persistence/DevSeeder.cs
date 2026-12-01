using Microsoft.EntityFrameworkCore;
using Raggar.Api.Domain;

namespace Raggar.Api.Persistence;

/// <summary>
/// Creates the development tenant at startup, when <c>Dev:TenantId</c> is configured.
/// </summary>
/// <remarks>
/// P0 has no tenant self-service, and the token endpoint refuses to mint a token for a tenant that
/// does not exist — which would make a fresh install impossible to use. This seeds exactly one
/// tenant and nothing else: no spaces, no documents, no users.
/// </remarks>
public sealed class DevSeeder(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<DevSeeder> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        string? tenantId = configuration["Dev:TenantId"];
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            return;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<RaggarDbContext>();

        bool exists = await dbContext.Tenants
            .AnyAsync(tenant => tenant.Id == tenantId, cancellationToken)
            .ConfigureAwait(false);

        if (exists)
        {
            return;
        }

        dbContext.Tenants.Add(new Tenant { Id = tenantId, Name = tenantId });
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Seeded development tenant '{TenantId}'.", tenantId);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}