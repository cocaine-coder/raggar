namespace Raggar.DataIngestion.Chunking;

/// <summary>What a chunk came from, so retrieval can filter and a UI can render it.</summary>
/// <remarks>
/// The names are the storage contract: platforms persist this enum as its name, so renaming a
/// member is a data migration, not a refactor.
/// </remarks>
public enum ChunkKind
{
    Text,
    Table,
    Code,
    Image,
}