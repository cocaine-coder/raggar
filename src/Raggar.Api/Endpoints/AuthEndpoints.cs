using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MinimalApi.Extensions.Security;
using MinimalApi.Extensions.Security.Models;
using Raggar.Api.Domain;
using Raggar.Api.Persistence;

namespace Raggar.Api.Endpoints;

/// <summary>
/// Token issuing and refresh.
/// </summary>
/// <remarks>
/// P0 has no user table, so tokens are minted by a development endpoint that is off unless
/// <c>Auth:DevSecret</c> is configured. That is deliberately blunt: a real login (users, password
/// hashing, tenant membership) is P2, and a half-real one would be worse than an obviously fake
/// one — it would look production-ready while issuing tokens to anyone who can read a claim.
/// </remarks>
public static class AuthEndpoints
{
    /// <summary>Request body of the development token endpoint.</summary>
    public sealed record DevTokenRequest(string TenantId, string[]? Groups);

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/auth/dev-token", IssueDevTokenAsync).AllowAnonymous();

        // Not RequireAuthorization on purpose: the refresh token in the body *is* the credential,
        // and requiring a Bearer token would deadlock exactly when the access token expired.
        app.MapPost("/api/auth/refresh", Refresh).AllowAnonymous();

        return app;
    }

    private static async Task<IResult> IssueDevTokenAsync(
        DevTokenRequest request,
        HttpContext http,
        SecurityJwtTokenService tokenService,
        RaggarDbContext dbContext,
        IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        string? expected = configuration["Auth:DevSecret"];
        if (string.IsNullOrEmpty(expected))
        {
            return Results.Problem(
                "Development tokens are disabled. Set Auth:DevSecret to enable them.",
                statusCode: StatusCodes.Status404NotFound);
        }

        string provided = http.Request.Headers["X-Dev-Secret"].ToString();
        if (!FixedTimeEquals(provided, expected))
        {
            return Results.Unauthorized();
        }

        if (string.IsNullOrWhiteSpace(request.TenantId))
        {
            return Results.BadRequest(new { error = "tenantId is required." });
        }

        bool known = await dbContext.Tenants
            .AnyAsync(tenant => tenant.Id == request.TenantId && tenant.Enabled, cancellationToken)
            .ConfigureAwait(false);

        if (!known)
        {
            return Results.NotFound(new { error = $"Unknown or disabled tenant '{request.TenantId}'." });
        }

        List<Claim> claims =
        [
            new(TenantScope.TenantClaim, request.TenantId),
            new(ClaimTypes.NameIdentifier, "dev"),
        ];
        claims.AddRange((request.Groups ?? []).Select(group => new Claim(TenantScope.GroupsClaim, group)));

        return Results.Ok(tokenService.GenerateToken(claims));
    }

    private static IResult Refresh(RefreshTokenRequest request, SecurityJwtTokenService tokenService)
    {
        try
        {
            return Results.Ok(tokenService.RefreshToken(request));
        }
        catch (SecurityTokenRefreshException exception)
        {
            return exception.Failure switch
            {
                SecurityTokenRefreshFailure.Malformed => Results.BadRequest(new { error = "malformed refresh token" }),
                SecurityTokenRefreshFailure.Expired => Results.UnprocessableEntity(new { error = "refresh token expired" }),
                _ => Results.UnprocessableEntity(new { error = exception.Failure.ToString() }),
            };
        }
    }

    private static bool FixedTimeEquals(string left, string right)
    {
        byte[] a = Encoding.UTF8.GetBytes(left);
        byte[] b = Encoding.UTF8.GetBytes(right);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }
}