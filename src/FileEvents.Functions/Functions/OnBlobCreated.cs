using FileEvents.Functions.Model;
using FileEvents.Functions.Services;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace FileEvents.Functions.Functions;

/// <summary>
/// REQUIREMENTS 3 + 4: Event Grid (BlobCreated on the "uploads" container) -> this function -> one
/// message on the "file-events" Storage Queue with name, size, type and upload time.
///
/// Everything it needs is in the event itself (url, contentLength, contentType, eventTime): it never
/// downloads the file, so it is fast and cheap.
///
/// Errors:
///   - a file that breaks a rule (empty, too big, blocked type) is rejected: logged, not queued, no retry;
///   - anything unexpected (Key Vault or queue unreachable) is rethrown: the function returns an error,
///     Event Grid retries with back-off (infra/eventgrid.bicep retryPolicy) and finally dead-letters the
///     event into the "eventgrid-deadletter" container.
/// Event Grid delivers at least once: the message carries the EventId so a consumer can de-duplicate.
/// </summary>
public sealed class OnBlobCreated(
    FileRules rules,
    ExternalApiKeyProvider apiKey,
    StorageClients storage,
    FileTelemetry telemetry,
    ILogger<OnBlobCreated> logger)
{
    [Function(nameof(OnBlobCreated))]
    public async Task Run([EventGridTrigger] string eventJson, CancellationToken ct)
    {
        var evt = BlobCreatedEvent.Parse(eventJson);
        if (evt is null)
        {
            logger.LogWarning("Ignored an event that is not a BlobCreated event");
            return;
        }

        var file = FileUploadedMessage.From(evt);
        try
        {
            var problem = rules.Validate(file);
            if (problem is not null)
            {
                telemetry.FileRejected(file, problem);
                return;
            }

            var key = await apiKey.GetAsync(ct);
            var signed = MessageSigner.Sign(file, key);
            await storage.EnsureQueueAsync(ct);
            await storage.FileEventsQueue.SendMessageAsync(signed.ToJson(), ct);
            telemetry.FileQueued(signed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            telemetry.FileFailed(file, "Intake", ex.Message);
            throw; // Event Grid retries, then dead-letters
        }
    }
}
