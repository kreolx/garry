using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Auth;

public sealed record YandexIdTokenResult(string AccessToken);

public sealed record YandexIdUserProfile(
    string UserId,
    string Login,
    string? DisplayName);

public sealed class YandexIdOAuthException(string safeCode, string message, string? diagnosticCode = null) : Exception(message)
{
    public string SafeCode { get; } = safeCode;

    public string? DiagnosticCode { get; } = diagnosticCode;
}

public sealed class YandexIdOAuthClient(HttpClient httpClient, IOptions<YandexIdOptions> options)
{
    private readonly YandexIdOptions _options = options.Value;

    public Uri BuildAuthorizationUri(string state)
    {
        EnsureConfigured();
        var parameters = new List<string>
        {
            "response_type=code",
            $"client_id={Uri.EscapeDataString(_options.ClientId!)}",
            $"redirect_uri={Uri.EscapeDataString(_options.RedirectUri!)}",
            $"state={Uri.EscapeDataString(state)}",
        };

        if (!string.IsNullOrWhiteSpace(_options.Scope))
        {
            parameters.Add($"scope={Uri.EscapeDataString(_options.Scope.Trim())}");
        }

        return new Uri(BuildAuthorityBase(), $"authorize?{string.Join("&", parameters)}");
    }

    public async Task<YandexIdTokenResult> ExchangeCodeAsync(string code, CancellationToken cancellationToken)
    {
        EnsureConfigured();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["client_id"] = _options.ClientId!,
            ["client_secret"] = _options.ClientSecret!,
        });

        using var response = await httpClient.PostAsync(new Uri(BuildAuthorityBase(), "token"), content, cancellationToken);
        using var document = await ParseResponseAsync(response, cancellationToken);
        var accessToken = GetRequiredAccessToken(document.RootElement);
        return new YandexIdTokenResult(accessToken);
    }

    public async Task<YandexIdUserProfile> GetUserInfoAsync(string accessToken, CancellationToken cancellationToken)
    {
        EnsureConfigured();
        var userInfoUri = new Uri(_options.UserInfoUrl.TrimEnd('/') + "?format=json");
        using var request = new HttpRequestMessage(HttpMethod.Get, userInfoUri);
        request.Headers.Authorization = new AuthenticationHeaderValue("OAuth", accessToken);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        using var document = await ParseResponseAsync(response, cancellationToken);
        var root = document.RootElement;

        var userId = ReadUserId(root);
        if (string.IsNullOrEmpty(userId))
        {
            throw new YandexIdOAuthException(
                "invalid_profile",
                "Yandex ID user_info response has a missing or invalid 'id'.",
                "invalid_id");
        }

        var login = root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("login", out var loginElement)
            && loginElement.ValueKind == JsonValueKind.String
            ? loginElement.GetString()?.Trim() ?? string.Empty
            : string.Empty;

        var displayName = root.TryGetProperty("display_name", out var displayNameElement)
            && displayNameElement.ValueKind == JsonValueKind.String
            ? displayNameElement.GetString()
            : null;

        return new YandexIdUserProfile(userId, login, displayName);
    }

    private Uri BuildAuthorityBase()
    {
        EnsureConfigured();
        return new Uri(_options.Authority.TrimEnd('/') + "/");
    }

    private void EnsureConfigured()
    {
        if (!YandexIdOptions.IsValidAuthority(_options.Authority))
        {
            throw new YandexIdOAuthException("invalid_authority", "Yandex ID authority must be https://oauth.yandex.ru.");
        }

        if (!YandexIdOptions.IsValidUserInfoUrl(_options.UserInfoUrl))
        {
            throw new YandexIdOAuthException("invalid_user_info_url", "Yandex ID user info URL must be https://login.yandex.ru/info.");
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
            throw new YandexIdOAuthException(
                "invalid_response",
                $"Yandex ID returned a non-JSON response (HTTP {(int)response.StatusCode}).",
                $"non_json:http_{(int)response.StatusCode}");
        }

        if (!response.IsSuccessStatusCode)
        {
            var statusCode = (int)response.StatusCode;
            var error = document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out var errorElement)
                && errorElement.ValueKind == JsonValueKind.String
                ? SanitizeErrorCode(errorElement.GetString(), "http_error")
                : "http_error";
            document.Dispose();
            throw new YandexIdOAuthException(
                "yandex_error",
                $"Yandex ID request failed ({error}, HTTP {statusCode}).",
                $"{error}:http_{statusCode}");
        }

        if (document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("error", out var rootError)
            && rootError.ValueKind == JsonValueKind.String)
        {
            var statusCode = (int)response.StatusCode;
            var code = SanitizeErrorCode(rootError.GetString(), "yandex_error");
            document.Dispose();
            throw new YandexIdOAuthException(
                "yandex_error",
                $"Yandex ID request failed ({code}).",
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
        var builder = new StringBuilder(Math.Min(trimmed.Length, 64));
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

    private static string GetRequiredAccessToken(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("access_token", out var property)
            || property.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(property.GetString()))
        {
            throw new YandexIdOAuthException(
                "invalid_response",
                "Yandex ID token response is missing 'access_token'.",
                "missing_access_token");
        }

        return property.GetString()!;
    }

    private static string? ReadUserId(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var idElement))
        {
            return null;
        }

        if (idElement.ValueKind == JsonValueKind.String)
        {
            var value = idElement.GetString()?.Trim();
            return string.IsNullOrEmpty(value) ? null : value;
        }

        if (idElement.ValueKind == JsonValueKind.Number)
        {
            if (idElement.TryGetInt64(out var number))
            {
                return number.ToString(CultureInfo.InvariantCulture);
            }

            var raw = idElement.GetRawText();
            return string.IsNullOrWhiteSpace(raw) ? null : raw;
        }

        return null;
    }
}
