namespace Raggar.Chat;

/// <summary>Where the answering model lives, and how it is asked.</summary>
/// <remarks>
/// Deliberately a separate section from <c>Models:Embedding</c>: in this deployment they are
/// different ports on the same host, and each needs its own client. Sharing one would send chat
/// requests to the embedding server, which answers with a 500 that names an unrelated cause.
/// </remarks>
public sealed class ChatModelOptions
{
    public const string SectionName = "Models:Chat";

    public string BaseUrl { get; set; } = "http://localhost:8080/v1";

    public string Model { get; set; } = "tutu";

    public string? ApiKey { get; set; }

    /// <summary>
    /// Output budget per model call.
    /// </summary>
    /// <remarks>
    /// This model is a reasoning model: its thinking is billed to the same budget as the answer, and
    /// when the budget runs out the reply is cut with finish_reason "length" and an empty body —
    /// observed at 96 and at 512 tokens. The budget is a cap, not a cost, so it is set generously.
    /// </remarks>
    public int MaxOutputTokens { get; set; } = 2048;

    public float Temperature { get; set; } = 0.2f;

    /// <summary>Characters of retrieved context allowed into one prompt.</summary>
    public int MaxContextCharacters { get; set; } = 6000;

    /// <summary>Instruction prepended to every conversation.</summary>
    public string SystemPrompt { get; set; } =
        "你是文档问答助手。回答与文档内容有关的问题前，先调用 search_documents 检索；"
        + "回答时用 [编号] 标注来源，例如 [2]。检索不到相关内容、对话里也没有依据时，"
        + "直接说\"资料中没有相关信息\"，不要编造。";

    /// <summary>The sentence returned instead of calling the model when nothing relevant was found.</summary>
    public string NoAnswerText { get; set; } = "资料中没有找到与该问题相关的内容。";
}