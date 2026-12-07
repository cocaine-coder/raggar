# Raggar.DataIngestion.MarkItDown

MarkItDown as an `IngestionDocumentReader`, backed by its MCP server.

MarkItDown covers formats MinerU is not built for — DOCX, PPTX, XLSX, HTML, EPUB, CSV — by
converting them to Markdown. It does **not** replace MinerU for PDFs: MarkItDown extracts text
without a layout model, so table grids, formulas and figures are lost. Route each file to the
reader that suits it (`Raggar.DataIngestion.Routing`).

## Target frameworks

`net10.0`, `net11.0`

## Install

```bash
dotnet add package Raggar.DataIngestion.MarkItDown
```

## Start the server

```bash
uvx markitdown-mcp --http --port 3001
```

## Usage

```csharp
using Raggar.DataIngestion.MarkItDown;

services.AddMarkItDownReader(options =>
{
    options.ServerUri = new Uri("http://localhost:3001/mcp");
    options.Timeout = TimeSpan.FromMinutes(2);
});

var reader = provider.GetRequiredService<MarkItDownDocumentReader>();
IngestionDocument document = await reader.ReadAsync(new FileInfo("deck.pptx"));
```

## What the wrapper adds

The official `Microsoft.Extensions.DataIngestion.MarkItDown` package owns the MCP call and the
Markdown-to-`IngestionDocument` mapping. This package wraps it for use inside a job queue:

| Gap upstream | Consequence | Here |
| --- | --- | --- |
| No timeout | One hung conversion holds the job open forever | `Timeout` per document, cancelled through a linked token |
| Failures surface as whatever the transport threw | A job log says "an error occurred" with no endpoint | `MarkItDownException` carries `ServerUri` and the original exception |
| Options validated on first document | Bad config fails mid-import | `AddMarkItDownReader` validates at startup |

Known and unchanged: the upstream reader creates a fresh MCP client (connection + handshake) per
document. Against a local server that is tens of milliseconds per file; measure before optimising
anything else.

## Not AOT-compatible

`ModelContextProtocol.Client` and `Markdig` are not AOT-verified, so this package does not claim
`IsAotCompatible`. It runs server-side in the platform, where that does not matter.
