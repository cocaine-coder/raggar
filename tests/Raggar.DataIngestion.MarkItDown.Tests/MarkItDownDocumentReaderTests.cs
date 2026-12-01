using Microsoft.Extensions.DataIngestion;
using Microsoft.Extensions.DependencyInjection;
using Raggar.DataIngestion.Routing;

namespace Raggar.DataIngestion.MarkItDown.Tests;

public class MarkItDownDocumentReaderTests
{
    // Port 1 is never an MCP server, so this fails immediately instead of hanging.
    private static readonly Uri Unreachable = new("http://127.0.0.1:1/mcp");

    [Fact]
    public void A_missing_server_uri_fails_before_the_first_document()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => new MarkItDownDocumentReader(new MarkItDownOptions()));

        Assert.Contains("ServerUri", exception.Message, StringComparison.Ordinal);
        Assert.Contains("markitdown-mcp", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("file:///tmp/not-http")]
    [InlineData("mcp://localhost:3001")]
    public void The_server_uri_must_be_absolute_http(string uri)
    {
        var options = new MarkItDownOptions { ServerUri = new Uri(uri) };

        var exception = Assert.Throws<InvalidOperationException>(() => new MarkItDownDocumentReader(options));

        Assert.Contains("http", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_timeout_must_be_positive()
    {
        var options = new MarkItDownOptions { ServerUri = Unreachable, Timeout = TimeSpan.Zero };

        Assert.Throws<InvalidOperationException>(() => new MarkItDownDocumentReader(options));
    }

    [Fact]
    public void The_reader_remembers_the_endpoint_it_converts_through()
    {
        var reader = new MarkItDownDocumentReader(new MarkItDownOptions { ServerUri = Unreachable });

        Assert.Equal(Unreachable, reader.ServerUri);
    }

    [Fact]
    public async Task An_unreachable_server_fails_with_the_endpoint_named()
    {
        var reader = new MarkItDownDocumentReader(new MarkItDownOptions
        {
            ServerUri = Unreachable,
            Timeout = TimeSpan.FromSeconds(10),
        });

        var file = TempFile("notes.docx");
        await File.WriteAllTextAsync(file.FullName, "placeholder");

        var exception = await Assert.ThrowsAsync<MarkItDownException>(
            () => reader.ReadAsync(file, "doc-1"));

        Assert.Equal(Unreachable, exception.ServerUri);
        Assert.Contains("doc-1", exception.Message, StringComparison.Ordinal);
        Assert.NotNull(exception.InnerException);
    }

    [Fact]
    public void AddMarkItDownReader_registers_the_concrete_reader()
    {
        using var provider = Build(sp => sp.AddMarkItDownReader(o => o.ServerUri = Unreachable));

        var reader = provider.GetRequiredService<MarkItDownDocumentReader>();

        Assert.Equal(Unreachable, reader.ServerUri);
    }

    [Fact]
    public void Adding_a_router_makes_the_router_the_reader_role()
    {
        // Both packages want IngestionDocumentReader; only one of them can have it, and it has to
        // be decided by design (the router) rather than by registration order (TryAdd).
        using var provider = Build(sp =>
        {
            sp.AddMarkItDownReader(o => o.ServerUri = Unreachable);
            sp.AddDocumentRouter((routes, services) => routes
                .Map(".docx", "markitdown", services.GetRequiredService<MarkItDownDocumentReader>()));
        });

        Assert.IsType<DocumentReaderRouter>(provider.GetRequiredService<IngestionDocumentReader>());
    }

    [Fact]
    public async Task A_live_server_converts_a_markdown_source()
    {
        // Opt in with MARKITDOWN_MCP=http://localhost:3001/mcp after `uvx markitdown-mcp --http --port 3001`.
        if (Environment.GetEnvironmentVariable("MARKITDOWN_MCP") is not { Length: > 0 } endpoint)
        {
            return;
        }

        var reader = new MarkItDownDocumentReader(new MarkItDownOptions { ServerUri = new Uri(endpoint) });
        var file = TempFile("sample.md");
        await File.WriteAllTextAsync(file.FullName, "# Title\n\nA paragraph about 含水率.\n");

        IngestionDocument document = await reader.ReadAsync(file, "sample");

        Assert.Equal("sample", document.Identifier);
        Assert.NotEmpty(document.Sections);
    }

    private static ServiceProvider Build(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        configure(services);
        return services.BuildServiceProvider();
    }

    private static FileInfo TempFile(string name) => new(Path.Combine(Path.GetTempPath(), name));
}