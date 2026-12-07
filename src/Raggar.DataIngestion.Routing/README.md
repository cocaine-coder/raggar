# Raggar.DataIngestion.Routing

Sends each document to the `IngestionDocumentReader` that suits its format.

No single parser is best at everything: MinerU keeps the layout of a PDF (heading levels, tables,
formulas, figure captions) and MarkItDown covers DOCX/PPTX/XLSX/HTML/EPUB. This package keeps that
knowledge in one place instead of in whichever service happens to open the file.

## Target frameworks

`net10.0`, `net11.0`

## Install

```bash
dotnet add package Raggar.DataIngestion.Routing
```

## Usage

```csharp
services.AddMinerUReader(...);
services.AddMarkItDownReader(...);

services.AddDocumentRouter((routes, sp) => routes
    .Map(".pdf",  "mineru",     sp.GetRequiredService<MinerUReader>())
    .Map(".png",  "mineru",     sp.GetRequiredService<MinerUReader>())
    .Map(".docx", "markitdown", sp.GetRequiredService<MarkItDownDocumentReader>())
    .Map(".pptx", "markitdown", sp.GetRequiredService<MarkItDownDocumentReader>()));

var reader = provider.GetRequiredService<IngestionDocumentReader>();   // the router
```

Mapping the same extension twice appends a fallback tried in order:

```csharp
routes.Map(".pdf", "mineru", mineru)        // layout-aware, preferred
      .Map(".pdf", "markitdown", markitdown);  // used only if MinerU fails
```

## Behaviour worth knowing

| Case | What happens |
| --- | --- |
| Unknown extension, no fallback | `UnsupportedDocumentException` listing the supported extensions. Guessing would produce plausible-looking garbage — worse than failing, because nobody re-reads a job that "succeeded" |
| Unknown extension, `Otherwise(...)` set | The fallback chain is tried |
| All readers in a chain fail | `DocumentReadException` with one `readerName: message` entry per attempt |
| Cancellation | Propagates immediately; it is not treated as a reader failure |
| Which reader ran | `ReadWithRouteAsync` returns `DocumentReadResult(Document, ReaderName)`; the interface method returns only the document |

Resolution order: extension → media type → fallback. `IngestionDocument` has no metadata bag, so
the reader name cannot be stamped onto the document — that is why `ReadWithRouteAsync` returns it
separately, for the caller to record alongside its chunks.
