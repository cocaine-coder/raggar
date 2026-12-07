# Raggar.Rerank

HTTP rerank client for .NET: **Cohere-compatible** and **Hugging Face TEI** wire
protocols behind one `IReranker` (from `Raggar.Rerank.Abstractions`).

- Batching + concurrency gate, passage truncation, per-backend score scale.
- Graceful degradation: empty query / no candidates / model error return the
  retrieval order with a `RerankOutcome`, never throw by default.
- Works with newapi gateways, Jina, SiliconFlow, vLLM, llama-server, TEI.

```csharp
services.AddRerankerHttpClient(o => { o.BaseUrl = "..."; o.Protocol = RerankWireProtocol.Tei; });
```

AOT-compatible, `net11.0` + `net10.0`.
