# Raggar.Rerank.Abstractions

The rerank contract, with no HTTP and no backend: `IReranker`, `RerankCandidate`,
`RerankItem`, `RerankResponse`, `RerankDiagnostics`, `RerankOutcome`.

Implement `IReranker` to wrap any cross-encoder (or a fake, in tests); consume
`RerankResponse` to read the reordered items plus what the stage did (outcome,
counts, elapsed, score scale). Degradation is part of the contract: a failed or
empty-query rerank returns the retrieval order with a diagnostic, not an exception.

Pairs with `Raggar.Rerank` (the HTTP client) and `Raggar.Retrieval` (the pipeline
that calls it). AOT-compatible, `net11.0` + `net10.0`.
