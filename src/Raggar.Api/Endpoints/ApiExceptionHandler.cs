using Microsoft.AspNetCore.Diagnostics;
using Raggar.Api.Domain;

namespace Raggar.Api.Endpoints;

/// <summary>
/// Maps <see cref="NotFoundException"/> to 404 and lets everything else be a 500.
/// </summary>
/// <remarks>
/// Without this, asking for another tenant's space threw <c>InvalidOperationException</c> and came
/// back as a 500 — which is both the wrong answer and a bad signal, because it makes an ordinary
/// "not yours" look like a server fault in monitoring.
/// </remarks>
public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is not NotFoundException)
        {
            return false;
        }

        logger.LogDebug(exception, "Not found: {Message}", exception.Message);
        httpContext.Response.StatusCode = StatusCodes.Status404NotFound;
        await httpContext.Response.WriteAsJsonAsync(new { error = exception.Message }, cancellationToken)
            .ConfigureAwait(false);

        return true;
    }
}