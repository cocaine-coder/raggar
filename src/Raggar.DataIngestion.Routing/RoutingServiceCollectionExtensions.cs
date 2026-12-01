using Microsoft.Extensions.DataIngestion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Raggar.DataIngestion.Routing;

/// <summary>Registration helpers for <see cref="DocumentReaderRouter"/>.</summary>
public static class RoutingServiceCollectionExtensions
{
    /// <summary>
    /// Registers the router as the application's <see cref="IngestionDocumentReader"/> from
    /// readers resolved out of the container.
    /// </summary>
    /// <example>
    /// <code>
    /// services.AddMinerUReader(...);
    /// services.AddMarkItDownReader(...);
    ///
    /// services.AddDocumentRouter((routes, sp) => routes
    ///     .Map(".pdf", "mineru", sp.GetRequiredService&lt;MinerUReader&gt;())
    ///     .Map(".png", "mineru", sp.GetRequiredService&lt;MinerUReader&gt;())
    ///     .Map(".docx", "markitdown", sp.GetRequiredService&lt;MarkItDownDocumentReader&gt;()));
    /// </code>
    /// </example>
    /// <remarks>
    /// The router is a singleton, so the readers it resolves must live at least that long —
    /// registering a scoped reader here turns it into a captive dependency.
    /// </remarks>
    public static IServiceCollection AddDocumentRouter(
        this IServiceCollection services,
        Action<DocumentRouterOptions, IServiceProvider> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.TryAddSingleton(provider =>
        {
            var options = new DocumentRouterOptions();
            configure(options, provider);
            return new DocumentReaderRouter(options);
        });
        services.TryAddSingleton<IngestionDocumentReader>(sp => sp.GetRequiredService<DocumentReaderRouter>());

        return services;
    }

    /// <summary>
    /// Registers the router from readers created by the caller — for hosts that do not resolve
    /// readers from DI.
    /// </summary>
    public static IServiceCollection AddDocumentRouter(
        this IServiceCollection services,
        DocumentReaderRouter router)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(router);

        services.TryAddSingleton(router);
        services.TryAddSingleton<IngestionDocumentReader>(sp => sp.GetRequiredService<DocumentReaderRouter>());

        return services;
    }
}