# Raggar.DataIngestion.Chunking

Structure-preserving chunker for `Microsoft.Extensions.DataIngestion`. Turns an
`IngestionDocument` into `ChunkDraft`s that keep their **page number**, **heading breadcrumb**
and **kind** — the three things the built-in DataIngestion chunkers drop, and a citing platform
cannot recover afterwards.

## Behaviour

- **Structure first, budget second.** Elements are packed up to `MaxTokens` within their section;
  a chunk never straddles two headings.
- **Tables are atomic.** A table is emitted whole and alone, even over budget — half a table is
  not half as useful, it is unusable.
- **Forced splits overlap; sections do not.** `OverlapTokens` is repeated only when a split was
  forced, not between independent sections (overlapping everything pays ~12% more embedding for
  nothing).
- **Running headers are dropped.** A short line appearing on `RepeatedLineMinPages` distinct pages
  is treated as a header/footer, which MinerU reports as ordinary paragraphs often enough that a
  type filter does not catch them.
- **No oversized chunk is ever emitted.** A single line over budget is broken at the `Separators`
  hierarchy (CJK and Latin sentence/clause boundaries, strongest first), with a proportional
  character cut as the last resort.
- **Images are skipped.** Their captions arrive as separate paragraphs.

## Usage

```csharp
var chunker = new DocumentChunker(new DocumentChunkerOptions
{
    MaxTokens = 512,          // half of a 1024-token embedding context, room for the query
    OverlapTokens = 64,       // forced splits only
    CountTokens = TokenEstimator.Count,   // replace with a real tokenizer when available
});

IReadOnlyList<ChunkDraft> drafts = chunker.Chunk(document);
```

`ChunkDraft` carries `Position`, `Kind`, `Text`, `Context` (heading breadcrumb), `Page`,
`TokenCount`. It deliberately carries **no search-index terms**: how text is analysed for a
keyword index is the storage layer's decision, not the chunker's. Compose whatever your index
needs from `Context` and `Text`.

## Token counting

`TokenEstimator` is a heuristic: CJK ≈ one token per character, everything else ≈ one per four
characters. Chunk boundaries only need to be approximately right, and a real tokenizer would make
chunking depend on a model. Swap it through `CountTokens` without touching the chunker.

## Deferred: parent-child chunking

Small children for precise retrieval, large parents for answer context (WeKnora's
`EnableParentChild`) is a designed but **not implemented** extension. It changes storage and
retrieval semantics platform-wide — parents stored unembedded, children linked by id, retrieval
expanding hits to parents, citations pointing at the child's page — so it belongs in a later
version rather than as an unused option here.

## Target frameworks

`net11.0` and `net10.0`. AOT-compatible. Depends only on
`Microsoft.Extensions.DataIngestion.Abstractions` (preview, pinned).
