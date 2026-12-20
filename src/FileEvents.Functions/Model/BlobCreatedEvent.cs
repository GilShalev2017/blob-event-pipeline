using System.Text.Json;

namespace FileEvents.Functions.Model;

/// <summary>
/// The parts of an Event Grid "Microsoft.Storage.BlobCreated" event we use (Event Grid schema).
/// Parsed by hand from the raw JSON so the function does not depend on SDK system-event types.
/// Example subject: /blobServices/default/containers/uploads/blobs/reports/q1.csv
/// </summary>
public sealed record BlobCreatedEvent(
    string Id,
    string Subject,
    DateTimeOffset EventTime,
    string Api,
    string Url,
    string ContentType,
    long ContentLength,
    string Container,
    string BlobName)
{
    public const string EventType = "Microsoft.Storage.BlobCreated";

    private const string ContainersMarker = "/containers/";
    private const string BlobsMarker = "/blobs/";

    /// <summary>Returns null for anything that is not a BlobCreated event (e.g. a validation or other event).</summary>
    public static BlobCreatedEvent? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Array)
        {
            // Defensive: a batch of one.
            if (root.GetArrayLength() == 0)
            {
                return null;
            }

            root = root[0];
        }

        if (!string.Equals(GetString(root, "eventType"), EventType, StringComparison.Ordinal))
        {
            return null;
        }

        var subject = GetString(root, "subject") ?? string.Empty;
        var (container, blobName) = SplitSubject(subject);
        if (!root.TryGetProperty("data", out var data) || container is null || blobName is null)
        {
            return null;
        }

        return new BlobCreatedEvent(
            Id: GetString(root, "id") ?? Guid.NewGuid().ToString(),
            Subject: subject,
            EventTime: root.TryGetProperty("eventTime", out var t) && t.TryGetDateTimeOffset(out var time) ? time : DateTimeOffset.UtcNow,
            Api: GetString(data, "api") ?? string.Empty,
            Url: GetString(data, "url") ?? string.Empty,
            ContentType: GetString(data, "contentType") ?? "application/octet-stream",
            ContentLength: data.TryGetProperty("contentLength", out var len) && len.TryGetInt64(out var l) ? l : 0,
            Container: container,
            BlobName: blobName);
    }

    /// <summary>"/blobServices/default/containers/{container}/blobs/{name}" -> (container, name).</summary>
    public static (string? Container, string? BlobName) SplitSubject(string subject)
    {
        var c = subject.IndexOf(ContainersMarker, StringComparison.Ordinal);
        var b = subject.IndexOf(BlobsMarker, StringComparison.Ordinal);
        if (c < 0 || b < 0 || b <= c)
        {
            return (null, null);
        }

        var container = subject[(c + ContainersMarker.Length)..b];
        var name = subject[(b + BlobsMarker.Length)..];
        return container.Length == 0 || name.Length == 0 ? (null, null) : (container, name);
    }

    private static string? GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
