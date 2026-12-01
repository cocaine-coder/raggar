# Raggar.Clients.MinerU

A .NET client library for the [MinerU](https://github.com/opendatalab/MinerU) HTTP API.

The parse result carries the archive MinerU returns; hand `ZipContent` to
`Raggar.DataIngestion.MinerU.MinerUContentListReader` and you get an `IngestionDocument`
(headings, tables, formulas, images, page numbers) ready for chunking. The two packages do not
reference each other — the reader recognises a ZIP from its magic bytes.

## Target frameworks

`net10.0`

## Install

```bash
dotnet add package Raggar.Clients.MinerU
```

## Usage

```csharp
using Microsoft.Extensions.DependencyInjection;
using Raggar.Clients.MinerU;
using Raggar.Clients.MinerU.Models;

var services = new ServiceCollection();

services.AddMinerUClient(options =>
{
    options.BaseAddress = new Uri("http://localhost:8000");
    options.Token = "your-token";
});

var provider = services.BuildServiceProvider();

var client = provider.GetRequiredService<IMinerUClient>();
var health = await client.GetHealthAsync();
```

`AddMinerUClient` registers `IMinerUClient` as a typed `HttpClient` through
`Microsoft.Extensions.Http` (HttpClientFactory), so connection pooling, retries and
`IHttpClientFactory` logging apply as usual.

## API surface

| Area | Methods |
| --- | --- |
| Meta | `GetOpenApiSpecAsync` |
| Health | `GetHealthAsync` |
| Catalog | `ListModelsAsync`, `GetModelAsync`, `ListTiersAsync` |
| Uploads | `CreateUploadAsync`, `GetUploadAsync`, `UploadContentAsync`, `CompleteUploadAsync`, `CancelUploadAsync` |
| Files | `ListFilesAsync`, `GetFileAsync`, `DeleteFileAsync`, `GetFileContentAsync` |
| Parse jobs | `CreateJobAsync`, `ListJobsAsync`, `GetJobAsync`, `CancelJobAsync` |
| Usage | `GetUsageAsync` |
| Tasks | `CreateTaskAsync`, `CreateTaskMultipartAsync`, `CreateTaskBinaryAsync`, `GetTaskAsync`, `CancelTaskAsync`, `GetTaskResultAsync` |
| File parse | `FileParseAsync`, `FileParseMultipartAsync`, `FileParseBinaryAsync` |

### Parse a document

The parse endpoints accept three request body variants: a JSON body that references
already uploaded files, a multipart form, and a raw body.

```csharp
// Raw body, the server parses the document and waits for the result.
var result = await client.FileParseBinaryAsync(
    pdfBytes,
    new ParseRequest
    {
        Tier = Tier.Flash,
        OutputFormats = [OutputFormat.Markdown],
        Filename = "paper.pdf",   // required for raw uploads
    });

if (result.IsCompleted)
{
    Console.WriteLine(result.Response!.Files[0].Content);
}
```

```csharp
// Multipart form, several documents in one request.
var task = await client.CreateTaskMultipartAsync(
    [
        new ParseFileUpload("a.pdf", pdfBytes, "application/pdf"),
        new ParseFileUpload("b.pdf", otherBytes, "application/pdf"),
    ],
    new ParseRequest { Tier = Tier.Standard, OutputFormats = [OutputFormat.Markdown, OutputFormat.MiddleJson] });

// Poll the task until it completes.
while (true)
{
    var poll = await client.GetTaskResultAsync(task.TaskId);

    if (poll.IsCompleted)
    {
        break;
    }

    await Task.Delay(TimeSpan.FromSeconds(2));
}
```

```csharp
// JSON body, parsing documents that were uploaded beforehand.
var job = await client.CreateJobAsync(new ParseRequest
{
    Files = [new JobFileEntry { Source = new FileIdSource { FileId = fileId } }],
    Tier = Tier.Advanced,
    PageRange = "1-5,8",
});
```

### Upload a document

```csharp
var upload = await client.CreateUploadAsync(new CreateUploadRequest
{
    Filename = "paper.pdf",
    Bytes = pdfBytes.Length,
    MimeType = "application/pdf",
});

await client.UploadContentAsync(upload.Id, pdfBytes);
var completed = await client.CompleteUploadAsync(upload.Id);

var fileId = completed.File!.Id;
```

### Errors

Every non successful response is turned into a `MinerUApiException`, which carries the
HTTP status code, the parsed `ErrorDetail` and the raw response body.

```csharp
try
{
    await client.GetFileAsync("file-unknown");
}
catch (MinerUApiException ex)
{
    Console.WriteLine($"{(int)ex.StatusCode} {ex.Error?.Message}");
}
```

## Building

```bash
dotnet build
dotnet pack -c Release
```

## Testing

The tests run against a live MinerU server and are skipped unless `MINERU_SMOKE` is set:

```bash
MINERU_SMOKE=true dotnet test
```

`MINERU_BASE_URL` overrides the server address, it defaults to
`http://172.16.11.24:8000`.
