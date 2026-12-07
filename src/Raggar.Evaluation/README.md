# Raggar.Evaluation

Retrieval evaluation: **recall@k, MRR, nDCG@k**, a JSON corpus format, and a
`RetrievalPipeline` evaluator runner.

- Load labelled cases (query → relevant chunk keys / page ranges) from JSON.
- Score any `IRetrievalSource` / pipeline against the corpus; compare backends or
  chunking settings with the same yardstick.
- Page-range annotation supported when chunk ids are not stable across re-ingest.

Backend-agnostic (works over whatever `IRetrievalSource` you plug in).
AOT-compatible, `net11.0` + `net10.0`.
