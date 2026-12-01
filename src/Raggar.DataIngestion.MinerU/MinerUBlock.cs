using System.Text.Json.Serialization;

namespace Raggar.DataIngestion.MinerU;

/// <summary>One block of MinerU's <c>_content_list.json</c>.</summary>
/// <remarks>
/// Fields are optional on purpose: MinerU adds block types and fields between releases, and a
/// reader that throws on an unknown key would break on every upgrade.
/// </remarks>
internal sealed class MinerUBlock
{
    public string? Type { get; set; }
    public string? Text { get; set; }
    public int? PageIdx { get; set; }
    public double[]? Bbox { get; set; }

    /// <summary>Heading depth; MinerU only emits it for <c>text</c> blocks it recognises as
    /// titles. 1 is the document title, 2+ are sections.</summary>
    public int? TextLevel { get; set; }

    public string? ImgPath { get; set; }
    public string[]? ImgCaption { get; set; }
    public string? TableBody { get; set; }
    public string[]? TableCaption { get; set; }
    public string[]? TableFootnote { get; set; }
    public string[]? ListItems { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(MinerUBlock[]))]
internal sealed partial class MinerUJsonContext : JsonSerializerContext;