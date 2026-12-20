using System.Security.Cryptography;
using System.Text;
using FileEvents.Functions.Model;

namespace FileEvents.Functions.Services;

/// <summary>HMAC-SHA256 over <see cref="FileUploadedMessage.CanonicalString"/> with the external API key.</summary>
public static class MessageSigner
{
    public static FileUploadedMessage Sign(FileUploadedMessage message, string key) =>
        message with { Signature = Compute(message, key) };

    public static bool Verify(FileUploadedMessage message, string key)
    {
        if (string.IsNullOrEmpty(message.Signature))
        {
            return false;
        }

        var expected = Encoding.ASCII.GetBytes(Compute(message, key));
        var actual = Encoding.ASCII.GetBytes(message.Signature);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static string Compute(FileUploadedMessage message, string key) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(message.CanonicalString())));
}
