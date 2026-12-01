using Raggar.Clients.MinerU.Models;

namespace Raggar.Clients.MinerU;

/// <summary>
/// Client for the MinerU HTTP API.
/// </summary>
public interface IMinerUClient
{
    /// <summary>
    /// Fetches the OpenAPI specification of the configured MinerU server.
    /// Useful to verify that the server address is correct and reachable.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The raw OpenAPI document.</returns>
    ValueTask<string> GetOpenApiSpecAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the readiness of the server and the features it advertises.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The health of the server.</returns>
    ValueTask<HealthResponse> GetHealthAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the parsing models the server can serve.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The available models.</returns>
    ValueTask<ModelListResponse> ListModelsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a single parsing model.
    /// </summary>
    /// <param name="model">The model identifier.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The model information.</returns>
    ValueTask<ModelInfo> GetModelAsync(string model, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the parser tiers the server can serve.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The available tiers.</returns>
    ValueTask<TierListResponse> ListTiersAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates an upload session for a document.
    /// </summary>
    /// <param name="request">The upload description.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The created upload session.</returns>
    ValueTask<UploadResponse> CreateUploadAsync(CreateUploadRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets an upload session.
    /// </summary>
    /// <param name="uploadId">The upload identifier.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The upload session.</returns>
    ValueTask<UploadResponse> GetUploadAsync(string uploadId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Uploads the content of an upload session.
    /// </summary>
    /// <param name="uploadId">The upload identifier.</param>
    /// <param name="content">The content of the document.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The updated upload session, when the server returned one.</returns>
    ValueTask<UploadResponse?> UploadContentAsync(string uploadId, byte[] content, CancellationToken cancellationToken = default);

    /// <summary>
    /// Completes an upload session and turns it into a file.
    /// </summary>
    /// <param name="uploadId">The upload identifier.</param>
    /// <param name="sha256sum">The expected SHA-256 checksum of the uploaded content.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The completed upload session.</returns>
    ValueTask<UploadResponse> CompleteUploadAsync(string uploadId, string? sha256sum = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancels an upload session.
    /// </summary>
    /// <param name="uploadId">The upload identifier.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The canceled upload session.</returns>
    ValueTask<UploadResponse> CancelUploadAsync(string uploadId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the files stored on the server.
    /// </summary>
    /// <param name="after">Cursor, the <c>last_id</c> of the previous page.</param>
    /// <param name="limit">Number of items per page, between 1 and 1000.</param>
    /// <param name="order">Sort order by creation time.</param>
    /// <param name="purpose">Filters the files by purpose.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>A page of files.</returns>
    ValueTask<FileListResponse> ListFilesAsync(
        string? after = null,
        int? limit = null,
        SortOrder? order = null,
        FilePurpose? purpose = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the metadata of a file.
    /// </summary>
    /// <param name="fileId">The file identifier.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The file metadata.</returns>
    ValueTask<FileObjectModel> GetFileAsync(string fileId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a file.
    /// </summary>
    /// <param name="fileId">The file identifier.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The result of the deletion.</returns>
    ValueTask<FileDeletionResponse> DeleteFileAsync(string fileId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Downloads the content of a file.
    /// </summary>
    /// <param name="fileId">The file identifier.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The content of the file.</returns>
    ValueTask<byte[]> GetFileContentAsync(string fileId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a parse job for the given documents.
    /// </summary>
    /// <param name="request">The parse options. <see cref="ParseRequest.Files"/> is required.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The created job.</returns>
    ValueTask<JobAsyncResponse> CreateJobAsync(ParseRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the parse jobs of the caller.
    /// </summary>
    /// <param name="status">Filter by status, comma separated.</param>
    /// <param name="limit">Number of items per page, between 1 and 100.</param>
    /// <param name="after">Cursor, the <c>last_id</c> of the previous page.</param>
    /// <param name="order">Sort order by creation time.</param>
    /// <param name="createdAfter">Lower bound of the creation timestamp, in ISO-8601.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>A page of parse jobs.</returns>
    ValueTask<JobListResponse> ListJobsAsync(
        string? status = null,
        int? limit = null,
        string? after = null,
        SortOrder? order = null,
        string? createdAfter = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a parse job.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The job.</returns>
    ValueTask<JobAsyncResponse> GetJobAsync(string jobId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancels a parse job.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The result of the cancellation.</returns>
    ValueTask<JobCancelResponse> CancelJobAsync(string jobId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the quota and consumption of the caller.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The usage information.</returns>
    ValueTask<UsageResponse> GetUsageAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates an asynchronous task for the given documents, using a JSON request body.
    /// </summary>
    /// <param name="request">The parse options. <see cref="ParseRequest.Files"/> is required.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The status of the created task.</returns>
    ValueTask<TaskStatusResponse> CreateTaskAsync(ParseRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates an asynchronous task, uploading the documents as a multipart form.
    /// </summary>
    /// <param name="files">The documents to parse.</param>
    /// <param name="request">The parse options.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The status of the created task.</returns>
    ValueTask<TaskStatusResponse> CreateTaskMultipartAsync(
        IReadOnlyList<ParseFileUpload> files,
        ParseRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates an asynchronous task, uploading a single document as a raw body.
    /// </summary>
    /// <param name="content">The content of the document.</param>
    /// <param name="request">The parse options.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The status of the created task.</returns>
    ValueTask<TaskStatusResponse> CreateTaskBinaryAsync(
        byte[] content,
        ParseRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the status of an asynchronous task.
    /// </summary>
    /// <param name="taskId">The task identifier.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The task status.</returns>
    ValueTask<TaskStatusResponse> GetTaskAsync(string taskId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancels an asynchronous task.
    /// </summary>
    /// <param name="taskId">The task identifier.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>A task that completes when the task is canceled.</returns>
    ValueTask CancelTaskAsync(string taskId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the result of an asynchronous task.
    /// </summary>
    /// <param name="taskId">The task identifier.</param>
    /// <param name="responseFormat">The format of the result.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The result, or the task status when the task has not completed yet.</returns>
    ValueTask<MinerUParseResult> GetTaskResultAsync(
        string taskId,
        ResponseFormat responseFormat = ResponseFormat.Json,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Parses the given documents and waits for the result, using a JSON request body.
    /// </summary>
    /// <param name="request">The parse options. <see cref="ParseRequest.Files"/> is required.</param>
    /// <param name="responseFormat">The format of the result.</param>
    /// <param name="waitTimeout">How long the server waits for the result, in seconds.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The result, or the task status when the result is not ready yet.</returns>
    ValueTask<MinerUParseResult> FileParseAsync(
        ParseRequest request,
        ResponseFormat responseFormat = ResponseFormat.Json,
        int? waitTimeout = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Parses the given documents and waits for the result, uploading the documents as a multipart form.
    /// </summary>
    /// <param name="files">The documents to parse.</param>
    /// <param name="request">The parse options.</param>
    /// <param name="responseFormat">The format of the result.</param>
    /// <param name="waitTimeout">How long the server waits for the result, in seconds.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The result, or the task status when the result is not ready yet.</returns>
    ValueTask<MinerUParseResult> FileParseMultipartAsync(
        IReadOnlyList<ParseFileUpload> files,
        ParseRequest request,
        ResponseFormat responseFormat = ResponseFormat.Json,
        int? waitTimeout = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Parses a single document and waits for the result, uploading the document as a raw body.
    /// </summary>
    /// <param name="content">The content of the document.</param>
    /// <param name="request">The parse options.</param>
    /// <param name="responseFormat">The format of the result.</param>
    /// <param name="waitTimeout">How long the server waits for the result, in seconds.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The result, or the task status when the result is not ready yet.</returns>
    ValueTask<MinerUParseResult> FileParseBinaryAsync(
        byte[] content,
        ParseRequest request,
        ResponseFormat responseFormat = ResponseFormat.Json,
        int? waitTimeout = null,
        CancellationToken cancellationToken = default);
}
