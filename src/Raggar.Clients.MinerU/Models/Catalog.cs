using System.Text.Json.Serialization;

namespace Raggar.Clients.MinerU.Models;

/// <summary>
/// Describes a parsing model.
/// </summary>
public sealed class ModelInfo
{
    /// <summary>
    /// Gets the model identifier.
    /// </summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Gets the object type, always <c>model</c>.
    /// </summary>
    [JsonPropertyName("object")]
    public string Object { get; set; } = string.Empty;

    /// <summary>
    /// Gets the creation timestamp.
    /// </summary>
    [JsonPropertyName("created")]
    public long Created { get; set; }

    /// <summary>
    /// Gets the owner of the model.
    /// </summary>
    [JsonPropertyName("owned_by")]
    public string OwnedBy { get; set; } = string.Empty;

    /// <summary>
    /// Gets the model description.
    /// </summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }
}

/// <summary>
/// A list of parsing models.
/// </summary>
public sealed class ModelListResponse
{
    /// <summary>
    /// Gets the object type, always <c>list</c>.
    /// </summary>
    [JsonPropertyName("object")]
    public string Object { get; set; } = string.Empty;

    /// <summary>
    /// Gets the models.
    /// </summary>
    [JsonPropertyName("data")]
    public List<ModelInfo> Data { get; set; } = [];
}

/// <summary>
/// Describes a parser tier.
/// </summary>
public sealed class TierInfo
{
    /// <summary>
    /// Gets the tier identifier.
    /// </summary>
    [JsonPropertyName("id")]
    public Tier Id { get; set; }

    /// <summary>
    /// Gets the tier description.
    /// </summary>
    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Gets the model currently backing the tier.
    /// </summary>
    [JsonPropertyName("current_model")]
    public string? CurrentModel { get; set; }
}

/// <summary>
/// A list of parser tiers.
/// </summary>
public sealed class TierListResponse
{
    /// <summary>
    /// Gets the object type, always <c>list</c>.
    /// </summary>
    [JsonPropertyName("object")]
    public string Object { get; set; } = string.Empty;

    /// <summary>
    /// Gets the tiers.
    /// </summary>
    [JsonPropertyName("data")]
    public List<TierInfo> Data { get; set; } = [];
}
