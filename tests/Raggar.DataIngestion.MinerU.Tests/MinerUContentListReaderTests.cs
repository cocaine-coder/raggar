using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.DataIngestion;

namespace Raggar.DataIngestion.MinerU.Tests;

public class MinerUContentListReaderTests
{
    [Fact]
    public async Task Maps_headings_paragraphs_lists_tables_images_and_pages()
    {
        IngestionDocument document = await ReadFixtureAsync();

        Assert.Equal("doc-1", document.Identifier);
        Assert.Equal(2, document.Sections.Count);

        IngestionDocumentSection title = document.Sections[0];
        Assert.Equal("矿区含水率研究", title.Text);

        IngestionDocumentHeader header = Assert.IsType<IngestionDocumentHeader>(title.Elements[0]);
        Assert.Equal(1, header.Level);
        Assert.Equal(1, header.PageNumber);

        IngestionDocumentParagraph intro = Assert.IsType<IngestionDocumentParagraph>(title.Elements[1]);
        Assert.Equal("本文分析了三个矿区的含水率。", intro.Text);
        Assert.Equal(1, intro.PageNumber);

        // bbox is kept so a citation can point at a rectangle, not just at a page.
        var bbox = Assert.IsType<double[]>(intro.Metadata["bbox"]);
        Assert.Equal(new double[] { 0, 25, 100, 60 }, bbox);
        Assert.Equal("text", intro.Metadata["mineru_type"]);

        IngestionDocumentSection methods = document.Sections[1];
        Assert.Equal("数据与方法", methods.Text);
        Assert.Equal(2, Assert.IsType<IngestionDocumentHeader>(methods.Elements[0]).Level);

        IngestionDocumentParagraph list = Assert.IsType<IngestionDocumentParagraph>(methods.Elements[1]);
        Assert.Equal("- 采样 30 组\n- 烘干法测定", list.Text);

        IngestionDocumentTable table = Assert.IsType<IngestionDocumentTable>(methods.Elements[2]);
        Assert.Equal(3, table.Cells.GetLength(0));
        Assert.Equal(2, table.Cells.GetLength(1));
        Assert.Equal("矿区", table.Cells[0, 0]?.Text);
        Assert.Equal("A&B", table.Cells[1, 0]?.Text);   // HTML entities are decoded
        Assert.Equal("12%", table.Cells[1, 1]?.Text);
        Assert.Equal(3, table.PageNumber);

        // The caption is part of what the table means, and the grid is rendered as markdown so a
        // text chunker still gets something readable.
        Assert.Contains("表 1 各矿区含水率", table.Text);
        Assert.Contains("| 矿区 | 含水率 |", table.Text);
        Assert.Contains("| A&B | 12% |", table.Text);

        IngestionDocumentImage image = Assert.IsType<IngestionDocumentImage>(methods.Elements[3]);
        Assert.Equal("图 1 采样位置", image.AlternativeText);
        Assert.Equal("image/jpeg", image.MediaType);
        Assert.NotNull(image.Content);
        Assert.True(image.Content!.Value.Length > 0);

        IngestionDocumentParagraph equation = Assert.IsType<IngestionDocumentParagraph>(methods.Elements[4]);
        Assert.Equal("$$w = m_w / m_s$$", equation.Text);
    }

    [Fact]
    public async Task Ragged_table_rows_are_padded_instead_of_rejected()
    {
        IngestionDocument document = await ReadFixtureAsync();

        IngestionDocumentTable ragged = document.Sections[1].Elements.OfType<IngestionDocumentTable>().Last();

        Assert.Equal(2, ragged.Cells.GetLength(0));
        Assert.Equal(3, ragged.Cells.GetLength(1));       // widened to the longest row
        Assert.Equal("只有一行", ragged.Cells[0, 0]?.Text);
        Assert.Null(ragged.Cells[0, 2]);                  // padding is a null cell, not an empty paragraph
    }

    [Fact]
    public async Task Unknown_block_types_fall_back_to_their_text()
    {
        IngestionDocument document = await ReadFixtureAsync();

        IngestionDocumentParagraph unknown = Assert.IsType<IngestionDocumentParagraph>(
            document.Sections[1].Elements.Last());

        Assert.Equal("未来的新块类型", unknown.Text);
        Assert.Equal("unknown_thing", unknown.Metadata["mineru_type"]);
    }

