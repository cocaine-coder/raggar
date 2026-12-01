using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Raggar.Clients.MinerU.Internal;

/// <summary>The wire conventions shared by every request and response.</summary>
internal static class MinerUJson
{
    /// <summary>Converts an enum value to the wire representation used by the API.</summary>
    /// <typeparam name="TEnum">The enum type.</typeparam>
    /// <param name="value">The enum value.</param>
    /// <returns>The wire representation of the value.</returns>
    public static string ToWireValue<TEnum>(TEnum value)
        where TEnum : struct, Enum
        => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString())!;

    /// <summary>Gets the source-generated metadata for <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The type being serialized or deserialized.</typeparam>
    /// <returns>Metadata usable by <see cref="JsonSerializer"/>.</returns>
    /// <exception cref="InvalidOperationException">The type is not registered in
    /// <see cref="MinerUJsonContext"/>.</exception>
    public static JsonTypeInfo<T> TypeInfo<T>() =>
        MinerUJsonContext.Default.GetTypeInfo(typeof(T)) as JsonTypeInfo<T>
        ?? throw new InvalidOperationException(
            $"{typeof(T).Name} has no source-generated JsonTypeInfo. Add "
            + $"[JsonSerializable(typeof({typeof(T).Name}))] to MinerUJsonContext.");
}
