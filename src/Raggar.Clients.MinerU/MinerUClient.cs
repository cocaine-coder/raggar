using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Raggar.Clients.MinerU.Internal;
using Raggar.Clients.MinerU.Models;

namespace Raggar.Clients.MinerU;

/// <inheritdoc cref="IMinerUClient" />
/// <summary>
/// Initializes a new instance of the <see cref="MinerUClient"/> class.
/// </summary>
/// <param name="httpClient">The HTTP client configured for the MinerU server.</param>
public sealed class MinerUClient(HttpClient httpClient) : IMinerUClient
{
    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));

    /// <inheritdoc />
    public async ValueTask<string> GetOpenApiSpecAsync(CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Get, "openapi.json", content: null, cancellationToken).ConfigureAwait(false);

        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<HealthResponse> GetHealthAsync(CancellationToken cancellationToken = default)
        => await GetJsonAsync<HealthResponse>("v1/health", cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<ModelListResponse> ListModelsAsync(CancellationToken cancellationToken = default)
        => await GetJsonAsync<ModelListResponse>("v1/models", cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<ModelInfo> GetModelAsync(string model, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);

        return await GetJsonAsync<ModelInfo>($"v1/models/{Uri.EscapeDataString(model)}", cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<TierListResponse> ListTiersAsync(CancellationToken cancellationToken = default)
        => await GetJsonAsync<TierListResponse>("v1/tiers", cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<UploadResponse> CreateUploadAsync(CreateUploadRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        using var content = CreateJsonContent(request);
        using var response = await SendAsync(HttpMethod.Post, "v1/uploads", content, cancellationToken).ConfigureAwait(false);

        return await DeserializeAsync<UploadResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<UploadResponse> GetUploadAsync(string uploadId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uploadId);

        return await GetJsonAsync<UploadResponse>($"v1/uploads/{Uri.EscapeDataString(uploadId)}", cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<UploadResponse?> UploadContentAsync(string uploadId, byte[] content, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uploadId);
        ArgumentNullException.ThrowIfNull(content);

        using var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        using var response = await SendAsync(
            HttpMethod.Put,
            $"v1/uploads/{Uri.EscapeDataString(uploadId)}/content",
            body,
            cancellationToken).ConfigureAwait(false);

        var payload = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            var upload = JsonSerializer.Deserialize(payload, MinerUJson.TypeInfo<UploadResponse>());

            return upload is null || string.IsNullOrEmpty(upload.Id) ? null : upload;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async ValueTask<UploadResponse> CompleteUploadAsync(string uploadId, string? sha256sum = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uploadId);

        HttpContent? body = null;

        if (sha256sum is not null)
        {
            body = CreateJsonContent(new CompleteUploadRequest { Sha256Sum = sha256sum });
        }

        using var response = await SendAsync(
            HttpMethod.Post,
            $"v1/uploads/{Uri.EscapeDataString(uploadId)}/complete",
            body,
            cancellationToken).ConfigureAwait(false);

        return await DeserializeAsync<UploadResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<UploadResponse> CancelUploadAsync(string uploadId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uploadId);

        using var response = await SendAsync(
            HttpMethod.Post,
            $"v1/uploads/{Uri.EscapeDataString(uploadId)}/cancel",
            content: null,
            cancellationToken).ConfigureAwait(false);

        return await DeserializeAsync<UploadResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<FileListResponse> ListFilesAsync(
        string? after = null,
        int? limit = null,
        SortOrder? order = null,
        FilePurpose? purpose = null,
        CancellationToken cancellationToken = default)
    {
        var query = new List<KeyValuePair<string, string?>>
        {
            new("after", after),
            new("limit", limit?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("order", order is null ? null : MinerUJson.ToWireValue(order.Value)),
            new("purpose", purpose is null ? null : MinerUJson.ToWireValue(purpose.Value)),
        };

        return await GetJsonAsync<FileListResponse>(AppendQuery("v1/files", query), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<FileObjectModel> GetFileAsync(string fileId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileId);

        return await GetJsonAsync<FileObjectModel>($"v1/files/{Uri.EscapeDataString(fileId)}", cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<FileDeletionResponse> DeleteFileAsync(string fileId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileId);

        using var response = await SendAsync(
            HttpMethod.Delete,
            $"v1/files/{Uri.EscapeDataString(fileId)}",
            content: null,
            cancellationToken).ConfigureAwait(false);

        return await DeserializeAsync<FileDeletionResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<byte[]> GetFileContentAsync(string fileId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileId);

        using var response = await SendAsync(
            HttpMethod.Get,
            $"v1/files/{Uri.EscapeDataString(fileId)}/content",
            content: null,
            cancellationToken,
            HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);

        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<JobAsyncResponse> CreateJobAsync(ParseRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        using var content = CreateJsonContent(BuildJobBody(request));
        using var response = await SendAsync(HttpMethod.Post, "v1/parse/jobs", content, cancellationToken).ConfigureAwait(false);

        return await DeserializeAsync<JobAsyncResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<JobListResponse> ListJobsAsync(
        string? status = null,
        int? limit = null,
        string? after = null,
        SortOrder? order = null,
        string? createdAfter = null,
        CancellationToken cancellationToken = default)
    {
        var query = new List<KeyValuePair<string, string?>>
        {
            new("status", status),
            new("limit", limit?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("after", after),
            new("order", order is null ? null : MinerUJson.ToWireValue(order.Value)),
            new("created_after", createdAfter),
        };

        return await GetJsonAsync<JobListResponse>(AppendQuery("v1/parse/jobs", query), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<JobAsyncResponse> GetJobAsync(string jobId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);

        return await GetJsonAsync<JobAsyncResponse>($"v1/parse/jobs/{Uri.EscapeDataString(jobId)}", cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<JobCancelResponse> CancelJobAsync(string jobId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);

        using var response = await SendAsync(
            HttpMethod.Delete,
            $"v1/parse/jobs/{Uri.EscapeDataString(jobId)}",
            content: null,
            cancellationToken).ConfigureAwait(false);

        return await DeserializeAsync<JobCancelResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<UsageResponse> GetUsageAsync(CancellationToken cancellationToken = default)
        => await GetJsonAsync<UsageResponse>("v1/usage", cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<TaskStatusResponse> CreateTaskAsync(ParseRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        using var content = CreateJsonContent(BuildJobBody(request));
        using var response = await SendAsync(HttpMethod.Post, "v1/tasks", content, cancellationToken).ConfigureAwait(false);

        return await DeserializeAsync<TaskStatusResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<TaskStatusResponse> CreateTaskMultipartAsync(
        IReadOnlyList<ParseFileUpload> files,
        ParseRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(request);

        using var content = CreateMultipartContent(files);
        var path = AppendQuery("v1/tasks", BuildUploadQuery(request, includeFileMetadata: false));

        using var response = await SendAsync(HttpMethod.Post, path, content, cancellationToken).ConfigureAwait(false);

        return await DeserializeAsync<TaskStatusResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<TaskStatusResponse> CreateTaskBinaryAsync(
        byte[] content,
        ParseRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(request);
        RequireFileName(request);

        using var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var path = AppendQuery("v1/tasks", BuildUploadQuery(request, includeFileMetadata: true));

        using var response = await SendAsync(HttpMethod.Post, path, body, cancellationToken).ConfigureAwait(false);

        return await DeserializeAsync<TaskStatusResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<TaskStatusResponse> GetTaskAsync(string taskId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);

        return await GetJsonAsync<TaskStatusResponse>($"v1/tasks/{Uri.EscapeDataString(taskId)}", cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask CancelTaskAsync(string taskId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);

        using var response = await SendAsync(
            HttpMethod.Delete,
            $"v1/tasks/{Uri.EscapeDataString(taskId)}",
            content: null,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<MinerUParseResult> GetTaskResultAsync(
        string taskId,
        ResponseFormat responseFormat = ResponseFormat.Json,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);

        var query = new List<KeyValuePair<string, string?>>
        {
            new("response_format", MinerUJson.ToWireValue(responseFormat)),
        };

        using var response = await SendAsync(
            HttpMethod.Get,
            AppendQuery($"v1/tasks/{Uri.EscapeDataString(taskId)}/result", query),
            content: null,
            cancellationToken).ConfigureAwait(false);

        return await ReadParseResultAsync(response, responseFormat, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<MinerUParseResult> FileParseAsync(
        ParseRequest request,
        ResponseFormat responseFormat = ResponseFormat.Json,
        int? waitTimeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        using var content = CreateJsonContent(BuildJobBody(request));
        var path = AppendQuery("v1/file_parse", BuildFileParseQuery(responseFormat, waitTimeout));

        using var response = await SendAsync(HttpMethod.Post, path, content, cancellationToken).ConfigureAwait(false);

        return await ReadParseResultAsync(response, responseFormat, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<MinerUParseResult> FileParseMultipartAsync(
        IReadOnlyList<ParseFileUpload> files,
        ParseRequest request,
        ResponseFormat responseFormat = ResponseFormat.Json,
        int? waitTimeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(request);

        using var content = CreateMultipartContent(files);
        var query = BuildUploadQuery(request, includeFileMetadata: false);
        query.AddRange(BuildFileParseQuery(responseFormat, waitTimeout));

        using var response = await SendAsync(
            HttpMethod.Post,
            AppendQuery("v1/file_parse", query),
            content,
            cancellationToken).ConfigureAwait(false);

        return await ReadParseResultAsync(response, responseFormat, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<MinerUParseResult> FileParseBinaryAsync(
        byte[] content,
        ParseRequest request,
        ResponseFormat responseFormat = ResponseFormat.Json,
        int? waitTimeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(request);
        RequireFileName(request);

        using var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var query = BuildUploadQuery(request, includeFileMetadata: true);
        query.AddRange(BuildFileParseQuery(responseFormat, waitTimeout));

        using var response = await SendAsync(
            HttpMethod.Post,
            AppendQuery("v1/file_parse", query),
            body,
            cancellationToken).ConfigureAwait(false);

        return await ReadParseResultAsync(response, responseFormat, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<T> GetJsonAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, path, content: null, cancellationToken).ConfigureAwait(false);

        return await DeserializeAsync<T>(response, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        HttpContent? content,
        CancellationToken cancellationToken,
        HttpCompletionOption completionOption = HttpCompletionOption.ResponseContentRead)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };

        var response = await _httpClient.SendAsync(request, completionOption, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            await ThrowForErrorAsync(response, cancellationToken).ConfigureAwait(false);
        }

        return response;
    }

    private static async Task ThrowForErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        ErrorDetail? error = ReadErrorDetail(body);

        response.Dispose();

        throw new MinerUApiException(response.StatusCode, error, body);
    }

    /// <summary>
    /// Finds the useful error in whatever shape came back. A failed parse answers 409 with a whole
    /// job body, whose real reason lives in <c>files[].error</c> — looking only for
    /// <c>{"error": …}</c> would report "the request failed" and hide the actual cause.
    /// </summary>
    private static ErrorDetail? ReadErrorDetail(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        // ErrorResponse.Error is non-nullable with a default instance, so an {"detail": …} body
        // deserializes into an all-empty ErrorDetail. Only a populated one is worth reporting.
        if (TryDeserialize(body, MinerUJson.TypeInfo<ErrorResponse>())?.Error is { } direct && IsMeaningful(direct))
        {
            return direct;
        }

        if (TryDeserialize(body, MinerUJson.TypeInfo<JobAsyncResponse>()) is { Files: { } files })
        {
            foreach (JobFileResult file in files)
            {
                if (file.Error is { } fileError && IsMeaningful(fileError))
                {
                    return fileError;
                }
            }
        }

        return null;
    }

    private static bool IsMeaningful(ErrorDetail error) =>
        !string.IsNullOrEmpty(error.Message)
        || !string.IsNullOrEmpty(error.Type)
        || !string.IsNullOrEmpty(error.Code);

    private static T? TryDeserialize<T>(string body, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(body, typeInfo);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async ValueTask<T> DeserializeAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

        var value = await JsonSerializer.DeserializeAsync(stream, MinerUJson.TypeInfo<T>(), cancellationToken).ConfigureAwait(false);

        return value ?? throw new JsonException($"The MinerU API returned an empty {typeof(T).Name} payload.");
    }

    private static async ValueTask<MinerUParseResult> ReadParseResultAsync(
        HttpResponseMessage response,
        ResponseFormat responseFormat,
        CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.Accepted)
        {
            var status = await DeserializeAsync<TaskStatusResponse>(response, cancellationToken).ConfigureAwait(false);

            return new MinerUParseResult { Status = status };
        }

        var mediaType = response.Content.Headers.ContentType?.MediaType;

        if (responseFormat == ResponseFormat.Zip && mediaType == "application/zip")
        {
            var archive = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);

            return new MinerUParseResult { ZipContent = archive };
        }

        var result = await DeserializeAsync<TaskResultResponse>(response, cancellationToken).ConfigureAwait(false);

        return new MinerUParseResult { Response = result };
    }

    private static HttpContent CreateJsonContent<TBody>(TBody body)
        where TBody : class
    {
        var json = JsonSerializer.Serialize(body, MinerUJson.TypeInfo<TBody>());

        return new StringContent(json, Encoding.UTF8, "application/json");
    }

    private static HttpContent CreateMultipartContent(IReadOnlyList<ParseFileUpload> files)
    {
        if (files.Count == 0)
        {
            throw new ArgumentException("At least one file is required.", nameof(files));
        }

        var content = new MultipartFormDataContent();

        foreach (var file in files)
        {
            var part = new ByteArrayContent(file.Content);
            part.Headers.ContentType = new MediaTypeHeaderValue(file.ContentType ?? "application/octet-stream");

            content.Add(part, "files", file.FileName);
        }

        return content;
    }

    private static void RequireFileName(ParseRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Filename))
        {
            throw new ArgumentException(
                "The server requires a file name for raw uploads, set ParseRequest.Filename.",
                nameof(request));
        }
    }

    private static JobBody BuildJobBody(ParseRequest request)    {
        if (request.Files is null || request.Files.Count == 0)
        {
            throw new ArgumentException("At least one file is required.", nameof(request));
        }

        return new JobBody
        {
            Files = request.Files,
            Tier = request.Tier,
            OcrMode = request.OcrMode,
            OutputFormats = request.OutputFormats,
            Callback = request.Callback,
        };
    }

    private static List<KeyValuePair<string, string?>> BuildUploadQuery(ParseRequest request, bool includeFileMetadata)
    {
        var query = new List<KeyValuePair<string, string?>>
        {
            new("tier", request.Tier is null ? null : MinerUJson.ToWireValue(request.Tier.Value)),
            new("ocr_mode", MinerUJson.ToWireValue(request.OcrMode)),
            new("page_range", request.PageRange),
        };

        if (includeFileMetadata)
        {
            query.Add(new KeyValuePair<string, string?>("filename", request.Filename));
            query.Add(new KeyValuePair<string, string?>("sha256sum", request.Sha256Sum));
        }

        foreach (var format in request.OutputFormats)
        {
            query.Add(new KeyValuePair<string, string?>("output_formats", MinerUJson.ToWireValue(format)));
        }

        return query;
    }

    private static List<KeyValuePair<string, string?>> BuildFileParseQuery(
        ResponseFormat responseFormat,
        int? waitTimeout)
    {
        var query = new List<KeyValuePair<string, string?>>
        {
            new("response_format", MinerUJson.ToWireValue(responseFormat)),
            new("wait_timeout", waitTimeout?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };

        return query;
    }

    private static string AppendQuery(string path, IEnumerable<KeyValuePair<string, string?>> parameters)
    {
        var builder = new StringBuilder(path);
        var first = true;

        foreach (var parameter in parameters)
        {
            if (parameter.Value is null)
            {
                continue;
            }

            builder.Append(first ? '?' : '&');
            first = false;

            builder
                .Append(Uri.EscapeDataString(parameter.Key))
                .Append('=')
                .Append(Uri.EscapeDataString(parameter.Value));
        }

        return builder.ToString();
    }
}
