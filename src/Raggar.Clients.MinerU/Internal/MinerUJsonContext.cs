using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Raggar.Clients.MinerU.Models;

namespace Raggar.Clients.MinerU.Internal;

/// <summary>
/// Source-generated metadata for every type the client serializes or deserializes.
/// </summary>
/// <remarks>
/// The client used to share one reflection-based <see cref="JsonSerializerOptions"/> instance,
/// which is fine until the app is trimmed or published with Native AOT: the metadata is gone and
/// every response type fails at runtime. Registering the types here keeps that requirement in one
/// place — a forgotten type surfaces as a clear exception from
/// <see cref="MinerUJson.TypeInfo{T}"/> instead of a silent failure.
/// </remarks>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(UploadResponse))]
[JsonSerializable(typeof(HealthResponse))]
[JsonSerializable(typeof(ModelInfo))]
[JsonSerializable(typeof(ModelListResponse))]
[JsonSerializable(typeof(TierListResponse))]
[JsonSerializable(typeof(FileObjectModel))]
[JsonSerializable(typeof(FileListResponse))]
[JsonSerializable(typeof(FileDeletionResponse))]
[JsonSerializable(typeof(JobAsyncResponse))]
[JsonSerializable(typeof(JobListResponse))]
[JsonSerializable(typeof(JobCancelResponse))]
[JsonSerializable(typeof(TaskStatusResponse))]
[JsonSerializable(typeof(TaskResultResponse))]
[JsonSerializable(typeof(UsageResponse))]
[JsonSerializable(typeof(ErrorResponse))]
[JsonSerializable(typeof(CreateUploadRequest))]
[JsonSerializable(typeof(CompleteUploadRequest))]
[JsonSerializable(typeof(JobBody))]

// The polymorphic source hierarchy needs its derived types registered explicitly: an attribute
// list is not enough for the generator to emit metadata for them.
[JsonSerializable(typeof(ParseSource))]
[JsonSerializable(typeof(FileIdSource))]
[JsonSerializable(typeof(UrlSource))]
[JsonSerializable(typeof(InlineSource))]
[JsonSerializable(typeof(LocalSource))]
internal sealed partial class MinerUJsonContext : JsonSerializerContext;

/// <summary>
/// Enum converter whose wire form is the snake_case member name (<c>MiddleJson</c> →
/// <c>middle_json</c>).
/// </summary>
/// <remarks>
/// <see cref="JsonStringEnumConverter"/> would serialize member names verbatim and is not
/// AOT-friendly; <c>JsonSourceGenerationOptions.UseStringEnumConverter</c> has the same naming
/// problem. This one only calls <c>Enum.GetValues</c> and <c>ToString</c>, both of which survive
/// trimming.
/// </remarks>
internal sealed class SnakeCaseEnumConverter<TEnum> : JsonConverter<TEnum>
    where TEnum : struct, Enum
{
    /// <inheritdoc />
    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string? text = reader.GetString();
        if (string.IsNullOrEmpty(text))
        {
            return default;
        }

        foreach (TEnum candidate in Enum.GetValues<TEnum>())
        {
            if (string.Equals(ToWire(candidate), text, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        throw new JsonException($"'{text}' is not a valid {typeof(TEnum).Name}.");
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options) =>
        writer.WriteStringValue(ToWire(value));

    private static string ToWire(TEnum value) =>
        JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());
}