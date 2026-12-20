using FileEvents.Functions.Model;
using Microsoft.Extensions.Configuration;

namespace FileEvents.Functions.Services;

/// <summary>
/// What counts as a "failed" upload at intake. A rejected file is NOT queued; it is recorded in
/// Application Insights as FileRejected (shows in the KQL query and fires the alert).
/// Limits come from app settings (Files__MaxSizeMb, Files__BlockedExtensions) with safe defaults.
/// </summary>
public sealed class FileRules
{
    private readonly long _maxSizeBytes;
    private readonly HashSet<string> _blockedExtensions;

    public FileRules(IConfiguration config)
        : this(
            config.GetValue("Files:MaxSizeMb", 100L),
            (config["Files:BlockedExtensions"] ?? ".exe,.dll,.bat,.cmd,.ps1,.msi,.sh").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
    }

    public FileRules(long maxSizeMb, IEnumerable<string> blockedExtensions)
    {
        _maxSizeBytes = maxSizeMb * 1024 * 1024;
        _blockedExtensions = new HashSet<string>(blockedExtensions, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Null when the file is acceptable, otherwise the reason.</summary>
    public string? Validate(FileUploadedMessage file)
    {
        if (file.SizeBytes <= 0)
        {
            return "Empty file.";
        }

        if (file.SizeBytes > _maxSizeBytes)
        {
            return $"File is larger than {_maxSizeBytes / (1024 * 1024)} MB.";
        }

        var extension = Path.GetExtension(file.FileName);
        if (_blockedExtensions.Contains(extension))
        {
            return $"File type '{extension}' is not allowed.";
        }

        return null;
    }
}
