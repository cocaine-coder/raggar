using Microsoft.Extensions.DataIngestion;

namespace Raggar.DataIngestion.Routing;

/// <summary>A document plus the name of the reader that produced it.</summary>
/// <remarks>
/// The router cannot stamp this onto <see cref="IngestionDocument"/> (the format-agnostic
/// container has no metadata bag), and the platform needs it: when a chunk later reads badly,
/// the first question is which parser produced it.
/// </remarks>
public sealed record DocumentReadResult(IngestionDocument Document, string ReaderName);

/// <summary>No reader is mapped for this file, and no fallback was configured.</summary>
public sealed class UnsupportedDocumentException : Exception
{
    /// <summary>Creates the exception.</summary>
    public UnsupportedDocumentException(
        string message,
        string? extension,
        string? mediaType,
        IReadOnlyList<string> supportedExtensions)
        : base(message)
    {
        Extension = extension;
        MediaType = mediaType;
        SupportedExtensions = supportedExtensions;
    }

    /// <summary>The file extension that was looked up, including the dot, or an empty string.</summary>
    public string? Extension { get; }

    /// <summary>The media type that was looked up, if any.</summary>
    public string? MediaType { get; }

    /// <summary>Extensions the router does know, so the error can say what would have worked.</summary>
    public IReadOnlyList<string> SupportedExtensions { get; }
}

/// <summary>Every reader mapped for this file was tried and all of them failed.</summary>
public sealed class DocumentReadException : Exception
{
    /// <summary>Creates the exception.</summary>
    public DocumentReadException(string message, IReadOnlyList<string> failures, Exception innerException)
        : base(message, innerException) => Failures = failures;

    /// <summary>One <c>readerName: message</c> entry per attempt, in the order tried.</summary>
    public IReadOnlyList<string> Failures { get; }
}