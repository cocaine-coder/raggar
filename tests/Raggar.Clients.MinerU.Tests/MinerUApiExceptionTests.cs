using System.Net;
using System.Text;
using Raggar.Clients.MinerU;

namespace Raggar.Clients.MinerU.Tests;

public class MinerUApiExceptionTests
{
    [Fact]
    public async Task A_failed_parse_surfaces_the_per_file_error_not_a_generic_message()
    {
        // What the server actually answers for a parse that failed inside the engine: HTTP 409
        // with a whole job body, where the reason lives in files[].error.
        const string body = """
            {
              "status": "failed",
              "files": [
                {
                  "name": "tutorial.pdf",
                  "status": "failed",
                  "error": { "type": "engine_error", "code": "parse_failed", "message": "Device string must not be empty" }
                }
              ]
            }
            """;

        MinerUApiException exception = await Assert.ThrowsAsync<MinerUApiException>(
            () => RunAgainstAsync(HttpStatusCode.Conflict, body));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal("parse_failed", exception.Error?.Code);
        Assert.Contains("Device string must not be empty", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unstructured_error_body_still_lands_in_the_message()
    {
        // FastAPI answers validation failures with {"detail": ...}, which is not the documented
        // error shape; the body has to reach the caller anyway.
        const string body = """{"detail":"Value error, page_range is invalid"}""";

        MinerUApiException exception = await Assert.ThrowsAsync<MinerUApiException>(
            () => RunAgainstAsync(HttpStatusCode.BadRequest, body));

        Assert.Null(exception.Error);
        Assert.Contains("page_range is invalid", exception.Message, StringComparison.Ordinal);
    }

    private static async Task RunAgainstAsync(HttpStatusCode status, string body)
    {
        using var http = new HttpClient(new StubHandler(status, body))
        {
            BaseAddress = new Uri("http://localhost:8000"),
        };

        await new MinerUClient(http).GetHealthAsync();
    }

    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
    }
}