using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileEvents.Functions.Model;

/// <summary>
/// The Storage Queue message (requirement 4): name, size, type and upload time, plus what a consumer
/// needs to find the blob. The file itself stays in Blob Storage (claim-check; queue messages max 64 KB).
/// <see cref="Signature"/> is an HMAC-SHA256 made with the external API key from Key Vault, so a
/// consumer can verify the message came from this pipeline.
/// </summary>
public sealed record FileUploadedMessage(
    string EventId,
    string FileName,
    long SizeBytes,
    string ContentType,
    DateTimeOffset UploadedAt,
    string Container,
    string BlobName,
    string BlobUrl,
    string? Signature = null)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public static FileUploadedMessage From(BlobCreatedEvent e) => new(
        EventId: e.Id,
        FileName: e.BlobName[(e.BlobName.LastIndexOf('/') + 1)..],
        SizeBytes: e.ContentLength,
        ContentType: e.ContentType,
        UploadedAt: e.EventTime,
        Container: e.Container,
        BlobName: e.BlobName,
        BlobUrl: e.Url);

    /// <summary>The exact text that is signed: stable, culture-independent.</summary>
    public string CanonicalString() => string.Join('|',
        EventId, Container, BlobName, SizeBytes.ToString(CultureInfo.InvariantCulture), ContentType,
        UploadedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static FileUploadedMessage Parse(string json) =>
        JsonSerializer.Deserialize<FileUploadedMessage>(json, Json) ?? throw new JsonException("Empty message.");
}
