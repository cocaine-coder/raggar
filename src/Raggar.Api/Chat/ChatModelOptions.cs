namespace Raggar.Api.Chat;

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

    public int MaxOutputTokens { get; set; } = 1024;

    public float Temperature { get; set; } = 0.2f;

    /// <summary>Characters of retrieved context allowed into one prompt.</summary>
    public int MaxContextCharacters { get; set; } = 6000;

    /// <summary>
    /// Conversation budget, in tokens, before the harness compacts. Defaults to 30000.
    /// </summary>
    /// <remarks>
    /// Well below the model's 262k window on purpose: a conversation that needs that much is
    /// usually one that should have been summarized long ago, and every extra token is paid for on
    /// every turn.
    /// </remarks>
    public int MaxContextTokens { get; set; } = 30_000;

    /// <summary>
    /// Hits whose best rerank score is below this are treated as "not in the corpus", and the model
    /// is not called at all.
    /// </summary>
    /// <remarks>
    /// Measured, not guessed. On the mock corpus (logits), the best hit per query was:
    /// phrasing that matches the text exactly 2.1–4.4; a correct question asked in other words -0.7;
    /// a topic absent from the corpus -6.4 to -9.9. The gap between "-1 but really there" and
    /// "gone" is wide, so the floor sits below zero: refusing an awkwardly phrased question costs
    /// more trust than one wrong answer, and the model still sees "no answer in the materials" as
    /// an option.
    /// </remarks>
    public double MinRerankScore { get; set; } = -2;

    /// <summary>
    /// Rewrite a follow-up into a standalone question before retrieving.
    /// </summary>
    /// <remarks>
    /// Retrieval sees one string. A follow-up like "具体步骤呢？" matches nothing on its own, so
    /// without this every conversation dies on its second turn. The cost is one small model call
    /// per follow-up; the alternative — concatenating history into the query — makes the vector
    /// search muddier rather than clearer.
    /// </remarks>
    public bool RewriteFollowUps { get; set; } = true;

    /// <summary>
    /// Output budget for the rewrite call.
    /// </summary>
    /// <remarks>
    /// Measured, not guessed: with 96 tokens this deployment's model spent the entire budget on
    /// reasoning and returned an empty answer (finish reason "length", text length 0), so every
    /// follow-up silently searched its own bare wording. Reasoning models need room to think before
    /// they say anything.
    /// </remarks>
    public int RewriteMaxTokens { get; set; } = 512;

    /// <summary>Instruction prepended to every conversation.</summary>
    public string SystemPrompt { get; set; } =
        "你是文档问答助手。只根据提供的资料回答，不要使用资料以外的知识。"
        + "每个论断后用 [编号] 标注来源，例如 [2]。资料无法回答时直接说\"资料中没有相关信息\"。";

    /// <summary>The sentence returned instead of calling the model when nothing relevant was found.</summary>
    public string NoAnswerText { get; set; } = "资料中没有找到与该问题相关的内容。";
}