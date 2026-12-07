# Raggar.DataIngestion.MinerU

Readers that turn MinerU output into a `Microsoft.Extensions.DataIngestion`
`IngestionDocument`, preserving headings, tables, formulas, images and page numbers.

- `MinerUReader` — drives a parse end-to-end via `Raggar.Clients.MinerU`.
- `MinerUContentListReader` — reads an already-produced `content_list.json` (+ images)
  into an `IngestionDocument`, no service call needed.

Feeds `Raggar.DataIngestion.Chunking` (structure-preserving chunker) and the retrieval
pipeline. AOT-compatible, `net11.0` + `net10.0`.
