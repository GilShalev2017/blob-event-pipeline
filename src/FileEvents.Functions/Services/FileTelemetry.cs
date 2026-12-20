using FileEvents.Functions.Model;
using Microsoft.ApplicationInsights;
using Microsoft.Extensions.Logging;

namespace FileEvents.Functions.Services;

/// <summary>
/// REQUIREMENT 6: one custom event per outcome, with the same dimensions everywhere, so the KQL in
/// queries/*.kql and the alert stay simple (table customEvents):
///   FileQueued    - intake OK, message written to the queue       ("processed")
///   FileRejected  - intake refused it (empty, too big, blocked)    ("failed")
///   FileFailed    - an unexpected error (Stage = Intake | Process) ("failed")
///   FileProcessed - bonus consumer finished the file
/// </summary>
public sealed class FileTelemetry(TelemetryClient telemetry, ILogger<FileTelemetry> logger)
{
    public const string Queued = "FileQueued";
    public const string Rejected = "FileRejected";
    public const string Failed = "FileFailed";
    public const string Processed = "FileProcessed";

    public void FileQueued(FileUploadedMessage file)
    {
        logger.LogInformation("Queued {FileName} ({SizeBytes} bytes, {ContentType})", file.FileName, file.SizeBytes, file.ContentType);
        Track(Queued, file);
    }

    public void FileRejected(FileUploadedMessage file, string reason)
    {
        logger.LogWarning("Rejected {FileName}: {Reason}", file.FileName, reason);
        Track(Rejected, file, ("Reason", reason));
    }

    public void FileFailed(FileUploadedMessage? file, string stage, string reason, string? eventId = null)
    {
        logger.LogError("Failed {FileName} at {Stage}: {Reason}", file?.FileName ?? "(unknown)", stage, reason);
        Track(Failed, file, ("Stage", stage), ("Reason", reason), ("EventId", eventId ?? file?.EventId ?? string.Empty));
    }

    public void FileProcessed(FileUploadedMessage file, string sha256, long? lineCount, double durationMs)
    {
        logger.LogInformation("Processed {FileName}: sha256 {Sha256}, {LineCount} lines", file.FileName, sha256, lineCount);
        Track(Processed, file, ("Sha256", sha256), ("LineCount", lineCount?.ToString() ?? string.Empty), ("DurationMs", durationMs.ToString("F0")));
    }

    private void Track(string name, FileUploadedMessage? file, params (string Key, string Value)[] extra)
    {
        var properties = new Dictionary<string, string>();
        if (file is not null)
        {
            properties["FileName"] = file.FileName;
            properties["BlobName"] = file.BlobName;
            properties["SizeBytes"] = file.SizeBytes.ToString();
            properties["ContentType"] = file.ContentType;
            properties["EventId"] = file.EventId;
            properties["UploadedAt"] = file.UploadedAt.ToString("O");
        }

        foreach (var (key, value) in extra)
        {
            properties[key] = value;
        }

        telemetry.TrackEvent(name, properties);
    }
}
