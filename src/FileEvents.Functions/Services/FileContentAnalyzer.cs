using System.Security.Cryptography;

namespace FileEvents.Functions.Services;

/// <summary>The bonus "processing": SHA-256 and, for text files, a line count. Streams; never loads the whole file.</summary>
public static class FileContentAnalyzer
{
    public static bool IsText(string contentType) =>
        contentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
        || contentType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
        || contentType.Equals("application/xml", StringComparison.OrdinalIgnoreCase);

    public static async Task<(string Sha256, long? LineCount, long Bytes)> AnalyzeAsync(Stream stream, bool isText, CancellationToken ct)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long lines = 0, total = 0;
        byte last = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            sha.AppendData(buffer, 0, read);
            total += read;
            if (isText)
            {
                lines += buffer.AsSpan(0, read).Count((byte)'\n');
            }

            last = buffer[read - 1];
        }

        if (isText && total > 0 && last != (byte)'\n')
        {
            lines++; // last line without a trailing newline
        }

        return (Convert.ToHexStringLower(sha.GetHashAndReset()), isText ? lines : null, total);
    }
}
