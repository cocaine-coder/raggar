using Microsoft.Extensions.DependencyInjection.Extensions;
using Raggar.Rerank;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Registers <see cref="RerankerHttpClient"/> on top of <see cref="IHttpClientFactory"/>.
/// </summary>
public static class RerankerHttpServiceCollectionExtensions
{
    /// <summary>Name of the <see cref="IHttpClientFactory"/> client used by
    /// <see cref="AddRerankerHttp(IServiceCollection, Action{RerankerHttpOptions}?)"/>.</summary>
    public const string DefaultClientName = "Raggar.Rerank";

    /// <summary>
    /// Registers <see cref="IReranker"/> (as a singleton) backed by a named
    /// <see cref="HttpClient"/> from <see cref="IHttpClientFactory"/>.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configure">
    /// Configures the options. Called once, immediately, and validated right here so a
    /// misconfiguration fails at startup instead of on the first query.
    /// </param>
    /// <returns>
    /// The <see cref="IHttpClientBuilder"/>, so the pipeline can be extended further
    /// (a proxy, resilience handlers, or a stub transport in tests).
    /// </returns>
    public static IHttpClientBuilder AddRerankerHttp(
        this IServiceCollection services,
        Action<RerankerHttpOptions>? configure = null) =>
        services.AddRerankerHttp(DefaultClientName, configure);

    /// <summary>
    /// Registers <see cref="IReranker"/> (as a singleton) backed by the named
    /// <see cref="HttpClient"/> <paramref name="clientName"/>.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="clientName">Name of the named client to create and configure.</param>
    /// <param name="configure">Configures the options, once, immediately.</param>
    /// <returns>The <see cref="IHttpClientBuilder"/> for further configuration.</returns>
    /// <remarks>
    /// <para>
    /// The named client is configured with <see cref="System.Threading.Timeout.InfiniteTimeSpan"/>
    /// because deadlines are applied per request from <see cref="RerankerHttpOptions.Timeout"/>;
    /// leaving <see cref="HttpClient.Timeout"/> at its 100 second default would time out a
    /// legitimately slower call first, with a less useful message.
    /// </para>
    /// <para>
    /// <c>PooledConnectionLifetime</c> is set so a long-lived handler still re-resolves DNS,
    /// which is what lets the reranker itself be a singleton without the stale-endpoint problem
    /// that made "new HttpClient per call" popular.
    /// </para>
    /// </remarks>
    public static IHttpClientBuilder AddRerankerHttp(
        this IServiceCollection services,
        string clientName,
        Action<RerankerHttpOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientName);

        var options = new RerankerHttpOptions();
        configure?.Invoke(options);
        options.Validate();

        IHttpClientBuilder builder = services.AddHttpClient(clientName);
        builder.ConfigureHttpClient(client =>
        {
            client.Timeout = System.Threading.Timeout.InfiniteTimeSpan;

            // The endpoint comes from RerankerHttpOptions.BaseUrl, which may already name the
            // full path; a BaseAddress here would silently prefix it a second time.
            client.BaseAddress = null;
        });
        builder.ConfigurePrimaryHttpMessageHandler(RerankerHttpClient.CreateDefaultHandler);

        services.TryAddSingleton(sp => new RerankerHttpClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(clientName),
            options));
        services.TryAddSingleton<IReranker>(sp => sp.GetRequiredService<RerankerHttpClient>());

        return builder;
    }
}