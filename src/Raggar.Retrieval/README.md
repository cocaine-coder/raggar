# Raggar.Retrieval

Backend-agnostic retrieval orchestration: **reciprocal-rank fusion**, a multi-source
pipeline, and context assembly with stable citation numbering. Zero external deps.

- `IRetrievalSource` — the port: `Name` + `RetrieveAsync(query, topK)`. Implement it
  over any vector index, keyword index, SQL `LIKE`, or API; the library picks no store.
- `RetrievalPipeline` — runs sources in parallel, fuses by RRF, optionally reranks,
  reports diagnostics (per-source errors, multi-source agreement).
- `ContextAssembler` — turns hits into a numbered context; numbers stay stable for citations.

```csharp
var pipeline = new RetrievalPipeline(sources: [vectorSource, keywordSource], reranker: reranker);
RetrievalResult result = await pipeline.RetrieveAsync(query, topK: 50, limit: 5);
```

AOT-compatible, `net11.0` + `net10.0`.