    [Fact]
    public async Task A_missing_image_file_keeps_the_caption_but_has_no_content()
    {
        const string json = """
            [
              { "type": "image", "img_path": "images/missing.png", "img_caption": ["图 9 未找到"], "page_idx": 0 }
            ]
            """;

        IngestionDocument document = await ReadJsonAsync(json);

        IngestionDocumentImage image = Assert.IsType<IngestionDocumentImage>(
            Assert.Single(document.Sections).Elements[0]);

        Assert.Equal("图 9 未找到", image.AlternativeText);
        Assert.Null(image.Content);
        Assert.Null(image.MediaType);
    }

    [Fact]
    public async Task An_empty_content_list_produces_an_empty_document()
    {
        IngestionDocument document = await ReadJsonAsync("[]");

        Assert.Empty(document.Sections);
        Assert.Empty(document.EnumerateContent());
    }

    [Fact]
    public async Task Content_before_the_first_heading_gets_its_own_section()
    {
        const string json = """
            [
              { "type": "text", "text": "封面上的摘要" },
              { "type": "text", "text": "引言", "text_level": 2 }
            ]
            """;

        IngestionDocument document = await ReadJsonAsync(json);

        Assert.Equal(2, document.Sections.Count);
        Assert.True(string.IsNullOrEmpty(document.Sections[0].Text));   // untitled leading section
        Assert.Equal("封面上的摘要", document.Sections[0].Elements[0].Text);
    }

    [Fact]
    public async Task Reading_a_file_uses_its_full_path_as_the_identifier()
    {
        FileInfo file = Fixture("content_list.json");

        IngestionDocument document = await new MinerUContentListReader().ReadAsync(file);

        // The base class does this on purpose: a full path is more unique than a file name, and
        // VectorStoreWriter keys incremental replacement on the identifier.
        Assert.Equal(file.FullName, document.Identifier);
    }

    [Fact]
    public async Task Reads_the_zip_the_MinerU_api_returns()
    {
        using MemoryStream zip = BuildZip(
            ("report/auto/report_content_list.json", """
                [
                  { "type": "text", "text": "矿区含水率研究", "text_level": 1, "page_idx": 0 },
                  { "type": "text", "text": "正文一段。", "page_idx": 0 },
                  {
                    "type": "image",
                    "img_path": "images/figure.jpg",
                    "img_caption": ["图 1 采样位置"],
                    "page_idx": 1
                  }
                ]
                """),
            ("report/auto/images/figure.jpg", "zip-image-bytes"));

        IngestionDocument document = await new MinerUContentListReader()
            .ReadAsync(zip, "report", "application/zip");

        Assert.Equal("report", document.Identifier);

        // One heading, one section: heading, paragraph, image all belong to it.
        IngestionDocumentSection section = Assert.Single(document.Sections);
        Assert.Equal("矿区含水率研究", section.Text);
        Assert.Equal(3, section.Elements.Count);

        IngestionDocumentImage image = Assert.IsType<IngestionDocumentImage>(section.Elements[2]);
        Assert.Equal("图 1 采样位置", image.AlternativeText);
        Assert.Equal("image/jpeg", image.MediaType);
        Assert.Equal("zip-image-bytes", Encoding.UTF8.GetString(image.Content!.Value.Span));
        Assert.Equal(2, image.PageNumber);
    }

    [Fact]
    public async Task Zip_is_detected_from_its_magic_bytes_when_the_media_type_says_nothing()
    {
        using MemoryStream zip = BuildZip(
            ("doc/auto/doc_content_list.json", """[{ "type": "text", "text": "只有一段" }]"""));

        IngestionDocument document = await new MinerUContentListReader()
            .ReadAsync(zip, "doc", "application/octet-stream");

        Assert.Equal("只有一段", Assert.Single(document.Sections).Elements[0].Text);
    }

