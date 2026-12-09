using System.Security.Cryptography;
using System.Text.Json;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Models;
using Microsoft.AspNetCore.DataProtection;

namespace DynamicApiIntegration.Core.Outbox;

/// <summary>
/// Encrypts the values of sensitive tokens before they are written to the outbox, and decrypts them for delivery, with
/// ASP.NET Core Data Protection. Ciphertext is bound to the message's tenant. Token names, and the values of tokens
/// that are not sensitive, stay readable.
/// </summary>
internal static class OutboxTokenProtection
{
    /// <summary>The Data Protection purpose.</summary>
    public const string Purpose = "DynamicApiIntegration.Outbox.Tokens.v1";

    /// <summary>Returns the tokens as JSON, each non-null sensitive value replaced by its ciphertext.</summary>
    /// <exception cref="OutboxValidationException">A token cannot be serialized, or sensitive tokens are given and Data Protection is not registered.</exception>
    public static string? Serialize(IReadOnlyDictionary<string, object?>? tokens, IReadOnlyCollection<string>? sensitive, string? tenantId, IDataProtectionProvider? provider)
    {
        if (tokens is not { Count: > 0 })
        {
            return null;
        }

        try
        {
            var names = new HashSet<string>(sensitive ?? [], StringComparer.OrdinalIgnoreCase);
            var stored = new Dictionary<string, object?>(tokens.Count, StringComparer.Ordinal);
            IDataProtector? protector = null;
            foreach (var (name, value) in tokens)
            {
                if (value is null || !names.Contains(name))
                {
                    stored[name] = value;
                    continue;
                }

                protector ??= For(provider ?? throw new OutboxValidationException(
                    "Sensitive tokens are encrypted in the outbox, but Data Protection is not registered. Call services.AddDataProtection() " +
                    "(with a key ring shared by every worker), or do not mark the tokens as sensitive.", ErrorCategory.Configuration), tenantId);
                stored[name] = protector.Protect(JsonSerializer.Serialize(value, OutboxTokenJson.Options));
            }

            return JsonSerializer.Serialize(stored, OutboxTokenJson.Options);
        }
        catch (Exception ex) when (ex is NotSupportedException or JsonException or InvalidOperationException)
        {
            throw new OutboxValidationException("The tokens cannot be serialized to JSON: " + ex.Message, ErrorCategory.TokenResolution, ex);
        }
    }

    /// <summary>Reads stored tokens back, decrypting the sensitive ones.</summary>
    /// <exception cref="TokenResolutionException">A sensitive value cannot be decrypted (Data Protection missing, or a different key ring).</exception>
    public static Dictionary<string, object?> Read(string? json, IReadOnlyCollection<string> sensitive, string? tenantId, IDataProtectionProvider? provider)
    {
        var tokens = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (json is null)
        {
            return tokens;
        }

        var names = new HashSet<string>(sensitive, StringComparer.OrdinalIgnoreCase);
        IDataProtector? protector = null;
        using var document = JsonDocument.Parse(json);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String || !names.Contains(property.Name))
            {
                tokens[property.Name] = property.Value.Clone();
                continue;
            }

            try
            {
                protector ??= For(provider ?? throw new TokenResolutionException(
                    $"Token '{property.Name}' is encrypted, but Data Protection is not registered (services.AddDataProtection())."), tenantId);
                using var value = JsonDocument.Parse(protector.Unprotect(property.Value.GetString()!));
                tokens[property.Name] = value.RootElement.Clone();
            }
            catch (CryptographicException ex)
            {
                throw new TokenResolutionException(
                    $"Token '{property.Name}' cannot be decrypted; every worker must share the Data Protection key ring.", innerException: ex);
            }
        }

        return tokens;
    }

    private static IDataProtector For(IDataProtectionProvider provider, string? tenantId) =>
        tenantId is null ? provider.CreateProtector(Purpose, "shared") : provider.CreateProtector(Purpose, "tenant", tenantId);
}
