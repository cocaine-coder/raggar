namespace Raggar.Api.Domain;

/// <summary>
/// The tenant the current unit of work belongs to.
/// </summary>
/// <remarks>
/// <para>
/// One scoped instance per request, and one per job: an HTTP request takes the tenant from the
/// token's <c>tenant_id</c> claim, a background job takes it from the row it claimed. Nothing
/// reads a tenant from the request body, a query string, or a header — a client that could name
/// its own tenant could read another one's documents.
/// </para>
/// <para>
/// The value is resolved lazily and cached, because the same context is also asked during
/// <see cref="Persistence.RaggarDbContext"/> model construction, where an HTTP context may not
/// exist yet.
/// </para>
/// </remarks>
public sealed class TenantScope(IHttpContextAccessor accessor)
{
    /// <summary>Claim the token must carry. Issued by the login endpoint, never by a client.</summary>
    public const string TenantClaim = "tenant_id";

    /// <summary>Optional group claim, used for chunk-level ACL later.</summary>
    public const string GroupsClaim = "groups";

    private string? _assumed;
    private bool _resolved;
    private string? _tenantId;
    private string[] _groups = [];

    /// <summary>
    /// The tenant of this unit of work, or <c>null</c> when there is none (unauthenticated
    /// request, startup seeding before any tenant is assumed).
    /// </summary>
    public string? TenantId
    {
        get
        {
            if (_assumed is not null)
            {
                return _assumed;
            }

            if (!_resolved)
            {
                var principal = accessor.HttpContext?.User;
                _tenantId = principal?.FindFirst(TenantClaim)?.Value;
                _groups = principal?.FindAll(GroupsClaim).Select(claim => claim.Value).ToArray() ?? [];
                _resolved = true;
            }

            return _tenantId;
        }
    }

    /// <summary>Groups the caller belongs to, for ACL filtering.</summary>
    public IReadOnlyList<string> Groups => _groups;

    /// <summary>True when a tenant has been established.</summary>
    public bool IsSet => !string.IsNullOrEmpty(TenantId);

    /// <summary>
    /// Pins the scope to one tenant without a token — for the job worker and for seeding.
    /// </summary>
    public void Assume(string tenantId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        _assumed = tenantId;
    }
}