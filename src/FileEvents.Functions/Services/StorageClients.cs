using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Queues;
using Microsoft.Extensions.Configuration;

namespace FileEvents.Functions.Services;

/// <summary>
/// Clients for the storage account behind the "Storage" connection (the same one the queue trigger uses).
///   Azure: Storage__accountName + managed identity (no keys).
///   Local: Storage = "UseDevelopmentStorage=true" (Azurite).
/// Messages are plain JSON (QueueMessageEncoding.None, host.json messageEncoding "none") so they are
/// readable in the portal's Storage browser.
/// </summary>
public sealed class StorageClients
{
    public StorageClients(IConfiguration config)
    {
        var queueOptions = new QueueClientOptions { MessageEncoding = QueueMessageEncoding.None };
        var connectionString = config["Storage"];
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            Blobs = new BlobServiceClient(connectionString);
            Queues = new QueueServiceClient(connectionString, queueOptions);
        }
        else
        {
            var account = config["Storage:accountName"]
                ?? throw new InvalidOperationException("Set Storage (connection string) or Storage__accountName.");
            var credential = new DefaultAzureCredential();
            Blobs = new BlobServiceClient(new Uri($"https://{account}.blob.core.windows.net"), credential);
            Queues = new QueueServiceClient(new Uri($"https://{account}.queue.core.windows.net"), credential, queueOptions);
        }

        FileEventsQueue = Queues.GetQueueClient(config["QueueName"] ?? "file-events");
    }

    private volatile bool _queueReady;

    public BlobServiceClient Blobs { get; }
    public QueueServiceClient Queues { get; }
    public QueueClient FileEventsQueue { get; }

    /// <summary>Bicep creates the queue in Azure; locally (Azurite) it may not exist yet. Runs once per instance.</summary>
    public async Task EnsureQueueAsync(CancellationToken ct)
    {
        if (!_queueReady)
        {
            await FileEventsQueue.CreateIfNotExistsAsync(cancellationToken: ct);
            _queueReady = true;
        }
    }
}
