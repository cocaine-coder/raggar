using Xunit;

namespace Raggar.Clients.MinerU.Tests;

/// <summary>
/// A fact that runs against a live MinerU server. It is skipped unless the
/// <c>MINERU_SMOKE</c> environment variable is set to <c>true</c>.
/// </summary>
public sealed class LiveServerFactAttribute : FactAttribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LiveServerFactAttribute"/> class.
    /// </summary>
    public LiveServerFactAttribute()
    {
        if (!string.Equals(
                Environment.GetEnvironmentVariable("MINERU_SMOKE"),
                "true",
                StringComparison.OrdinalIgnoreCase))
        {
            Skip = "Set MINERU_SMOKE=true to run the tests against a live MinerU server.";
        }
    }
}
