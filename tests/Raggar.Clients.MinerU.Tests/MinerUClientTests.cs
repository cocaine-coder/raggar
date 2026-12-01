using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Raggar.Clients.MinerU.Models;
using Xunit;

namespace Raggar.Clients.MinerU.Tests;

/// <summary>
/// Tests of the client against a live MinerU server.
/// </summary>
public sealed class MinerUClientTests
{
    private const string DefaultBaseUrl = "http://172.16.11.24:8000";

    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes(
        "%PDF-1.4\n" +
        "1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n" +
        "2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj\n" +
        "3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/Resources<</Font<</F1 4 0 R>>>>" +
        "/Contents 5 0 R>>endobj\n" +
        "4 0 obj<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>endobj\n" +
        "5 0 obj<</Length 45>>stream\nBT /F1 24 Tf 72 700 Td (Hello MinerU) Tj ET\nendstream\nendobj\n" +
        "trailer<</Root 1 0 R/Size 6>>\n");

    private static IMinerUClient CreateClient()
    {
        var baseUrl = Environment.GetEnvironmentVariable("MINERU_BASE_URL");

        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            baseUrl = DefaultBaseUrl;
        }

        var services = new ServiceCollection();

        services.AddMinerUClient(options => options.BaseAddress = new Uri(baseUrl));

