namespace Raggar.Clients.MinerU;

/// <summary>
/// Options for connecting to a MinerU server.
/// </summary>
public sealed class MinerUClientOptions
{
    /// <summary>
    /// Base address of the MinerU server, e.g. <c>http://localhost:8000</c>.
    /// </summary>
    public Uri BaseAddress { get; set; } = new("http://localhost:8000");

    /// <summary>
    /// Optional API token sent as a bearer token on every request.
    /// </summary>
    public string? Token { get; set; }

    /// <summary>
    /// Request timeout. <see cref="System.Threading.Timeout.InfiniteTimeSpan"/> means no timeout.
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(5);
}
