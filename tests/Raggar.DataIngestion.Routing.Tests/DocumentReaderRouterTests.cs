using Microsoft.Extensions.DataIngestion;

namespace Raggar.DataIngestion.Routing.Tests;

public class DocumentReaderRouterTests
{
    [Fact]
    public async Task Routes_pdf_to_mineru_and_docx_to_markitdown()
    {
        var mineru = new FakeReader("mineru");
        var markitdown = new FakeReader("markitdown");
        var router = Router(routes => routes
            .Map(".pdf", "mineru", mineru)
            .Map(".docx", "markitdown", markitdown));

        var pdf = await router.ReadWithRouteAsync(File("report.pdf"), "doc-1");
        var docx = await router.ReadWithRouteAsync(File("deck.docx"), "doc-2");

        Assert.Equal("mineru", pdf.ReaderName);
        Assert.Equal("markitdown", docx.ReaderName);
        Assert.Equal(1, mineru.Calls);
        Assert.Equal(1, markitdown.Calls);
    }

    [Theory]
    [InlineData("pdf")]
    [InlineData(".PDF")]
    [InlineData(".Pdf")]
    public async Task Extension_matching_ignores_case_and_a_missing_dot(string mapped)
    {
        var mineru = new FakeReader("mineru");
        var router = Router(routes => routes.Map(mapped, "mineru", mineru));

        var result = await router.ReadWithRouteAsync(File("report.PDF"), "doc");

        Assert.Equal("mineru", result.ReaderName);
    }

    [Fact]
    public async Task A_failing_reader_falls_through_to_the_next_one()
    {
        var mineru = new FakeReader("mineru", new HttpRequestException("MinerU is down"));
        var markitdown = new FakeReader("markitdown");
        var router = Router(routes => routes
            .Map(".pdf", "mineru", mineru)
            .Map(".pdf", "markitdown", markitdown));

        var result = await router.ReadWithRouteAsync(File("report.pdf"), "doc");

        Assert.Equal("markitdown", result.ReaderName);
        Assert.Equal(1, mineru.Calls);
        Assert.Equal(1, markitdown.Calls);
    }

    [Fact]
    public async Task Every_failure_is_reported_when_the_whole_chain_fails()
    {
        var router = Router(routes => routes
            .Map(".pdf", "mineru", new FakeReader("mineru", new InvalidOperationException("engine_error")))
            .Map(".pdf", "markitdown", new FakeReader("markitdown", new TimeoutException("slow"))));

        var exception = await Assert.ThrowsAsync<DocumentReadException>(
            () => router.ReadWithRouteAsync(File("report.pdf"), "doc"));

        Assert.Equal(2, exception.Failures.Count);
        Assert.Contains("mineru: engine_error", exception.Failures[0], StringComparison.Ordinal);
        Assert.Contains("markitdown: slow", exception.Failures[1], StringComparison.Ordinal);
        Assert.IsType<AggregateException>(exception.InnerException);
    }

    [Fact]
    public async Task An_unmapped_extension_fails_instead_of_being_guessed_at()
    {
        var router = Router(routes => routes.Map(".pdf", "mineru", new FakeReader("mineru")));

        var exception = await Assert.ThrowsAsync<UnsupportedDocumentException>(
            () => router.ReadWithRouteAsync(File("notes.wpd"), "doc"));

        Assert.Equal(".wpd", exception.Extension);
        Assert.Equal([".pdf"], exception.SupportedExtensions);
        Assert.Contains(".pdf", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Otherwise_covers_types_the_table_does_not_know()
    {
        var mineru = new FakeReader("mineru");
        var router = Router(routes => routes
            .Map(".pdf", "mineru", new FakeReader("mineru"))
            .Otherwise("mineru", mineru));

        var result = await router.ReadWithRouteAsync(File("scan.tiff"), "doc");

        Assert.Equal("mineru", result.ReaderName);
    }

    [Fact]
    public async Task A_stream_without_a_file_name_routes_by_media_type()
    {
        var markitdown = new FakeReader("markitdown");
        var router = Router(routes => routes
            .Map(".pdf", "mineru", new FakeReader("mineru"))
            .MapMediaType("application/vnd.openxmlformats-officedocument.presentationml.presentation", "markitdown", markitdown));

        using var stream = new MemoryStream([1, 2, 3]);
        var result = await router.ReadWithRouteAsync(
            stream,
            "upload-1",
            "application/vnd.openxmlformats-officedocument.presentationml.presentation");

        Assert.Equal("markitdown", result.ReaderName);
    }

    [Fact]
    public async Task Cancellation_is_not_mistaken_for_a_reader_failure()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var router = Router(routes => routes
            .Map(".pdf", "mineru", new FakeReader("mineru", new OperationCanceledException()))
            .Map(".pdf", "markitdown", new FakeReader("markitdown")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => router.ReadWithRouteAsync(File("report.pdf"), "doc", cancellationToken: cts.Token));
    }

    [Fact]
    public void Options_without_routes_are_rejected()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => new DocumentReaderRouter(new DocumentRouterOptions()));

        Assert.Contains("Map", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_interface_overload_returns_only_the_document()
    {
        var router = Router(routes => routes.Map(".pdf", "mineru", new FakeReader("mineru")));

        IngestionDocument document = await router.ReadAsync(File("report.pdf"), "doc");

        Assert.Equal("doc", document.Identifier);
    }

    [Fact]
    public async Task A_router_keeps_the_routes_it_was_built_with()
    {
        var options = new DocumentRouterOptions();
        options.Map(".pdf", "mineru", new FakeReader("mineru"));
        var router = new DocumentReaderRouter(options);

        // Adding a route afterwards must not change the live router.
        options.Map(".pdf", "markitdown", new FakeReader("markitdown", new InvalidOperationException("nope")));

        var result = await router.ReadWithRouteAsync(File("report.pdf"), "doc");

        Assert.Equal("mineru", result.ReaderName);
    }

    [Fact]
    public void Reads_named_routes_for_diagnostics()
    {
        var router = Router(routes => routes
            .Map(".docx", "markitdown", new FakeReader("markitdown"))
            .Map(".pdf", "mineru", new FakeReader("mineru")));

        Assert.Equal([".docx", ".pdf"], router.SupportedExtensions.Order(StringComparer.Ordinal));
    }

    private static DocumentReaderRouter Router(Action<DocumentRouterOptions> configure)
    {
        var options = new DocumentRouterOptions();
        configure(options);
        return new DocumentReaderRouter(options);
    }

    private static FileInfo File(string name) =>
        new(Path.Combine(Path.GetTempPath(), name));

    private sealed class FakeReader(string name, Exception? failure = null) : IngestionDocumentReader
    {
        public int Calls { get; private set; }

        public override Task<IngestionDocument> ReadAsync(
            FileInfo source,
            string identifier,
            string? mediaType = null,
            CancellationToken cancellationToken = default)
            => Read(identifier);

        public override Task<IngestionDocument> ReadAsync(
            Stream source,
            string identifier,
            string mediaType,
            CancellationToken cancellationToken = default)
            => Read(identifier);

        private Task<IngestionDocument> Read(string identifier)
        {
            Calls++;
            return failure is null
                ? Task.FromResult(new IngestionDocument(identifier))
                : Task.FromException<IngestionDocument>(failure);
        }

        public override string ToString() => name;
    }
}