using Microsoft.Extensions.DataIngestion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Raggar.DataIngestion.MarkItDown;

/// <summary>Registration helpers for <see cref="MarkItDownDocumentReader"/>.</summary>
public static class MarkItDownServiceCollectionExtensions
{
    /// <summary>
    /// Registers a MarkItDown reader for an MCP server, failing at startup rather than on the
    /// first document when the endpoint is missing.
    /// </summary>
    /// <remarks>
    /// The reader itself only holds options, so it is registered as a singleton. It is registered
    /// under its concrete type only: <see cref="IngestionDocumentReader"/> stays free for the
    /// router (or whatever the host arbitrates), because two packages claiming the same interface
    /// with <c>TryAdd</c> would make the winner a matter of call order.
    /// </remarks>
    public static IServiceCollection AddMarkItDownReader(
        this IServiceCollection services,
        Action<MarkItDownOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new MarkItDownOptions();
        configure(options);
        options.Validate();

        services.TryAddSingleton(options);
        services.TryAddSingleton<MarkItDownDocumentReader>();

        return services;
    }
}