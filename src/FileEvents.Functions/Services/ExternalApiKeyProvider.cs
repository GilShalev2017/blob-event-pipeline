using Azure.Identity;
using Azure.Security.KeyVault.Secrets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace FileEvents.Functions.Services;

/// <summary>
/// REQUIREMENT 5: the external API key is read from Key Vault at run time with the Function's managed
/// identity. App settings hold only the vault URI and the secret NAME - never the value - and no
/// Key Vault reference (@Microsoft.KeyVault(...)) is used, so the value is not in app settings either.
/// Cached for 10 minutes: Key Vault is not hit on every event, and a rotated secret is picked up soon.
///
/// Local development (no KeyVault__Uri): falls back to ExternalApi__LocalDevKey from local.settings.json
/// (git-ignored), because a guest user cannot grant itself access to the vault.
/// </summary>
public sealed class ExternalApiKeyProvider
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(10);

    private readonly SecretClient? _client;
    private readonly string _secretName;
    private readonly string? _localDevKey;
    private readonly TimeProvider _time;
    private readonly ILogger<ExternalApiKeyProvider> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _value;
    private DateTimeOffset _expires;

    public ExternalApiKeyProvider(IConfiguration config, TimeProvider time, ILogger<ExternalApiKeyProvider> logger)
    {
        var vaultUri = config["KeyVault:Uri"];
        _secretName = config["ExternalApi:SecretName"] ?? "ExternalApiKey";
        _localDevKey = config["ExternalApi:LocalDevKey"];
        _time = time;
        _logger = logger;
        if (!string.IsNullOrWhiteSpace(vaultUri))
        {
            // In Azure DefaultAzureCredential resolves to the Function's system-assigned managed identity.
            _client = new SecretClient(new Uri(vaultUri), new DefaultAzureCredential());
        }
    }

    public async Task<string> GetAsync(CancellationToken ct)
    {
        if (_value is not null && _time.GetUtcNow() < _expires)
        {
            return _value;
        }

        await _lock.WaitAsync(ct);
        try
        {
            if (_value is not null && _time.GetUtcNow() < _expires)
            {
                return _value;
            }

            if (_client is null)
            {
                _value = !string.IsNullOrEmpty(_localDevKey)
                    ? _localDevKey
                    : throw new InvalidOperationException("Set KeyVault__Uri (Azure) or ExternalApi__LocalDevKey (local).");
            }
            else
            {
                KeyVaultSecret secret = await _client.GetSecretAsync(_secretName, cancellationToken: ct);
                _value = secret.Value;
                _logger.LogInformation("Loaded secret {SecretName} (version {Version}) from Key Vault", _secretName, secret.Properties.Version);
            }

            _expires = _time.GetUtcNow().Add(CacheFor);
            return _value;
        }
        finally
        {
            _lock.Release();
        }
    }
}
