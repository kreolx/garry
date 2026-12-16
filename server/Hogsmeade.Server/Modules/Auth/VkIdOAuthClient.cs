using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Auth;

public sealed record VkIdTokenResult(
    string AccessToken,
    long? UserId,
    string? Scope);

public sealed record VkIdUserProfile(
    long UserId,
    string DisplayName);

public sealed class VkIdOAuthException(string safeCode, string message, string? diagnosticCode = null) : Exception(message)
{
    public string SafeCode { get; } = safeCode;

    public string? DiagnosticCode { get; } = diagnosticCode;
}

public sealed class VkIdOAuthClient(HttpClient httpClient, IOptions<VkIdOptions> options)
{
    private readonly VkIdOptions _options = options.Value;

    public Uri BuildAuthorizationUri(string state, string codeChallenge)
    {
        EnsureConfigured();
        var query = string.Join("&",
            "response_type=code",
            $"client_id={Uri.EscapeDataString(_options.ClientId!)}",
            $"redirect_uri={Uri.EscapeDataString(_options.RedirectUri!)}",
            $"state={Uri.EscapeDataString(state)}",
            $"code_challenge={Uri.EscapeDataString(codeChallenge)}",
            "code_challenge_method=S256",
            $"scope={Uri.EscapeDataString(_options.Scope)}");

        return new Uri(new Uri(_options.Authority.TrimEnd('/') + "/"), $"authorize?{query}");
    }

    public async Task<VkIdTokenResult> ExchangeCodeAsync(
        string code,
        string codeVerifier,
        string deviceId,
        string state,
        CancellationToken cancellationToken)
    {
        EnsureConfigured();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["code_verifier"] = codeVerifier,
            ["redirect_uri"] = _options.RedirectUri!,
            ["client_id"] = _options.ClientId!,
            ["device_id"] = deviceId,
            ["state"] = state,
            ["service_token"] = _options.ServiceToken!,
        });

        using var response = await httpClient.PostAsync(BuildEndpoint("oauth2/auth"), content, cancellationToken);
        using var document = await ParseResponseAsync(response, cancellationToken);
        var root = document.RootElement;

        if (root.TryGetProperty("state", out var stateElement)
            && stateElement.ValueKind == JsonValueKind.String
            && !VkIdCorrelationStore.FixedTimeEquals(state, stateElement.GetString()))
        {
            throw new VkIdOAuthException("invalid_state", "VK ID token response state mismatch.", "state_mismatch");
        }

        var accessToken = GetRequiredString(root, "access_token");
        var userId = TryGetInt64(root, "user_id");
        var scope = root.TryGetProperty("scope", out var scopeElement) && scopeElement.ValueKind == JsonValueKind.String
            ? scopeElement.GetString()
            : null;

        return new VkIdTokenResult(accessToken, userId, scope);
    }

    public async Task<VkIdUserProfile> GetUserInfoAsync(string accessToken, CancellationToken cancellationToken)
    {
        EnsureConfigured();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = _options.ClientId!,
            ["access_token"] = accessToken,
        });

        using var response = await httpClient.PostAsync(BuildEndpoint("oauth2/user_info"), content, cancellationToken);
        using var document = await ParseResponseAsync(response, cancellationToken);
        var root = document.RootElement;

        if (!root.TryGetProperty("user", out var userElement) || userElement.ValueKind != JsonValueKind.Object)
        {
            throw new VkIdOAuthException("invalid_profile", "VK ID user_info response is missing the user object.");
        }

        var userId = TryGetInt64(userElement, "user_id");
        if (userId is null or <= 0)
        {
            throw new VkIdOAuthException("invalid_profile", "VK ID user_info response has an invalid user_id.");
        }

        var firstName = userElement.TryGetProperty("first_name", out var first) && first.ValueKind == JsonValueKind.String
            ? first.GetString()
            : null;
        var lastName = userElement.TryGetProperty("last_name", out var last) && last.ValueKind == JsonValueKind.String
            ? last.GetString()
            : null;
        var displayName = $"{firstName} {lastName}".Trim();

        return new VkIdUserProfile(
            userId.Value,
            string.IsNullOrWhiteSpace(displayName) ? $"Пользователь VK {userId.Value}" : displayName);
    }

    public async Task LogoutAsync(string accessToken, CancellationToken cancellationToken)
    {
        EnsureConfigured();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = _options.ClientId!,
            ["access_token"] = accessToken,
        });

        using var response = await httpClient.PostAsync(BuildEndpoint("oauth2/logout"), content, cancellationToken);
        using var document = await ParseResponseAsync(response, cancellationToken);
    }

    private Uri BuildEndpoint(string relativePath)
    {
        EnsureConfigured();
        return new Uri(new Uri(_options.Authority.TrimEnd('/') + "/"), relativePath);
    }

    private void EnsureConfigured()
    {
        if (!VkIdOptions.IsValidAuthority(_options.Authority))
        {
            throw new VkIdOAuthException("invalid_authority", "VK ID authority must be https://id.vk.ru.");
        }
    }

    private static async Task<JsonDocument> ParseResponseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        }
        catch (JsonException)
        {
            throw new VkIdOAuthException(
                "invalid_response",
                $"VK ID returned a non-JSON response (HTTP {(int)response.StatusCode}).",
                $"non_json:http_{(int)response.StatusCode}");
        }

        if (!response.IsSuccessStatusCode)
        {
            var statusCode = (int)response.StatusCode;
            var error = document.RootElement.TryGetProperty("error", out var errorElement) && errorElement.ValueKind == JsonValueKind.String
                ? SanitizeErrorCode(errorElement.GetString(), "http_error")
                : "http_error";
            document.Dispose();
            throw new VkIdOAuthException(
                "vk_error",
                $"VK ID request failed ({error}, HTTP {statusCode}).",
                $"{error}:http_{statusCode}");
        }

        if (document.RootElement.TryGetProperty("error", out var rootError) && rootError.ValueKind == JsonValueKind.String)
        {
            var statusCode = (int)response.StatusCode;
            var code = SanitizeErrorCode(rootError.GetString(), "vk_error");
            document.Dispose();
            throw new VkIdOAuthException(
                "vk_error",
                $"VK ID request failed ({code}).",
                $"{code}:http_{statusCode}");
        }

        return document;
    }

    private static string SanitizeErrorCode(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        var trimmed = value.Trim();
        var builder = new System.Text.StringBuilder(Math.Min(trimmed.Length, 64));
        foreach (var c in trimmed)
        {
            if (builder.Length >= 64)
            {
                break;
            }

            if (char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')
            {
                builder.Append(c);
            }
            else
            {
                return fallback;
            }
        }

        return builder.Length == 0 ? fallback : builder.ToString();
    }

    private static string GetRequiredString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property)
            || property.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(property.GetString()))
        {
            throw new VkIdOAuthException("invalid_response", $"VK ID response is missing '{propertyName}'.");
        }

        return property.GetString()!;
    }

    private static long? TryGetInt64(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property))
        {
            return null;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt64(out var number))
        {
            return number;
        }

        if (property.ValueKind == JsonValueKind.String
            && long.TryParse(property.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }
}
