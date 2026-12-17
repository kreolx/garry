using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Notifications;

public interface IVkMessageSender
{
    Task<long> SendMessageAsync(string text, int randomId, CancellationToken cancellationToken = default);
}

public sealed class VkMessageException(string safeCode, string message, bool isTransient = false) : Exception(message)
{
    public string SafeCode { get; } = safeCode;
    public bool IsTransient { get; } = isTransient;
}

public sealed class VkMessageClient(HttpClient httpClient, IOptions<VkNotifyOptions> options) : IVkMessageSender
{
    private readonly VkNotifyOptions _options = options.Value;

    public async Task<long> SendMessageAsync(string text, int randomId, CancellationToken cancellationToken = default)
    {
        if (!_options.IsConfigured)
        {
            throw new VkMessageException("not_configured", "VK notifications are not configured.");
        }

        var normalizedText = text?.Trim() ?? string.Empty;
        if (normalizedText.Length == 0)
        {
            throw new VkMessageException("invalid_message", "VK message text is empty.");
        }

        if (normalizedText.Length > VkNotifyOptions.MaxMessageLength)
        {
            normalizedText = normalizedText[..VkNotifyOptions.MaxMessageLength];
        }

        var endpoint = _options.BaseUrl.TrimEnd('/') + "/messages.send";
        var apiVersion = string.IsNullOrWhiteSpace(_options.ApiVersion)
            ? VkNotifyOptions.DefaultApiVersion
            : _options.ApiVersion.Trim();

        var fields = new List<KeyValuePair<string, string>>
        {
            new("access_token", _options.AccessToken!),
            new("v", apiVersion),
            new("peer_id", _options.PeerId.ToString(CultureInfo.InvariantCulture)),
            new("random_id", randomId.ToString(CultureInfo.InvariantCulture)),
            new("message", normalizedText),
        };

        if (_options.GroupId is > 0)
        {
            fields.Add(new KeyValuePair<string, string>("group_id", _options.GroupId.Value.ToString(CultureInfo.InvariantCulture)));
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new FormUrlEncodedContent(fields),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        string body;
        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken);
            body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var isTransient = response.StatusCode == System.Net.HttpStatusCode.TooManyRequests
                    || (int)response.StatusCode >= 500;
                throw new VkMessageException("provider_error", "VK API request failed.", isTransient);
            }
        }
        catch (HttpRequestException)
        {
            throw new VkMessageException("provider_unavailable", "VK API is unavailable.", isTransient: true);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new VkMessageException("provider_unavailable", "VK API request timed out.", isTransient: true);
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new VkMessageException("provider_error", "VK API returned an unexpected response.");
            }

            if (root.TryGetProperty("error", out var errorElement)
                && errorElement.ValueKind == JsonValueKind.Object
                && errorElement.TryGetProperty("error_code", out var errorCodeElement)
                && errorCodeElement.ValueKind == JsonValueKind.Number
                && errorCodeElement.TryGetInt32(out var errorCode))
            {
                throw new VkMessageException(
                    $"vk_error_{errorCode}",
                    "VK API rejected the message.",
                    isTransient: errorCode is 1 or 6 or 10);
            }

            if (root.TryGetProperty("response", out var responseElement)
                && responseElement.ValueKind == JsonValueKind.Number
                && responseElement.TryGetInt64(out var messageId))
            {
                return messageId;
            }

            throw new VkMessageException("provider_error", "VK API returned an unexpected response.");
        }
        catch (JsonException)
        {
            throw new VkMessageException("provider_unavailable", "VK API returned an invalid response.", isTransient: true);
        }
    }
}