        return services.BuildServiceProvider().GetRequiredService<IMinerUClient>();
    }

    [LiveServerFact]
    public async Task HealthAndCatalogAreAvailableAsync()
    {
        var client = CreateClient();

        var health = await client.GetHealthAsync();

        Assert.NotEmpty(health.Status);
        Assert.NotEmpty(health.Version);

        var tiers = await client.ListTiersAsync();

        Assert.NotEmpty(tiers.Data);

        var models = await client.ListModelsAsync();

        Assert.NotEmpty(models.Data);

        var model = await client.GetModelAsync(models.Data[0].Id);

        Assert.Equal(models.Data[0].Id, model.Id);

        var usage = await client.GetUsageAsync();

        Assert.True(usage.Limits.MaxFilesPerJob > 0);
    }

    [LiveServerFact]
    public async Task UploadFlowStoresAndDeletesAFileAsync()
    {
        var client = CreateClient();

        var upload = await client.CreateUploadAsync(new CreateUploadRequest
        {
            Filename = "dotnet-smoke.pdf",
            Bytes = Pdf.Length,
            MimeType = "application/pdf",
            Sha256Sum = Convert.ToHexString(SHA256.HashData(Pdf)).ToLowerInvariant(),
        });

        if (upload.Status == UploadStatus.Pending)
        {
            await client.UploadContentAsync(upload.Id, Pdf);

            upload = await client.CompleteUploadAsync(upload.Id);
        }

        Assert.Equal(UploadStatus.Completed, upload.Status);
        Assert.NotNull(upload.File);

        var file = await client.GetFileAsync(upload.File!.Id);

        Assert.Equal(Pdf.Length, file.Bytes);
        Assert.Equal("dotnet-smoke.pdf", file.Filename);

        var files = await client.ListFilesAsync(limit: 5);

        Assert.NotEmpty(files.Data);

        var deleted = await client.DeleteFileAsync(upload.File.Id);

        Assert.True(deleted.Deleted);
    }

    [LiveServerFact]
    public async Task ParseJobIsCreatedAndCanceledAsync()
    {
        var client = CreateClient();

        var upload = await client.CreateUploadAsync(new CreateUploadRequest
        {
            Filename = "dotnet-job.pdf",
            Bytes = Pdf.Length,
            MimeType = "application/pdf",
            Sha256Sum = Convert.ToHexString(SHA256.HashData(Pdf)).ToLowerInvariant(),
        });

        var job = await client.CreateJobAsync(new ParseRequest
        {
            Files = [new JobFileEntry { Source = new FileIdSource { FileId = upload.File!.Id } }],
            Tier = Tier.Flash,
            OutputFormats = [OutputFormat.Markdown, OutputFormat.MiddleJson],
        });

        Assert.NotEmpty(job.JobId);

        var polled = await client.GetJobAsync(job.JobId);

        Assert.Equal(job.JobId, polled.JobId);

        var jobs = await client.ListJobsAsync(limit: 5);

        Assert.NotEmpty(jobs.Data);

        var canceled = await client.CancelJobAsync(job.JobId);

        Assert.Equal("canceled", canceled.Status);

        await client.DeleteFileAsync(upload.File.Id);
    }

    [LiveServerFact]
    public async Task MultipartTaskReturnsTheParsedContentAsync()
    {
        var client = CreateClient();

        var task = await client.CreateTaskMultipartAsync(
            [new ParseFileUpload("dotnet-task.pdf", Pdf, "application/pdf")],
            new ParseRequest
            {
                Tier = Tier.Flash,
                OutputFormats = [OutputFormat.Markdown],
            });

        Assert.NotEmpty(task.TaskId);

        var result = await WaitForResultAsync(client, task.TaskId);

        Assert.True(result.IsCompleted);
        Assert.NotNull(result.Response);
        Assert.Single(result.Response!.Files);

        var file = result.Response.Files[0];

        Assert.Equal(FileParseStatus.Completed, file.Status);
        Assert.NotNull(file.Content);
        Assert.True(file.Content!.Value.TryGetProperty("markdown", out var markdown));
        Assert.Equal("Hello MinerU", markdown.GetString());
    }

    [LiveServerFact]
    public async Task FileParseReturnsJsonAndZipResultsAsync()
    {
        var client = CreateClient();

        var parsed = await client.FileParseBinaryAsync(
            Pdf,
            new ParseRequest
            {
                Tier = Tier.Flash,
                OutputFormats = [OutputFormat.Markdown],
                Filename = "dotnet-parse.pdf",
            });

        Assert.True(parsed.IsCompleted);
        Assert.NotNull(parsed.Response);
        Assert.Single(parsed.Response!.Files);
        Assert.True(parsed.Response.Files[0].Content!.Value.TryGetProperty("markdown", out var markdown));
        Assert.Equal("Hello MinerU", markdown.GetString());

        var zipped = await client.FileParseBinaryAsync(
            Pdf,
            new ParseRequest
            {
                Tier = Tier.Flash,
                OutputFormats = [OutputFormat.Markdown],
                Filename = "dotnet-parse-zip.pdf",
            },
            ResponseFormat.Zip);

        Assert.True(zipped.IsZip);
        Assert.NotEmpty(zipped.ZipContent!);
    }

    [LiveServerFact]
    public async Task InlineAndUrlSourcesAreParsedAsync()
    {
        var client = CreateClient();

        var inline = await client.FileParseAsync(new ParseRequest
        {
            Files =
            [
                new JobFileEntry
                {
                    Source = new InlineSource
                    {
                        Name = "dotnet-inline.pdf",
                        Data = Convert.ToBase64String(Pdf),
                    },
                },
            ],
            Tier = Tier.Flash,
            OutputFormats = [OutputFormat.Markdown],
        });

        Assert.True(inline.IsCompleted);
        Assert.NotNull(inline.Response);
        Assert.Single(inline.Response!.Files);

        var url = await client.FileParseAsync(new ParseRequest
        {
            Files =
            [
                new JobFileEntry
                {
                    Source = new UrlSource
                    {
                        Url = "https://www.w3.org/WAI/ER/tests/xhtml/testfiles/resources/pdf/dummy.pdf",
                    },
                },
            ],
            Tier = Tier.Flash,
            OutputFormats = [OutputFormat.Markdown],
            PageRange = "1-2",
        });

        Assert.True(url.IsCompleted);
        Assert.NotNull(url.Response);
    }

    [LiveServerFact]
    public async Task UploadsAndTasksAreCanceledAsync()
    {
        var client = CreateClient();

        var upload = await client.CreateUploadAsync(new CreateUploadRequest
        {
            Filename = $"dotnet-pending-{Guid.NewGuid():N}.pdf",
            Bytes = Pdf.Length,
            MimeType = "application/pdf",
        });

        Assert.Equal(UploadStatus.Pending, upload.Status);

        var canceledUpload = await client.CancelUploadAsync(upload.Id);

        Assert.Equal(UploadStatus.Cancelled, canceledUpload.Status);

        var task = await client.CreateTaskAsync(new ParseRequest
        {
            Files =
            [
                new JobFileEntry
                {
                    Source = new InlineSource
                    {
                        Name = "dotnet-cancel.pdf",
                        Data = Convert.ToBase64String(Pdf),
                    },
                },
            ],
            Tier = Tier.Flash,
        });

        await client.CancelTaskAsync(task.TaskId);

        var status = await client.GetTaskAsync(task.TaskId);

        Assert.Equal(JobStatus.Canceled, status.Status);
    }

    [LiveServerFact]
    public async Task UnknownFileReturnsAnApiErrorAsync()
    {
        var client = CreateClient();

        var exception = await Assert.ThrowsAsync<MinerUApiException>(
            () => client.GetFileAsync("file-unknown").AsTask());

        Assert.Equal(System.Net.HttpStatusCode.NotFound, exception.StatusCode);
        Assert.NotNull(exception.Error);
        Assert.NotEmpty(exception.Error!.Message);
    }

    [Fact]
    public async Task RawUploadRequiresAFileNameAsync()
    {
        var client = CreateClient();

        await Assert.ThrowsAsync<ArgumentException>(
            () => client.CreateTaskBinaryAsync(Pdf, new ParseRequest()).AsTask());
    }

    private static async Task<MinerUParseResult> WaitForResultAsync(IMinerUClient client, string taskId)
    {
        for (var attempt = 0; attempt < 60; attempt++)
        {
            var result = await client.GetTaskResultAsync(taskId);

            if (result.IsCompleted)
            {
                return result;
            }

            await Task.Delay(TimeSpan.FromSeconds(2));
        }

        throw new TimeoutException("The task did not complete in time.");
    }
}
