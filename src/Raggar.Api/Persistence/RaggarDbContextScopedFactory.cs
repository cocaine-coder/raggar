using Microsoft.EntityFrameworkCore;
using MinimalApi.Extensions.EFCore;
using Raggar.Api.Domain;

namespace Raggar.Api.Persistence;

/// <summary>
/// Rents a pooled <see cref="RaggarDbContext"/> and pins it to the tenant of the current unit of
/// work.
/// </summary>
/// <remarks>
/// Pooled contexts are reused, so the previous request's identity is still on the instance when
/// it is rented again. Setting the scope on every rent — rather than once in a constructor — is
/// what keeps one request's tenant from leaking into the next one's queries.
/// </remarks>
public sealed class RaggarDbContextScopedFactory(
    IDbContextFactory<RaggarDbContext> pooledFactory,
    TenantScope tenantScope) : DbContextScopedFactory<RaggarDbContext>(pooledFactory)
{
    protected override void OnCreateDbContext(RaggarDbContext dbContext) => dbContext.Scope = tenantScope;
}