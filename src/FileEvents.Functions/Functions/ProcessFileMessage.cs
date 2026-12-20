using System.Diagnostics;
using FileEvents.Functions.Model;
using FileEvents.Functions.Services;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Configuration;

namespace FileEvents.Functions.Functions;

/// <summary>
/// BONUS - error handling + poison queue: consumes "file-events", verifies the signature, then
/// "processes" the file (SHA-256 + line count; replace with real work).
///
/// A failure throws: the runtime retries (host.json maxDequeueCount = 5) and then moves the message to
/// "file-events-poison", where it stays for inspection / replay. On the last attempt we record
/// FileFailed first, so App Insights knows which file ended up in the poison queue.
/// A bad signature is not retried (it would never succeed): recorded as FileFailed and dropped.
///
/// Test hook: a file whose name starts with Processing__FailOnPrefix ("fail-" by default) throws on
/// purpose, so you can watch the retries and the poison queue. Set the setting to "" to disable.
/// </summary>
public sealed class ProcessFileMessage(
    ExternalApiKeyProvider apiKey,
    StorageClients storage,
    FileTelemetry telemetry,
    IConfiguration config)
{
    [Function(nameof(ProcessFileMessage))]
    public async Task Run(
        [QueueTrigger("%QueueName%", Connection = "Storage")] string body,
        FunctionContext context,
        CancellationToken ct)
    {
        FileUploadedMessage? file = null;
        try
        {
            file = FileUploadedMessage.Parse(body);
            if (!MessageSigner.Verify(file, await apiKey.GetAsync(ct)))
            {
                telemetry.FileFailed(file, "Process", "Invalid message signature (not retried).");
                return;
            }

            var failPrefix = config["Processing:FailOnPrefix"] ?? "fail-";
            if (failPrefix.Length > 0 && file.FileName.StartsWith(failPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Simulated failure for '{file.FileName}' (test hook).");
            }

            var started = Stopwatch.GetTimestamp();
            var blob = storage.Blobs.GetBlobContainerClient(file.Container).GetBlobClient(file.BlobName);
            await using var stream = await blob.OpenReadAsync(new Azure.Storage.Blobs.Models.BlobOpenReadOptions(allowModifications: false), ct);
            var result = await FileContentAnalyzer.AnalyzeAsync(stream, FileContentAnalyzer.IsText(file.ContentType), ct);
            telemetry.FileProcessed(file, result.Sha256, result.LineCount, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var attempt = DequeueCount(context);
            var maxAttempts = config.GetValue("Processing:MaxDequeueCount", 5); // keep equal to host.json
            if (attempt >= maxAttempts)
            {
                telemetry.FileFailed(file, "Process", $"Moved to poison queue after {attempt} attempts: {ex.Message}");
            }

            throw;
        }
    }

    private static long DequeueCount(FunctionContext context) =>
        context.BindingContext.BindingData.TryGetValue("DequeueCount", out var value)
        && long.TryParse(value?.ToString(), out var count)
            ? count
            : 0;
}
