using Microsoft.Extensions.DataIngestion;
using NSubstitute;
using Raggar.Clients.MinerU;
using Raggar.Clients.MinerU.Models;

namespace Raggar.DataIngestion.MinerU.Tests;

public class MinerUReaderTests
{
    [Fact]
    public async Task Parses_the_document_through_the_client_and_maps_the_archive()
    {
        IMinerUClient client = Substitute.For<IMinerUClient>();
        ParseRequest? captured = null;

        client
            .FileParseAsync(Arg.Do<ParseRequest>(request => captured = request), ResponseFormat.Zip, null, Arg.Any<CancellationToken>())
            .Returns(new MinerUParseResult { ZipContent = BuildArchive() });

        var reader = new MinerUReader(client, new MinerUReaderOptions { Tier = Tier.Advanced, PageRange = "1-2" });

        IngestionDocument document = await reader.ReadAsync(
            new MemoryStream([1, 2, 3, 4]), "report-2026", "application/pdf");

        // The document itself was submitted, with the settings the options asked for.
        Assert.NotNull(captured);
        JobFileEntry file = Assert.Single(captured!.Files!);
        Assert.Equal(Tier.Advanced, captured.Tier);
        Assert.Equal("1-2", file.PageRange);
        Assert.Equal([OutputFormat.Zip], captured.OutputFormats);

        InlineSource source = Assert.IsType<InlineSource>(file.Source);
        Assert.Equal("report-2026.pdf", source.Name);          // extension inferred from the media type
        Assert.Equal([1, 2, 3, 4], Convert.FromBase64String(source.Data));

        Assert.Equal("report-2026", document.Identifier);
        Assert.Equal("矿区含水率试验报告", Assert.Single(document.Sections).Elements[0].Text);
    }

    [Fact]
    public async Task Big_documents_go_through_multipart_because_inline_is_capped()
    {
        var client = NSubstitute.Substitute.For<IMinerUClient>();
        client
            .FileParseMultipartAsync(
                NSubstitute.Arg.Any<IReadOnlyList<ParseFileUpload>>(),
                NSubstitute.Arg.Any<ParseRequest>(),
                ResponseFormat.Zip,
                null,
                NSubstitute.Arg.Any<CancellationToken>())
            .Returns(new MinerUParseResult { ZipContent = BuildArchive() });

        var reader = new MinerUReader(client, new MinerUReaderOptions { MaxInlineBytes = 16 });

        await reader.ReadAsync(new MemoryStream(new byte[64]), "big.pdf", "application/pdf");

        await client.DidNotReceiveWithAnyArgs().FileParseAsync(default!, default, default, default);
        await client.Received(1).FileParseMultipartAsync(
            NSubstitute.Arg.Is<IReadOnlyList<ParseFileUpload>>(files => files.Count == 1 && files[0].FileName == "big.pdf"),
            NSubstitute.Arg.Any<ParseRequest>(),
            ResponseFormat.Zip,
            null,
            NSubstitute.Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_response_without_an_archive_says_so()
    {
        IMinerUClient client = Substitute.For<IMinerUClient>();
        client.FileParseAsync(Arg.Any<ParseRequest>(), Arg.Any<ResponseFormat>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(new MinerUParseResult { ZipContent = null });

        var reader = new MinerUReader(client);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => reader.ReadAsync(new MemoryStream([1]), "doc", "application/pdf"));

        Assert.Contains("zip", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Options_default_to_a_standard_parse()
    {
        var options = new MinerUReaderOptions();

        Assert.Equal(Tier.Standard, options.Tier);
        Assert.Equal(OcrMode.Auto, options.OcrMode);
        Assert.Null(options.PageRange);
    }

    private static byte[] BuildArchive()
    {
        string json = File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Golden", "v4", "structured_content.json"));

        using var buffer = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            using Stream entry = archive.CreateEntry("structured_content.json").Open();
            using var writer = new StreamWriter(entry, new System.Text.UTF8Encoding(false));
            writer.Write(json);
        }

        return buffer.ToArray();
    }
}