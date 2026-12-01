using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Raggar.Clients.MinerU;

/// <summary>
/// Extension methods for registering the MinerU client.
/// </summary>
public static class MinerUClientServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IMinerUClient"/> backed by <see cref="IHttpClientFactory"/>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Optional callback to configure the client options.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddMinerUClient(
        this IServiceCollection services,
        Action<MinerUClientOptions>? configure = null)
    {
        services.AddOptions<MinerUClientOptions>();

        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.AddHttpClient<IMinerUClient, MinerUClient>((serviceProvider, httpClient) =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<MinerUClientOptions>>().Value;

            httpClient.BaseAddress = options.BaseAddress;
            httpClient.Timeout = options.Timeout;

            if (!string.IsNullOrWhiteSpace(options.Token))
            {
                httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.Token);
            }
        });

        return services;
    }
}