    [Fact]
    public async Task Several_content_lists_require_a_matching_identifier()
    {
        using MemoryStream ambiguous = BuildZip(
            ("a/report_content_list.json", """[{ "type": "text", "text": "A" }]"""),
            ("b/minutes_content_list.json", """[{ "type": "text", "text": "B" }]"""));

        var reader = new MinerUContentListReader();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => reader.ReadAsync(ambiguous, "unknown", "application/zip"));

        ambiguous.Position = 0;
        IngestionDocument document = await reader.ReadAsync(ambiguous, "minutes", "application/zip");
        Assert.Equal("B", Assert.Single(document.Sections).Elements[0].Text);
    }

    [Fact]
    public async Task An_archive_without_a_content_list_is_rejected_clearly()
    {
        using MemoryStream zip = BuildZip(("a/readme.md", "# not mineru output"));

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new MinerUContentListReader().ReadAsync(zip, "doc", "application/zip"));

        Assert.Contains("_content_list.json", exception.Message);
    }

    // ---- MinerU 4 (structured_content / middle_json) ------------------------------------

    [Fact]
    public async Task Reads_MinerU4_structured_content_with_a_markdown_table()
    {
        IngestionDocument document = await new MinerUContentListReader()
            .ReadAsync(Fixture(Path.Combine("v4", "structured_content.json")), "mineru4", "application/json");

        IngestionDocumentSection section = Assert.Single(document.Sections);
        Assert.Equal(5, section.Elements.Count);

        Assert.Equal("矿区含水率试验报告", section.Elements[0].Text);
        Assert.Equal(1, section.Elements[0].PageNumber);

        IngestionDocumentTable table = Assert.IsType<IngestionDocumentTable>(section.Elements[3]);
        Assert.Equal(4, table.Cells.GetLength(0));
        Assert.Equal(3, table.Cells.GetLength(1));
        Assert.Equal("矿区", table.Cells[0, 0]?.Text);
        Assert.Equal("A 矿区", table.Cells[1, 0]?.Text);
        Assert.Equal("12.4%", table.Cells[1, 1]?.Text);
        Assert.Contains("| C 矿区 | 15.8% | 8 |", table.Text);
    }

    [Fact]
    public async Task Reads_MinerU4_middle_json_whose_table_is_HTML()
    {
        IngestionDocument document = await new MinerUContentListReader()
            .ReadAsync(Fixture(Path.Combine("v4", "middle_json.json")), "mineru4", "application/json");

        IngestionDocumentSection section = Assert.Single(document.Sections);
        IngestionDocumentTable table = Assert.IsType<IngestionDocumentTable>(section.Elements[3]);

        Assert.Equal(4, table.Cells.GetLength(0));
        Assert.Equal(3, table.Cells.GetLength(1));
        Assert.Equal("平均含水率", table.Cells[0, 1]?.Text);
        Assert.Equal("B 矿区", table.Cells[2, 0]?.Text);

        // The inline content array is flattened into the block's text.
        Assert.Equal("C 矿区含水率最高，后续应重点排查其排水系统。", section.Elements[4].Text);
    }

    [Fact]
    public async Task A_MinerU4_zip_with_root_level_entries_is_accepted()
    {
        // What the 4.0.x server actually returns: no per-document directory.
        using MemoryStream zip = BuildZip(
            ("structured_content.json", File.ReadAllText(Fixture(Path.Combine("v4", "structured_content.json")).FullName)),
            ("middle_json.json", File.ReadAllText(Fixture(Path.Combine("v4", "middle_json.json")).FullName)),
            ("markdown.md", "# ignored"),
            ("model_output.json", "{}"));

        IngestionDocument document = await new MinerUContentListReader()
            .ReadAsync(zip, "demo", "application/zip");

        Assert.Equal("矿区含水率试验报告", Assert.Single(document.Sections).Elements[0].Text);
    }

    [Fact]
    public async Task A_MinerU4_zip_prefers_structured_content_over_middle_json()
    {
        using MemoryStream zip = BuildZip(
            ("demo/structured_content.json", File.ReadAllText(Fixture(Path.Combine("v4", "structured_content.json")).FullName)),
            ("demo/middle_json.json", File.ReadAllText(Fixture(Path.Combine("v4", "middle_json.json")).FullName)));

        IngestionDocument document = await new MinerUContentListReader()
            .ReadAsync(zip, "demo", "application/zip");

        // structured_content wins over middle_json, so the document is the MinerU 4 shape.
        Assert.Equal("矿区含水率试验报告", Assert.Single(document.Sections).Elements[0].Text);
    }

    // ---- MinerU 4, basic tier: real block types from a real PDF --------------------------

    [Fact]
    public async Task Maps_doc_title_and_paragraph_title_to_headers()
    {
        IngestionDocument document = await ReadBasicTierFixtureAsync();

        // 1 doc_title + 8 paragraph_title, each opening a section.
        Assert.Equal(9, document.Sections.Count);
        Assert.Equal("AHL-GEC-IDE 的使用方法", document.Sections[0].Text);

        IngestionDocumentHeader title = Assert.IsType<IngestionDocumentHeader>(document.Sections[0].Elements[0]);
        Assert.Equal(1, title.Level);

        Assert.Equal("一 下载", document.Sections[1].Text);
        IngestionDocumentHeader section =
            Assert.IsType<IngestionDocumentHeader>(document.Sections[1].Elements[0]);
        Assert.Equal(2, section.Level);
    }

    [Fact]
    public async Task Running_page_headers_are_dropped_by_default()
    {
        IngestionDocument document = await ReadBasicTierFixtureAsync();

        Assert.DoesNotContain(
            document.EnumerateContent(),
            element => IsMinerUType(element, "header"));
    }

    [Fact]
    public async Task Running_page_headers_can_be_kept()
    {
        IngestionDocument document = await new MinerUContentListReader(
                Path.Combine(AppContext.BaseDirectory, "Golden"),
                keepPageHeadersAndFooters: true)
            .ReadAsync(Fixture(Path.Combine("v4", "structured_content_basic.json")), "doc", "application/json");

        // The fixture has 21 header blocks; MinerU misclassifies 3 more running headers as text,
        // which no type-based filter can catch.
        Assert.Equal(21, document.EnumerateContent().Count(element => IsMinerUType(element, "header")));
    }

    private static bool IsMinerUType(IngestionDocumentElement element, string type) =>
        element.Metadata.TryGetValue("mineru_type", out object? value)
        && string.Equals(value as string, type, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public async Task Reads_object_shaped_captions_and_the_image_source_field()
    {
        IngestionDocument document = await ReadBasicTierFixtureAsync();

        IngestionDocumentImage image = document
            .EnumerateContent()
            .OfType<IngestionDocumentImage>()
            .First();

        // captions come as [{bbox, content}], not strings.
        Assert.Equal("图 1 AHL-GEC-IDE 下载", image.AlternativeText);

        IngestionDocumentTable table = document.EnumerateContent().OfType<IngestionDocumentTable>().First();
        Assert.Contains("图 8 导入工程", table.Text, StringComparison.Ordinal);
        Assert.True(table.Cells.GetLength(0) >= 3);
    }

    private static async Task<IngestionDocument> ReadBasicTierFixtureAsync() =>
        await new MinerUContentListReader(Path.Combine(AppContext.BaseDirectory, "Golden"))
            .ReadAsync(Fixture(Path.Combine("v4", "structured_content_basic.json")), "doc", "application/json");

    // ---- helpers -----------------------------------------------------------------------

    private static async Task<IngestionDocument> ReadFixtureAsync() =>
        await new MinerUContentListReader().ReadAsync(Fixture("content_list.json"), "doc-1", "application/json");

    private static async Task<IngestionDocument> ReadJsonAsync(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return await new MinerUContentListReader(Path.Combine(AppContext.BaseDirectory, "Golden"))
            .ReadAsync(stream, "doc-1", "application/json");
    }

    private static FileInfo Fixture(string relative) =>
        new(Path.Combine(AppContext.BaseDirectory, "Golden", relative));

    private static MemoryStream BuildZip(params (string Name, string Content)[] entries)
    {
        var buffer = new MemoryStream();

        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, string content) in entries)
            {
                using Stream entry = archive.CreateEntry(name).Open();

                // No BOM: the bytes are compared back as-is.
                using var writer = new StreamWriter(entry, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                writer.Write(content);
            }
        }

        buffer.Position = 0;
        return buffer;
    }
}